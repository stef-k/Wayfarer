import { expect, test, type Page, type Route } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

const origin = 'http://localhost:34193';

/** Mounts the shipped picker and cover controls, with only the photo transport supplied by the test. */
async function mountPhotos(page: Page, kind: string, respond: (route: Route, url: URL) => Promise<void>,
    cover?: { input: string; attempt: object }, snapshot = () => ({ name: 'Saved target', instance: 'lifetime' })) {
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
        <label>Cover Image URL <input value="${cover?.input ?? ''}"></label>
        ${section.replace('<section ', `<section data-instance="${instance}" `)}
        <script type="module">
          import { mountPhotoGallery } from '/wwwroot/js/Trip/photos/gallery.js';
          ${cover ? `sessionStorage.setItem(${JSON.stringify(key)}, ${JSON.stringify(JSON.stringify(cover.attempt))});` : ''}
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
