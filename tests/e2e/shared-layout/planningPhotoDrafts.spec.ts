import { expect, test, type Page, type Route } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

const origin = 'http://localhost:34193';

/** Mounts the shipped picker and cover controls, with only the photo transport supplied by the test. */
async function mountPhotos(page: Page, kind: string, respond: (route: Route, url: URL) => Promise<void>,
    draft?: { input: string; attempt: object; stage?: object }, snapshot = () => ({ name: 'Saved target', instance: 'lifetime' })) {
  const picker = (await readFile('Views/Trip/Partials/_TripPhotoPicker.cshtml', 'utf8')).replace(/@\*.*?\*@/gs, '');
  const section = (await readFile('Views/Trip/Partials/_PlanningPhotoEditorTemplate.cshtml', 'utf8'))
    // This mounted transport fixture bypasses Razor localization.
    .replace(/^@inject[^\n]*\n/m, '').replace('@T["Editor.SaveUrlCover"]', 'Save URL cover')
    .replace(/@\*.*?\*@/gs, '').replace(/.*<\/?template.*\n/g, '').replace(/<partial[^>]+\/>/, picker)
    .replace('<section ', `<section data-trip="trip" data-owner="owner" data-photo-kind="${kind}" data-photo-target="target" `);
  const key = `wayfarer.trip-photos.1/owner/trip/${kind}/target`;
  await page.route(origin + '/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/') {
      const { name, instance } = snapshot();
      await route.fulfill({ contentType: 'text/html', body: `
        <h1>${name}</h1><label>Notes <textarea></textarea></label>
        <label>Cover Image URL <input value="${draft?.input ?? ''}"></label>
        ${section.replace('<section ', `<section data-instance="${instance}" `)}
        <script type="module">
          import { mountPhotoGallery } from '/wwwroot/js/Trip/photos/gallery.js';
          ${draft ? `sessionStorage.setItem(${JSON.stringify(key)}, ${JSON.stringify(JSON.stringify(draft.attempt))});` : ''}
          ${draft?.stage ? `sessionStorage.setItem(${JSON.stringify(key + '/cover-draft')}, ${JSON.stringify(JSON.stringify(draft.stage))});` : ''}
          const field = document.querySelector('input');
          mountPhotoGallery(document.querySelector('section'), {read: () => field.value, write: value => field.value = value});
        </script>` });
    } else if (url.pathname.startsWith('/wwwroot/js/Trip/photos/')) {
      await route.fulfill({ contentType: 'application/javascript', body: await readFile('.' + url.pathname) });
    } else await respond(route, url);
  });
  await page.goto(origin);
}

/** Minimal picker transport row. Selection authority is still assigned by the preview response. */
const tile = (key: string) => ({ key, handle: key, name: key });
const owner = { instance: 'lifetime', revision: 'original', coverVersion: 'original-url', enabled: true, connected: true, photos: [] };

