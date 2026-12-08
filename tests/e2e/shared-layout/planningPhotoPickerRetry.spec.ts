import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { mountPhotos, owner, tile } from './planningPhotoMount';

/** Supplies a retained Cove attempt and records actual request bytes and proof from the mounted controls. */
async function openPickerWithPendingCove(page: Page, kind: string) {
  const cover = kind.endsWith('-cover');
  const attempt = { operation: 'cove-operation', proof: 'cove-permit', body: JSON.stringify({
    operation: 'cove-operation', instance: owner.instance, revision: owner.revision,
    ...(cover ? { coverVersion: owner.coverVersion, coverBase: null } : {}),
    kind: cover ? 'cover-photo' : 'add', selections: ['Cove']
  }, null, 2) };
  let current = { ...owner, coverUrl: null };
  let readStatus = 200;
  const calls: { method: string; endpoint: string; status: number; body: string | null; proof?: string }[] = [];
  await mountPhotos(page, kind, async (route, url) => {
    const request = route.request();
    const endpoint = url.pathname.split('/').at(-1)!;
    const status = endpoint === 'receipt' ? 204 : endpoint === 'owner' ? readStatus : 200;
    calls.push({ method: request.method(), endpoint, status, body: request.postData(),
      proof: request.headers()['x-wayfarer-trip-attempt'] });
    if (endpoint === 'owner') return route.fulfill({ status, json: current });
    if (endpoint === 'receipt') return route.fulfill({ status });
    if (endpoint === 'picker') return route.fulfill({ json: { items: [tile('Pines')], more: false } });
    if (endpoint === 'picker-image') return route.fulfill({ body: 'preview', headers: { 'X-Wayfarer-Photo-Selection': 'Pines' } });
    if (endpoint === 'prepare') return route.fulfill({ json: { proof: 'pines-permit' } });
    expect(endpoint).toBe('save');
    const { operation } = request.postDataJSON();
    const cove = operation === attempt.operation;
    current = { ...current, revision: cove ? 'fresh-after-cove' : 'after-pines', coverVersion: 'fresh-cover-version' };
    if (cove) readStatus = 503; // The owner refresh after the terminal reply fails, not the pre-retry lifetime check.
    return route.fulfill({ json: { operation, state: 'applied', savedRevision: current.revision } });
  }, { input: '', attempt });

  const status = page.locator('[data-photo-status]');
  await expect(status).toContainText('Save unconfirmed');
  await page.getByRole('button', { name: cover ? 'Choose Immich cover' : 'Add photos' }).click();
  const picker = page.locator('[data-photo-picker]');
  const pines = picker.getByRole('checkbox', { name: 'Pines' });
  const retry = picker.getByRole('button', { name: 'Retry original save' });
  const check = picker.getByRole('button', { name: 'Check original save' });
  const select = picker.locator('[data-picker-save]');
  return { attempt, calls, status, picker, pines, retry, check, select,
    writes: () => calls.filter(({ method }) => method !== 'GET'),
    restoreOwnerRead: () => { readStatus = 200; },
    replaceLifetime: () => { current = { ...current, instance: 'replacement-lifetime' }; } };
}

/** Opt-in retention keeps only controlled transport evidence, with no account credentials. */
async function retain(name: string, evidence: object) {
  const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
  if (output) await writeFile(join(output, `${name}.json`), JSON.stringify(evidence, null, 2) + '\n');
}

