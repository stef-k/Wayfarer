import type { EditorTripState } from '../../../ClientApps/trip-editor/src/types';
import type { StructureRoute } from '../../../ClientApps/trip-editor/src/recovery/structureRoutes';
import { textContrast } from './textContrast';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { mkdir, writeFile } from 'node:fs/promises';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Use the mounted Development editor's own protected transport for both creates. */
const addSegment = async (page: Page, tripId: string) => {
  const endpoint = `/api/trips/${tripId}/editor`;
  // The Viewer opens its Editor in another page of the same authenticated context.
  await page.context().route(url => url.pathname === endpoint || url.pathname.startsWith(endpoint + '/'), route =>
    route.fallback({ headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '4' } }));
  const owner = page.waitForResponse(response => new URL(response.url()).pathname === endpoint);
  await page.goto(`/User/Trip/Edit/${tripId}`);
  const response = await owner;
  expect(response.status()).toBe(200);
  expect(response.headers()['x-wayfarer-trip-dispatch']).toBe('4');

  return page.evaluate(async ({ endpoint, state }: { endpoint: string; state: EditorTripState }) => {
    const entry = document.querySelector<HTMLScriptElement>('script[src$="/trip-editor/src/main.ts"]')!;
    const moduleUrl = (path: string) => new URL(path, entry.src).href;
    const { structureRoute } = await import(moduleUrl('recovery/structureRoutes.ts'));
    const { issueStructure, sendStructure } = await import(moduleUrl('recovery/receiptStructure.ts'));
    const { placeCreationOriginals } = await import(moduleUrl('api/creationTypes.ts'));
    const token = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input')!.value;
    const account = document.querySelector<HTMLElement>('#trip-editor-app')!.dataset.accountId!;
    const trip = state.tripId;
    if (state.ownerId !== account || endpoint !== `/api/trips/${trip}/editor`) throw new Error('Unexpected Trip owner');

    /** The editor validates the issued proof and the correlated terminal receipt. */
    const create = async (route: StructureRoute, payload: object) => {
      const dispatch = await issueStructure(route, account, trip, token, payload);
      const receipt = await sendStructure(endpoint, token, dispatch);
      if (receipt.state !== 'applied') throw new Error(`${route.kind}: ${receipt.code ?? receipt.state}`);
      return receipt.result;
    };
    const region = state.regionOrder[0];
    const from = state.placeOrderByRegionId[region][0];
    const to = await create(structureRoute(endpoint, trip, 'place-create', { type: 'region', id: region }), {
      expected: { regionId: region, places: placeCreationOriginals(state)[region] },
      value: { name: 'Panorama <north> & south', notesHtml: '', location: { latitude: 38.05, longitude: 24 },
        iconName: 'marker', markerColor: 'bg-blue', address: '', reverseGeocode: false }
    });

    // The destination has no stored anchor until the Place receipt commits.
    const read = await fetch(endpoint, { cache: 'no-store', headers: { 'X-Wayfarer-Trip-Replacement': '1' } });
    if (!read.ok || read.headers.get('X-Wayfarer-Trip-Dispatch') !== '4') throw new Error('Protected owner refresh failed');
    const fresh: EditorTripState = await read.json();
    const originals = fresh.segmentReceiptOriginals!;
    const anchors = originals.anchors.filter(row => row.placeId === from || row.placeId === to.id);
    // Manual duration requires an active profile with a derivable automatic estimate.
    const mode = fresh.options.transportModes.find(option => (option.speedKmh ?? 0) > 0);
    if (!mode || anchors.length !== 2) throw new Error('Missing Segment profile or anchors');
    const result = await create(structureRoute(endpoint, trip, 'segment-create', { type: 'trip', id: trip }), {
      expected: { anchors, segmentOrder: originals.segmentOrder },
      value: { title: 'Coastal <walk> & lookout', fromPlaceId: from, toPlaceId: to.id,
        waypointPlaceIds: [], waypointRouteVertexIndices: [], mode: mode.value,
        estimatedDistanceKm: null, estimatedDurationMinutes: 42, estimatedDurationSource: 'Manual',
        durationChange: { kind: 'setManual', minutes: 42 }, notesHtml: '', aggregateConcurrencyToken: null,
        route: { type: 'LineString', coordinates: [[23.73, 37.98], [24, 38.05]] } }
    });
    return result.segment.id as string;
  }, { endpoint, state: await response.json() });
};