for (const kind of ['place', 'region-cover'] as const) {
  test(`planning photo mounted ${kind} picker can browse while earlier photo writes are held`, async ({ page }) => {
    const cover = kind === 'region-cover';
    const coverUrl = 'https://images.example.test/draft.jpg';
    const saved = { ...owner, coverUrl, photos: ['one', 'two'].slice(0, cover ? 1 : 2).map(id => ({
      id, shared: false, availability: 'available', visitorState: 'owner-only'
    })) };
    const retained = { instance: saved.instance, revision: saved.revision, coverVersion: saved.coverVersion };
    const stage = cover ? { ...retained, key: 'staged', selections: ['Cove'] } : undefined;
    const attempt = { operation: 'lost', proof: 'original-proof',
      body: JSON.stringify({ ...retained, kind: 'share' }) };
    const release = Promise.withResolvers<void>();
    let recovered = false;
    const writes: unknown[] = [];
    await mountPhotos(page, kind, async (route, url) => {
      const endpoint = url.pathname.split('/').at(-1);
      if (route.request().method() === 'POST') writes.push(route.request().postDataJSON());
      if (endpoint === 'owner') return route.fulfill({ json: { ...saved, revision: recovered ? 'verified' : saved.revision } });
      if (endpoint === 'picker') return route.fulfill({ json: { items: [tile('Pines')], more: false } });
      if (endpoint === 'picker-image') return route.fulfill({ body: 'preview', headers: { 'X-Wayfarer-Photo-Selection': 'Pines' } });
      if (endpoint === 'receipt') {
        await release.promise;
        recovered = true;
        return route.fulfill({ json: { operation: 'lost', state: 'applied', savedRevision: 'historical' } });
      }
      if (endpoint === 'prepare') return route.fulfill({ json: { proof: 'new-attempt' } });
      if (endpoint === 'save') return route.fulfill({ json: { operation: route.request().postDataJSON().operation, state: 'applied' } });
      return route.fulfill({ status: 404 });
    }, { input: coverUrl, attempt, stage });
    const picker = page.locator('[data-photo-picker]');
    const select = picker.locator('[data-picker-save]');
    const actions = page.locator('[data-photo-edits]').first();
    try {
      await expect(page.locator('[data-photo-status]')).toHaveText('Checking the original save…' +
        (cover ? ' Immich photo selected. Save cover to replace the saved source.' : ''));
      const blocked = cover ? ['Save cover', 'Save URL cover', 'Clear cover'] : ['Remove photo', 'Move down'];
      for (const name of blocked) {
        const button = page.getByRole('button', { name, exact: true }).first();
        await expect(button).toBeVisible();
        await expect(button).toBeDisabled();
        await button.dispatchEvent('click');
      }
      await expect(actions.getByRole('button', { name: 'Show on public Trip' })).toBeDisabled();
      await page.getByRole('button', { name: cover ? 'Choose Immich cover' : 'Add photos' }).click();
      await picker.getByRole('checkbox', { name: 'Pines' }).check();
      await expect(select).toBeDisabled();
      await select.dispatchEvent('click');
      expect(writes).toEqual([]);
    } finally { release.resolve(); }
    await expect(select).toBeEnabled();
    await expect(picker.getByRole('checkbox', { name: 'Pines' })).toBeChecked();
    expect(writes).toEqual([]);
    await select.click();
    if (cover) {
      expect(writes).toEqual([]);
      await page.getByRole('button', { name: 'Save cover', exact: true }).click();
    }
    await expect(page.locator('[data-photo-status]')).toHaveText('Photo change saved.');
    expect(writes).toHaveLength(2);
    expect(writes[0]).toEqual(writes[1]);
    expect(writes[1]).toMatchObject({ instance: saved.instance, revision: 'verified', selections: ['Pines'],
      kind: cover ? 'cover-photo' : 'add' });
  });
}