for (const kind of ['place', 'trip-cover', 'region-cover']) {
  test(`open photo picker retries Cove before saving Pines for ${kind}`, async ({ page }) => {
    const photo = await openPickerWithPendingCove(page, kind);
    const { attempt, calls, status, picker, pines, retry, check, select, writes } = photo;
    const cover = kind.endsWith('-cover');
    // Browse and check. A 204 does not settle Cove and neither action sends a mutation.
    await pines.check();
    await check.click();
    await expect(retry).toBeVisible();
    await expect(retry).toBeEnabled();
    await expect(select).toBeDisabled();
    await expect(picker.locator('[data-picker-selected] li')).toHaveText('Pines Remove');
    expect(writes()).toEqual([]);
    expect(calls.filter(({ endpoint }) => endpoint === 'receipt')).toEqual(Array(2).fill({
      method: 'GET', endpoint: 'receipt', status: 204, body: null, proof: attempt.proof
    }));
    const browseAndCheck = calls.splice(0);

    // Retry Cove in the modal, with exactly the retained body and proof and no new prepare.
    await retry.click();
    await expect(status).toContainText('Photo change saved.');
    await expect(status).toContainText(`Showing the last checked ${cover ? 'cover' : 'gallery'}.`);
    await expect(pines).toBeChecked();
    await expect(picker).toBeVisible();
    await expect(select).toBeDisabled();
    await expect(retry).toBeHidden();
    await select.dispatchEvent('click');
    expect(calls.map(({ method, endpoint, status }) => [method, endpoint, status])).toEqual([
      ['GET', 'owner', 200], ['POST', 'save', 200], ['GET', 'owner', 503]
    ]);
    expect(writes()).toEqual([{ method: 'POST', endpoint: 'save', status: 200, body: attempt.body, proof: attempt.proof }]);
    const retryCove = calls.splice(0);

    // Refresh does not write. The next write is a deliberate new save at the fresh revision.
    photo.restoreOwnerRead();
    await picker.getByRole('button', { name: cover ? 'Refresh cover' : 'Refresh gallery' }).click();
    await expect(select).toBeEnabled();
    await expect(pines).toBeChecked();
    expect(writes()).toEqual([]);
    const refresh = calls.splice(0);
    await select.click();
    if (cover) {
      await expect(picker).toBeHidden();
      expect(writes()).toEqual([]);
      await page.getByRole('button', { name: 'Save cover', exact: true }).click();
    }
    await expect(status).toHaveText('Photo change saved.');
    await expect(picker).toBeHidden();
    expect(writes().map(({ endpoint }) => endpoint)).toEqual(['prepare', 'save']);
    const [prepare, save] = writes();
    expect(save.proof).toBe('pines-permit');
    expect(save.body).toBe(prepare.body);
    const pinesEdit = JSON.parse(save.body!);
    expect(pinesEdit).toMatchObject({ instance: owner.instance, revision: 'fresh-after-cove',
      kind: cover ? 'cover-photo' : 'add', selections: ['Pines'], ...(cover ? { coverVersion: 'fresh-cover-version' } : {}) });
    expect(pinesEdit.operation).not.toBe(attempt.operation);
    await retain(`after-${kind}`, { attempt, browseAndCheck, retryCove, refresh, savePines: calls, coverStagedWithoutWrite: cover });
  });
}

test('open photo picker does not retry when the lifetime check finds a replacement', async ({ page }) => {
  const { pines, retry, status, select, calls, replaceLifetime, writes } = await openPickerWithPendingCove(page, 'place');
  await pines.check();
  replaceLifetime();
  calls.length = 0;
  await retry.click();
  await expect(status).toContainText('Reopen it before changing photos.');
  await expect(retry).toBeDisabled();
  await expect(select).toBeDisabled();
  await expect(pines).toBeChecked();
  expect(writes()).toEqual([]);
  expect(calls.map(({ method, endpoint }) => [method, endpoint])).toEqual([['GET', 'owner']]);
  await retain('after-lifetime-mismatch', { selected: 'Pines', requests: calls });
});

/** Holds Cove's prepare and models the routed comparison and selection lifetime at save. */
async function mountPrepareRace(page: Page, kind: string) {
  const started = Promise.withResolvers<void>();
  const release = Promise.withResolvers<void>();
  const row = (id: string) => ({ id, shared: false, availability: 'available', visitorState: 'owner-only' });
  let current = { ...owner, coverUrl: null, photos: [row('initial')] };
  let mountedInstance = current.instance;
  let readStatus = 200;
  const calls: { path: string; endpoint: string; method: string; status: number; body: unknown; proof?: string }[] = [];
  const reads: { instance: string; revision: string; photos: string[] }[] = [];
  const cover = kind.endsWith('-cover');
  await mountPhotos(page, kind, async (route, url) => {
    const endpoint = url.pathname.split('/').at(-1)!;
    const request = route.request();
    const body = request.postDataJSON();
    const record = (status: number) => calls.push({ path: url.pathname, endpoint, method: request.method(),
      status, body, proof: request.headers()['x-wayfarer-trip-attempt'] });
    if (endpoint === 'owner') {
      record(readStatus);
      reads.push({ instance: current.instance, revision: current.revision, photos: current.photos.map(p => p.id) });
      return route.fulfill({ status: readStatus, json: current });
    }
    if (endpoint === 'picker') return route.fulfill({ json: { items: ['Cove', 'Pines'].map(tile), more: false } });
    if (endpoint === 'picker-image') {
      const instance = url.searchParams.get('instance');
      if (instance && instance !== current.instance) { record(409); return route.fulfill({ status: 409 }); }
      return route.fulfill({ body: 'preview', headers: {
        'X-Wayfarer-Photo-Selection': `${current.instance}:${url.searchParams.get('handle')}`
      } });
    }
    if (endpoint === 'receipt') { record(204); return route.fulfill({ status: 204 }); }
    if (endpoint === 'prepare') {
      if (body.selections[0].endsWith(':Cove')) {
        started.resolve();
        await release.promise;
        const status = current.instance === mountedInstance ? 503 : 400;
        record(status);
        return route.fulfill({ status });
      }
      record(200);
      return route.fulfill({ json: { proof: 'pines-permit' } });
    }
    expect(endpoint).toBe('save');
    record(200);
    const { operation, revision, instance, selections } = body;
    if (instance !== current.instance || revision !== current.revision || selections[0] !== `${instance}:Pines` ||
        (cover && (body.coverVersion !== current.coverVersion || body.coverBase !== current.coverUrl))) {
      return route.fulfill({ json: { operation, state: 'refused', reason: 'gallery-changed' } });
    }
    current = { ...current, revision: 'after-pines', photos: [...(cover ? [] : current.photos), row('pines')] };
    return route.fulfill({ json: { operation, state: 'applied', savedRevision: current.revision } });
  }, undefined, () => ({ name: 'Saved target', instance: mountedInstance }));
  const picker = page.locator('[data-photo-picker]');
  return {
    calls, reads, picker, pines: picker.getByRole('checkbox', { name: 'Pines' }),
    start: page.getByRole('button', { name: cover ? 'Choose Immich cover' : 'Add photos' }),
    confirm: picker.locator('[data-picker-save]'), saveCover: page.locator('[data-cover-save]'),
    notice: picker.locator('[data-picker-save-status]'), gallery: page.locator('[data-photo-gallery] > li'),
    started: started.promise, release: release.resolve, setReadStatus: (status: number) => { readStatus = status; },
    current: () => current, posts: () => calls.filter(({ method }) => method === 'POST'),
    change: (replace = false) => { current = { ...current, instance: replace ? 'replacement-lifetime' : current.instance,
      revision: 'after-shore', coverVersion: 'shore-cover', photos: [row('shore')] }; },
    reopenTarget: async () => { mountedInstance = current.instance; await page.reload(); }
  };
}

