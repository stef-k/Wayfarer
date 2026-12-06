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
    await picker.getByRole('button', { name: 'Refresh gallery' }).click();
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