for (const invalidate of ['off', 'radius'] as const) {
  test(`planning photo mounted Nearby removes tiles after ${invalidate} without losing the ordered tray`, async ({ page }) => {
    const requested = Promise.withResolvers<void>();
    const release = Promise.withResolvers<void>();
    const answered = Promise.withResolvers<void>();
    await mountPhotos(page, 'place', async (route, url) => {
      const endpoint = url.pathname.split('/').at(-1);
      if (endpoint === 'owner') await route.fulfill({ json: {
        ...owner, hasPin: true, nearby: { minimum: 50, maximum: 5000, default: 500 }
      } });
      else if (endpoint === 'picker') await route.fulfill({ json: { items: [tile('Manual photo')], more: false } });
      else if (endpoint === 'picker-image') await route.fulfill({
        body: 'preview', headers: { 'X-Wayfarer-Photo-Selection': url.searchParams.get('handle')! }
      });
      else if (endpoint === 'nearby') {
        const continuing = url.searchParams.has('continuation');
        if (continuing) { requested.resolve(); await release.promise; }
        try {
          await route.fulfill({ json: { state: 'more', checked: 1, elapsedMs: 1,
            items: [tile(continuing ? 'Delayed match' : 'Nearby match')], continuation: 'offset' } });
        } finally { if (continuing) answered.resolve(); }
      } else await route.fulfill({ status: 404 });
    });
    await page.getByRole('button', { name: 'Add photos' }).click();
    await page.getByRole('checkbox', { name: 'Manual photo' }).check();
    await page.getByRole('button', { name: 'Search Nearby' }).click();
    await page.getByRole('checkbox', { name: 'Nearby match' }).check();
    await page.getByRole('button', { name: 'Continue search' }).click();
    await requested.promise;
    // The pending step may repaint the earlier preview while searching. Observe it before invalidating.
    await expect(page.getByRole('checkbox', { name: 'Nearby match' })).toBeVisible();
    try {
      if (invalidate === 'off') await page.getByRole('checkbox', { name: 'Enable Nearby' }).uncheck();
      else await page.locator('[data-nearby-radius]').fill('750');
      await expect(page.getByRole('checkbox', { name: 'Nearby match' })).toHaveCount(0, { timeout: 1000 });
    } finally { release.resolve(); }
    await answered.promise;
    await expect(page.getByRole('checkbox', { name: 'Manual photo' })).toBeChecked();
    await expect(page.locator('[data-picker-grid]')).not.toContainText('Delayed match');
    await expect(page.locator('[data-picker-selected] li')).toHaveText(['Manual photo Remove', 'Nearby match Remove']);
  });
}

test('planning photo mounted cover recovery keeps the URL draft on its original comparison', async ({ page }) => {
  const initialUrl = 'https://images.example.test/original.jpg';
  const draftUrl = 'https://images.example.test/draft.jpg';
  const tabB = 'https://images.example.test/tab-b.jpg';
  const current = { ...owner, revision: 'tab-b', coverVersion: 'tab-b-url', coverUrl: tabB };
  const writes: string[] = [];
  const comparisons: object[] = [];
  const attempt = { operation: 'lost', proof: 'original-proof', draft: { input: initialUrl },
    body: JSON.stringify({ kind: 'cover-photo', instance: owner.instance, revision: owner.revision,
      coverVersion: owner.coverVersion, coverBase: initialUrl }) };
  let saved = current;
  await mountPhotos(page, 'trip-cover', async (route, url) => {
    const endpoint = url.pathname.split('/').at(-1)!;
    if (route.request().method() === 'POST') writes.push(endpoint);
    if (endpoint === 'owner') await route.fulfill({ json: saved });
    else if (endpoint === 'receipt') await route.fulfill({ json: { operation: 'lost', state: 'applied', savedRevision: 'historical' } });
    else if (endpoint === 'prepare') await route.fulfill({ json: { proof: 'new-attempt' } });
    else if (endpoint === 'save') {
      const body = route.request().postDataJSON();
      comparisons.push(body);
      const applied = body.revision === saved.revision && body.coverVersion === saved.coverVersion && body.coverBase === saved.coverUrl;
      if (applied) saved = { ...saved, revision: 'url-saved', coverUrl: body.url };
      await route.fulfill({ json: { operation: body.operation, state: applied ? 'applied' : 'refused',
        reason: applied ? 'saved' : 'gallery-changed', savedRevision: saved.revision } });
    } else await route.fulfill({ status: 404 });
  }, { input: draftUrl, attempt });
  const input = page.getByLabel('Cover Image URL');
  const save = page.getByRole('button', { name: 'Save URL cover' });
  await expect(page.locator('[data-photo-status]')).toHaveText('Photo change saved.');
  await expect(page.locator('[data-cover-current]')).toHaveText(`Saved cover — Image URL: ${tabB}`);
  await expect(input).toHaveValue(draftUrl);
  expect(writes).toEqual([]);

  await save.click();
  await expect(page.locator('[data-photo-status]')).toContainText('Photo change not saved.');
  expect(comparisons).toMatchObject([{ revision: owner.revision, coverVersion: owner.coverVersion, coverBase: initialUrl, url: draftUrl }]);
  expect(saved).toEqual(current);
  await expect(input).toHaveValue(draftUrl);

  await page.getByRole('button', { name: 'Use saved cover as new comparison' }).click();
  expect(writes).toEqual(['prepare', 'save']);
  await save.click();
  await expect(page.locator('[data-cover-current]')).toHaveText(`Saved cover — Image URL: ${draftUrl}`);
  expect(comparisons[1]).toMatchObject({ revision: current.revision, coverVersion: current.coverVersion, coverBase: tabB, url: draftUrl });
});