/** A closed picker starts a different draft. Its first comparison must come from the post-failure read. */
for (const changed of [false, true]) {
  test(`reopened Place picker saves Pines after failed prepare with ${changed ? 'changed' : 'unchanged'} revision`, async ({ page }) => {
    const flow = await mountPrepareRace(page, 'place');
    const { start, picker, confirm, pines, notice, posts } = flow;
    await start.click();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await confirm.click();
    try {
      await flow.started;
      await picker.locator('[data-picker-cancel]').click();
      await start.click();
      if (changed) flow.change();
      await pines.check();
      await expect(confirm).toBeDisabled();
      await expect(picker.locator('[data-picker-check], [data-picker-retry]').filter({ visible: true })).toHaveCount(0);
    } finally { flow.release(); }

    await expect(notice).toContainText('Nothing was sent');
    await expect(confirm).toBeEnabled();
    await expect(pines).toBeChecked();
    const before = { notices: await notice.textContent(), selected: await pines.isChecked(), posts: posts(), current: flow.current() };
    expect(before.posts.map(({ endpoint, status }) => [endpoint, status])).toEqual([['prepare', 503]]);
    await confirm.click();
    await expect(picker).toBeHidden();
    await expect(flow.gallery).toHaveCount(2);
    expect(posts().map(({ endpoint }) => endpoint)).toEqual(['prepare', 'prepare', 'save']);
    expect(posts()[2]).toMatchObject({ path: '/trip-photos/trip/planning/place/target/save', proof: 'pines-permit',
      body: { instance: owner.instance, revision: before.current.revision, selections: ['lifetime:Pines'] } });
    expect(posts()[2].body).toEqual(posts()[1].body);
    expect(flow.calls.filter(({ endpoint }) => endpoint === 'receipt')).toEqual([]);
    await retain(`prepare-place-${changed ? 'changed' : 'unchanged'}`, { before, reads: flow.reads, calls: flow.calls, result: flow.current() });
  });
}

