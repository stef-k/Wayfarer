import { expect, test, type Page, type Route } from '@playwright/test';
import { readFile } from 'node:fs/promises';

const origin = 'http://localhost:34193';

/** Mounts the shipped picker and cover controls, with only the photo transport supplied by the test. */
async function mountPhotos(page: Page, kind: string, respond: (route: Route, url: URL) => Promise<void>, cover?: { input: string; attempt: object }) {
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
      await route.fulfill({ contentType: 'text/html', body: `
        <label>Cover Image URL <input value="${cover?.input ?? ''}"></label>
        ${section}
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