test('planning photo mounted Region cover stays private until the replacement editor is opened', async ({ page }) => {
  const a = { ...owner, name: 'Original coast Region A', revision: 'a-revision', coverVersion: 'a-cover-version',
    photos: [{ id: 'a-cover', shared: false, availability: 'available', visitorState: 'owner-only' }] };
  const b = { ...a, name: 'Replacement inland Region B', instance: 'b-lifetime', revision: 'b-revision',
    coverVersion: 'b-cover-version', photos: [{ ...a.photos[0], id: 'b-cover' }] };
  const key = 'wayfarer.trip-photos.1/owner/trip/region-cover/target';
  const stagedKey = key + '/cover-draft';
  const attempt = { operation: 'lost', proof: 'a-proof', draft: { input: '' }, body: JSON.stringify({
    instance: a.instance, revision: a.revision, coverVersion: a.coverVersion, kind: 'share', attachment: 'a-cover', shared: true
  }) };
  const staged = { instance: a.instance, revision: a.revision, coverVersion: a.coverVersion, key: 'a-stage', selections: ['a-selection'] };
  const { snapshot, setSnapshot, readSaved, replace } = await mountRegionCover(page, a, key);
  const { calls, current, switchTo } = snapshot;
  const panel = page.locator('[data-photo-status]');
  const check = page.getByRole('button', { name: 'Check original save and refresh' });
  const share = page.getByRole('button', { name: 'Show on public Trip' });
  await expect(share).toBeEnabled();
  await page.getByLabel('Cover Image URL').fill('https://images.example.test/draft.jpg');
  await page.getByLabel('Notes').fill('Unsaved A notes');
  await page.evaluate(({ key, attempt, stagedKey, staged }) => {
    sessionStorage.setItem(key, JSON.stringify(attempt));
    sessionStorage.setItem(stagedKey, JSON.stringify(staged));
  }, { key, attempt, stagedKey, staged });
  await check.click();
  await expect(panel).toContainText('Save unconfirmed');

  replace(b);
  const retry = page.getByRole('button', { name: 'Retry original save' });
  await retry.click();
  await expect(panel).toContainText('Reopen it before changing photos');
  await expect(retry).toBeDisabled();
  const choose = page.getByRole('button', { name: 'Choose Immich cover' });
  await expect(choose).toBeDisabled();
  await choose.dispatchEvent('click');
  await expect(page.locator('[data-photo-picker]')).not.toBeVisible();
  expect(await readSaved(key)).toBe(JSON.stringify(attempt));
  switchTo('retired');
  await check.click();
  await expect(panel).toContainText('Its outcome is unknown');
  await expect(share).toBeDisabled();
  await share.dispatchEvent('click'); // Even a detached/stale event cannot issue a request.
  await expect(page.getByRole('heading', { name: a.name })).toBeVisible();
  await expect(page.getByLabel('Cover Image URL')).toHaveValue('https://images.example.test/draft.jpg');
  await expect(page.getByLabel('Notes')).toHaveValue('Unsaved A notes');
  expect(await readSaved(stagedKey)).toBe(JSON.stringify(staged));
  expect(await readSaved(key)).toBeNull();
  expect(current()).toEqual(b);
  const stale = { visible: a, notice: await panel.textContent(), persisted: current(), requests: calls.splice(0),
    drafts: { cover: await readSaved(stagedKey), notes: await page.getByLabel('Notes').inputValue(),
      url: await page.getByLabel('Cover Image URL').inputValue() } };
  expect(stale.requests.filter(call => call.method === 'POST')).toEqual([]);

  setSnapshot(b);
  await page.reload();
  await expect(page.getByRole('heading', { name: b.name })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save cover', exact: true })).toBeHidden();
  await share.click();
  await expect(page.getByRole('button', { name: 'Stop sharing' })).toBeEnabled();
  const writes = calls.filter(call => call.method === 'POST');
  expect(writes.map(call => call.endpoint)).toEqual(['prepare', 'save']);
  expect(writes[1].body).toEqual(writes[0].body);
  expect(writes[1].body).toMatchObject({ instance: b.instance, revision: b.revision, coverVersion: b.coverVersion,
    attachment: 'b-cover', kind: 'share', shared: true });
  expect(current().photos[0].shared).toBe(true);
  expect(await readSaved(stagedKey)).toBe(JSON.stringify(staged));
  const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
  if (output) await writeFile(join(output, 'region-mounted-before-reopen-and-after.json'),
    JSON.stringify({ stale, reopened: { visible: b, requests: calls, persisted: current() } }, null, 2));
});

test('planning photo mounted Region keeps the replacement draft and pending save after a late original receipt', async ({ page }) => {
  const key = 'wayfarer.trip-photos.1/owner/trip/region-cover/target';
  const bKey = key + '/attempt/lifetime-b';
  const old = { operation: 'old', proof: 'a-proof', draft: { input: '' }, body: JSON.stringify({
    instance: 'lifetime-a', revision: 'revision-a', coverVersion: 'version-a', kind: 'cover-photo'
  }) };
  let saved = { ...owner, instance: 'lifetime-b', revision: 'revision-b',
    photos: [{ id: 'b-cover', shared: false, availability: 'available', visitorState: 'owner-only' }] };
  const late = Promise.withResolvers<void>();
  const requested = Promise.withResolvers<void>();
  const writes: { endpoint: string; body: string | null; proof?: string }[] = [];
  let lookups = 0;
  await mountPhotos(page, 'region-cover', async (route, url) => {
    const request = route.request();
    const endpoint = url.pathname.split('/').at(-1)!;
    const proof = request.headers()['x-wayfarer-trip-attempt'];
    if (request.method() === 'POST') writes.push({ endpoint, body: request.postData(), proof });
    if (endpoint === 'owner') await route.fulfill({ json: saved });
    else if (endpoint === 'receipt') {
      expect(proof).toBe(old.proof);
      if (++lookups === 1) return route.fulfill({ status: 204 });
      requested.resolve();
      await late.promise;
      await route.fulfill({ json: { operation: old.operation, state: 'applied', savedRevision: 'historical-a' } });
    } else if (endpoint === 'prepare') await route.fulfill({ json: { proof: 'b-proof' } });
    else if (endpoint === 'save' && request.postDataJSON().shared === true) {
      saved = { ...saved, revision: 'shared-b', photos: [{ ...saved.photos[0], shared: true, visitorState: 'visible' }] };
      await route.fulfill({ json: { operation: request.postDataJSON().operation, state: 'applied', savedRevision: saved.revision } });
    } else if (endpoint === 'save') await route.abort();
    else await route.fulfill({ status: 404 });
  }, { input: '', attempt: old }, () => ({ name: 'Replacement Region B', instance: saved.instance }));

  const status = page.locator('[data-photo-status]');
  const recover = page.getByRole('button', { name: 'Check original save and refresh' });
  const retry = page.getByRole('button', { name: 'Retry original save' });
  const readStored = (name: string) => page.evaluate(key => sessionStorage.getItem(key), name);
  await expect(status).toContainText('An earlier target’s photo save is still unconfirmed.');
  await expect(retry).toBeHidden();
  await recover.click();
  await requested.promise;
  try {
    await page.getByRole('button', { name: 'Show on public Trip' }).click();
    expect(await readStored(key)).toBe(JSON.stringify(old));
    const draft = page.getByLabel('Cover Image URL');
    await draft.fill('https://images.example.test/draft-b.jpg');
    await page.getByLabel('Notes').fill('Unsaved B notes');
    const stop = page.getByRole('button', { name: 'Stop sharing' });
    await stop.click();
    await expect(retry).toBeEnabled();
    const pending = await readStored(bKey);
    expect(pending).not.toBeNull();
    expect(JSON.parse(pending!)).toMatchObject({ body: writes[3].body, proof: 'b-proof' });
    late.resolve();
    await expect(status).toContainText('An earlier target’s photo change was saved.');
    await expect(status).toContainText('Save unconfirmed');
    await expect(stop).toBeDisabled();
    await expect(retry).toBeEnabled();
    await expect(draft).toHaveValue('https://images.example.test/draft-b.jpg');
    await expect(page.getByLabel('Notes')).toHaveValue('Unsaved B notes');
    expect(await readStored(key)).toBeNull();
    expect(await readStored(bKey)).toBe(pending);
    const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (output) await writeFile(join(output, 'region-mounted-late-receipt.json'), JSON.stringify({
      lookups, writes, status: await status.textContent(), retainedB: JSON.parse(pending!),
      draft: await draft.inputValue(), notes: await page.getByLabel('Notes').inputValue(), originalSettled: true
    }, null, 2));
  } finally { late.resolve(); }
  expect(writes.map(write => [write.endpoint, write.proof])).toEqual([
    ['prepare', undefined], ['save', 'b-proof'], ['prepare', undefined], ['save', 'b-proof']
  ]);
  expect(writes[1].body).toBe(writes[0].body);
  expect(JSON.parse(writes[1].body!)).toMatchObject({ instance: 'lifetime-b', revision: 'revision-b', attachment: 'b-cover' });
  expect(writes[3].body).toBe(writes[2].body);
  expect(JSON.parse(writes[3].body!)).toMatchObject({ instance: 'lifetime-b', revision: 'shared-b', attachment: 'b-cover' });
});

/** Allows the saved entity to change independently of the already-rendered editor snapshot. */
async function mountRegionCover(page: Page, initial: Omit<typeof owner, 'photos'> & {
  name: string; photos: { id: string; shared: boolean; availability: string; visitorState: string }[];
}, key: string) {
  let visible = initial;
  let saved = initial;
  let receipt: 'pending' | 'retired' = 'pending';
  const calls: { method: string; endpoint?: string; body: unknown; read?: typeof initial }[] = [];
  await mountPhotos(page, 'region-cover', async (route, url) => {
    const request = route.request();
    const endpoint = url.pathname.split('/').at(-1);
    const body = request.postDataJSON();
    calls.push({ endpoint, method: request.method(), body, read: endpoint === 'owner' ? saved : undefined });
    if (endpoint === 'owner') await route.fulfill({ json: saved });
    else if (endpoint === 'receipt') await (receipt === 'pending' ? route.fulfill({ status: 204 }) :
      route.fulfill({ json: { operation: 'lost', state: 'unknown', reason: 'receipt-retired' } }));
    else if (endpoint === 'prepare') await route.fulfill({ json: { proof: 'b-proof' } });
    else if (endpoint === 'save') {
      expect(body).toMatchObject({ instance: saved.instance, revision: saved.revision, coverVersion: saved.coverVersion });
      saved = { ...saved, revision: 'b-shared', photos: [{ ...saved.photos[0], shared: true, visitorState: 'visible' }] };
      await route.fulfill({ json: { operation: body.operation, state: 'applied', savedRevision: saved.revision } });
    } else await route.fulfill({ status: 404 });
  }, undefined, () => visible);
  return {
    snapshot: { calls, current: () => saved, switchTo: (value: typeof receipt) => { receipt = value; } },
    setSnapshot: (value: typeof initial) => { visible = value; },
    replace: (value: typeof initial) => { saved = value; },
    readSaved: (storageKey = key) => page.evaluate(name => sessionStorage.getItem(name), storageKey)
  };
}