test('existing Place draft needs review after failed prepare and failed owner refresh', async ({ page }) => {
  const flow = await mountPrepareRace(page, 'place');
  const { start, picker, confirm, pines, notice, posts } = flow;
  const cove = picker.getByRole('checkbox', { name: 'Cove' });
  await start.click();
  await cove.check();
  await confirm.click();
  try {
    await flow.started;
    await cove.uncheck();
    await pines.check();
    flow.change();
    flow.setReadStatus(503);
  } finally { flow.release(); }
  const refresh = picker.getByRole('button', { name: 'Refresh gallery' });
  await expect(refresh).toBeVisible();
  await expect(notice).toContainText('could not be verified');
  await expect(confirm).toBeDisabled();
  await confirm.dispatchEvent('click');
  expect(posts()).toHaveLength(1);
  const unavailable = { notice: await notice.textContent(), saveEnabled: await confirm.isEnabled(), selection: await pines.isChecked() };
  flow.setReadStatus(200);
  await refresh.click();
  const review = picker.getByRole('button', { name: 'Review current gallery' });
  await expect(review).toBeVisible();
  await expect(notice).toContainText('Review the current gallery');
  await expect(confirm).toBeDisabled();
  await expect(pines).toBeChecked();
  await confirm.dispatchEvent('click');
  expect(posts()).toHaveLength(1);
  const reviewedFrom = { notice: await notice.textContent(), saveEnabled: await confirm.isEnabled(), selection: await pines.isChecked() };
  await review.click();
  await start.click();
  await expect(pines).toBeChecked();
  await confirm.click();
  await expect(flow.gallery).toHaveCount(2);
  expect(posts().map(({ endpoint }) => endpoint)).toEqual(['prepare', 'prepare', 'save']);
  expect(posts()[2].body).toMatchObject({ instance: owner.instance, revision: 'after-shore', selections: ['lifetime:Pines'] });
  expect(flow.calls.filter(({ endpoint }) => endpoint === 'receipt')).toEqual([]);
  await retain('prepare-existing-draft', { unavailable, reviewedFrom, reads: flow.reads, calls: flow.calls, result: flow.current() });
});

for (const kind of ['place', 'region-cover']) {
  test(`failed prepare cannot use a same-ID replacement from an old ${kind} picker`, async ({ page }) => {
    const flow = await mountPrepareRace(page, kind);
    const { start, picker, confirm, pines, notice, posts, saveCover } = flow;
    const cover = kind.endsWith('-cover');
    await start.click();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await confirm.click();
    if (cover) await saveCover.click();
    try {
      await flow.started;
      if (!cover) await picker.locator('[data-picker-cancel]').click();
      await start.click();
      await pines.check();
      flow.change(true);
    } finally { flow.release(); }
    await expect(notice).toContainText('Reopen it before changing photos');
    await expect(confirm).toBeDisabled();
    await expect(start).toBeDisabled();
    await expect(pines).toBeChecked();
    await confirm.dispatchEvent('click');
    if (cover) {
      await expect(saveCover).toBeDisabled();
      await saveCover.dispatchEvent('click');
      const staged = await page.evaluate(() => JSON.parse(sessionStorage.getItem(
        'wayfarer.trip-photos.1/owner/trip/region-cover/target/cover-draft/lifetime')!));
      expect(staged.selections).toEqual(['lifetime:Cove']);
    }
    const blocked = { notice: await notice.textContent(), selected: await pines.isChecked(), posts: posts(), current: flow.current() };
    expect(blocked.posts.map(({ endpoint, status }) => [endpoint, status])).toEqual([['prepare', 400]]);
    await flow.reopenTarget();
    if (cover) await expect(saveCover).toBeHidden();
    await start.click();
    await pines.check();
    await confirm.click();
    if (cover) {
      await expect(picker).toBeHidden();
      expect(posts()).toHaveLength(1);
      await saveCover.click();
    }
    await expect(page.locator('[data-photo-status]')).toHaveText('Photo change saved.');
    await expect(flow.gallery).toHaveCount(cover ? 1 : 2);
    expect(posts().map(({ endpoint }) => endpoint)).toEqual(['prepare', 'prepare', 'save']);
    expect(posts()[2]).toMatchObject({ path: `/trip-photos/trip/planning/${kind}/target/save`,
      body: { instance: 'replacement-lifetime', revision: 'after-shore', selections: ['replacement-lifetime:Pines'] } });
    if (cover) expect(posts()[2].body).toMatchObject({ coverVersion: 'shore-cover', coverBase: null });
    await retain(`prepare-replaced-${kind}`, { blocked, reads: flow.reads, calls: flow.calls, result: flow.current() });
  });
}

test('a replaced Region cannot supply a preview or stage a cover in the old editor before any prepare', async ({ page }) => {
  const flow = await mountPrepareRace(page, 'region-cover');
  await flow.start.click();
  await flow.picker.getByRole('checkbox', { name: 'Cove' }).check();
  flow.change(true);
  await flow.picker.getByRole('button', { name: 'All photos' }).click();
  await expect(flow.notice).toContainText('Reopen it before changing photos');
  await expect(flow.picker.locator('[data-picker-selected] li')).toHaveText('Cove Remove');
  await expect(flow.pines).toHaveCount(0);
  await expect(flow.confirm).toBeDisabled();
  await flow.confirm.dispatchEvent('click');
  await expect(flow.saveCover).toBeHidden();
  expect(flow.posts()).toEqual([]);
  await retain('preview-replaced-cover', { notice: await flow.notice.textContent(), calls: flow.calls, result: flow.current() });
});
