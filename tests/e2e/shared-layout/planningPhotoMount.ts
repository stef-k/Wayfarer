import type { Page, Route } from '@playwright/test';
import { readFile } from 'node:fs/promises';

const origin = 'http://localhost:34193';

/** Mounts the shipped picker and cover controls, with only the photo transport supplied by the test. */
export async function mountPhotos(page: Page, kind: string, respond: (route: Route, url: URL) => Promise<void>,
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
export const tile = (key: string) => ({ key, handle: key, name: key });
/** Initially verified state of the mounted target. */
export const owner = { instance: 'lifetime', revision: 'original', coverVersion: 'original-url', enabled: true, connected: true, photos: [] };