/** Native keyboard input targets only a visible Chromium window owned by the Playwright worker. */
const nativeKeyboard = () => {
  const tool = process.env.WAYFARER_NATIVE_KEYBOARD_TOOL ?? 'xdotool';
  const run = (...args: string[]) => execFileSync(tool, args, { encoding: 'utf8' }).trim();
  const windows = run('search', '--onlyvisible', '--class', 'chrome|chromium').split(/\s+/);
  const window = windows.find(candidate => {
    let pid = Number(run('getwindowpid', candidate));
    for (let depth = 0; pid > 1 && depth < 20; depth++) {
      if (pid === process.pid) return true;
      const stat = readFileSync(`/proc/${pid}/stat`, 'utf8');
      pid = Number(stat.slice(stat.lastIndexOf(')') + 2).split(' ')[1]);
    }
    return false;
  });
  if (!window) throw new Error('No visible Chromium window owned by this worker');
  run('windowfocus', '--sync', window);
  return (...options: string[]) => run('key', '--window', window, '--clearmodifiers', ...options);
};

/** Captures the actual Greek controls through responsive reflow and native browser zoom. */
const captureDarkLayouts = async (editor: Page, folder: string) => {
  if (await editor.locator('body').getAttribute('data-bs-theme') !== 'dark') await editor.locator('#themeToggle').click();
  await expect(editor.locator('body')).toHaveAttribute('data-bs-theme', 'dark');
  const language = editor.locator('#language-open');
  const toolbarAction = editor.locator('.trip-editor-toolbar__actions button:enabled').first();
  const verify = async (control: Locator) => {
    await expect.poll(() => textContrast(control)).toBeGreaterThanOrEqual(4.5);
    return textContrast(control);
  };
  await editor.locator('#themeToggle').blur();
  const desktop = { language: await verify(language), toolbar: await verify(toolbarAction) };
  await editor.screenshot({ path: `${folder}/greek-dark.png` });

  await editor.setViewportSize({ width: 390, height: 900 });
  expect(await editor.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
  const toggler = editor.locator('#mainNavbar .navbar-toggler');
  const navbar = editor.locator('#mainNavbarCollapse');
  await toggler.click();
  await expect(navbar).toHaveClass(/\bshow\b/);
  await language.scrollIntoViewIfNeeded();
  await expect(language).toBeInViewport({ ratio: 1 });
  const narrow = { language: await verify(language) };
  await editor.screenshot({ path: `${folder}/greek-narrow.png` });
  await toggler.click();
  await expect(navbar).toBeHidden();

  await editor.setViewportSize({ width: 1536, height: 1024 });
  await editor.bringToFront();
  const metrics = () => editor.evaluate(() => ({ innerWidth, dpr: devicePixelRatio,
    scale: visualViewport?.scale, cssZoom: getComputedStyle(document.documentElement).zoom }));
  const key = nativeKeyboard();
  key('ctrl+0');
  const before = await metrics();
  try {
    // Chromium can coalesce a burst of native shortcuts while reflowing the previous step.
    for (let step = 0; step < 5; step++) {
      const previous = (await metrics()).dpr;
      key('ctrl+plus');
      await expect.poll(async () => (await metrics()).dpr).toBeGreaterThan(previous);
    }
    const after = await metrics();
    expect(after.dpr).toBe(before.dpr * 2);
    expect(before.innerWidth / after.innerWidth).toBe(2);
    expect(after.scale).toBe(before.scale);
    expect(after.cssZoom).toBe(before.cssZoom);
    expect(await editor.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
    const checkPlan = editor.locator('.plan-check > .trip-editor-panel__line button').first();
    await editor.evaluate(() => window.scrollTo(0, 0));
    await expect(checkPlan).toBeInViewport({ ratio: 1 });
    const native = { checkPlan: await verify(checkPlan) };
    await editor.screenshot({ path: `${folder}/greek-native-200.png` });
    await writeFile(`${folder}/native-zoom.json`, JSON.stringify({ before, after }, null, 2));
    await writeFile(`${folder}/dark-contrast.json`, JSON.stringify({ desktop, narrow, native }, null, 2));
  } finally {
    key('ctrl+0');
  }
};

test('Area 1 Viewer to Editor language journey', async ({ page }, info) => {
  test.setTimeout(120_000);
  page.setDefaultTimeout(15_000);
  const credentials = loadSharedLayoutConfig();
  const folder = process.env.WAYFARER_LANGUAGE_EVIDENCE ?? info.outputPath('captures');
  await mkdir(folder, { recursive: true });
  await page.setViewportSize({ width: 1536, height: 1024 });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(credentials.username);
  await page.getByLabel('Password').fill(credentials.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);

  const tripId = process.env.WAYFARER_E2E_TRIP_ID!;
  const segment = await addSegment(page, tripId);
  const viewer = `/User/Trip/View/${tripId}?lat=37.5&lon=23.1&zoom=9&seg=${segment}&ref=kept#guide`;
  await page.goto(viewer);
  const root = page.locator('#trip-view');
  await expect(root).toHaveAttribute('data-active-segment-id', segment);
  await expect(page.locator('html')).toHaveAttribute('lang', 'en-US');
  await expect(page).toHaveURL(url => url.hash === '#guide' && Number(url.searchParams.get('lat')) === 37.5);
  await page.getByRole('button', { name: 'Language', exact: true }).click();
  await page.locator('#language-dialog input[value="el-GR"]').check();
  await page.getByRole('button', { name: 'Apply', exact: true }).click();
  await expect(page.locator('html')).toHaveAttribute('lang', 'el-GR');
  await expect(root).toHaveAttribute('data-active-segment-id', segment);
  await expect(page).toHaveURL(url => url.hash === '#guide' && Number(url.searchParams.get('lat')) === 37.5
    && Number(url.searchParams.get('lon')) === 23.1 && url.searchParams.get('zoom') === '9'
    && url.searchParams.get('ref') === 'kept');
  await expect(page.getByRole('button', { name: 'Απόκρυψη πλαϊνής στήλης' })).toBeVisible();
  await page.getByRole('button', { name: 'Περισσότερες ενέργειες' }).click();
  const [editor] = await Promise.all([page.context().waitForEvent('page'), page.getByRole('link', { name: 'Επεξεργασία', exact: true }).click()]);
  await expect(editor.locator('html')).toHaveAttribute('lang', 'el-GR');
  editor.setDefaultTimeout(15_000);
  // Recovery can replace early input while the settings form is still inert.
  const form = editor.locator('#trip-editor-metadata-form');
  await expect(form).not.toHaveAttribute('inert', '');
  // The label includes the validation message after submission.
  const name = form.getByRole('textbox', { name: /^Όνομα(?:\s|$)/ });
  const original = await name.inputValue();
  await name.fill(' ');
  await expect(name).toHaveValue(' ');
  await editor.getByRole('button', { name: 'Αποθήκευση ρυθμίσεων και συνέχεια' }).click();
  await expect(editor.getByText(/Το όνομα (είναι υποχρεωτικό|πρέπει να έχει)/)).toBeVisible();
  await name.fill(original);
  await captureDarkLayouts(editor, folder);
});

/** Waits for the actual Place details to mount before checking the camera retained by the Viewer. */
test('Area 1 delayed Place focus retains the linked camera and Segment', async ({ page }) => {
  const { username, password } = loadSharedLayoutConfig();
  await page.setViewportSize({ width: 1536, height: 1024 });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);

  const tripId = process.env.WAYFARER_E2E_TRIP_ID!;
  const segment = await addSegment(page, tripId);
  const viewer = `/User/Trip/View/${tripId}`;
  await page.goto(viewer);
  const place = await page.locator('.place-list-item').first().getAttribute('data-place-id');
  expect(place).toBeTruthy();

  const details = page.locator('#sidebar-secondary [data-details-content]');
  await page.goto(`${viewer}?lat=37.5&lon=23.1&zoom=9&seg=${segment}&placeId=${place}#guide`);
  await expect(details.locator('.btn-back')).toBeVisible();
  await expect(page.locator('.selected-marker')).toHaveCount(1);
  await expect(page.locator('#trip-view')).toHaveAttribute('data-active-segment-id', segment);
  await expect(page).toHaveURL(url => Number(url.searchParams.get('lat')) === 37.5
    && Number(url.searchParams.get('lon')) === 23.1 && url.searchParams.get('zoom') === '9'
    && url.searchParams.get('placeId') === place && url.hash === '#guide', { timeout: 2000 });

  await details.locator('.btn-back').click();
  await page.locator(`.place-list-item[data-place-id="${place}"]`).click();
  await expect(details.locator('.btn-back')).toBeVisible();
  await expect(page).toHaveURL(url => Number(url.searchParams.get('zoom')) >= 12);

  await page.goto(`${viewer}?placeId=${place}`);
  await expect(details.locator('.btn-back')).toBeVisible();
  await expect(page).toHaveURL(url => Number(url.searchParams.get('zoom')) >= 12);
});
