import { expect, test, type Page } from '@playwright/test';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

const day = '/User/Timeline/Chronological?viewType=day&year=2026&month=10&day=29&timeBasis=viewer&viewerZone=Europe%2FAthens';
const photoFixture = 'tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg';

/** Signs into the normal Web shell using the run-owned account. */
async function signIn(page: Page) {
    const config = loadSharedLayoutConfig();
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(config.username);
    await page.getByLabel('Password').fill(config.password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    return config.username;
}

/** Seeds real PostgreSQL Locations through the styled Create form and returns their saved identities. */
async function createStop(page: Page, longitude: string, time: string, notes?: string) {
    await page.goto('/User/Location/Create');
    await page.locator('#Latitude').fill('37.98');
    await page.locator('#Longitude').fill(longitude);
    await page.locator('#LocalTimestamp').fill(`2026-10-29T${time}`);
    if (notes) await page.locator('.rich-notes-content').fill(notes);
    await page.getByRole('button', { name: 'Add Location', exact: true }).click();
    await page.getByRole('link', { name: 'Open saved Location / Edit' }).click();
    return Number(await page.locator('#locationForm').getAttribute('data-location-id'));
}

/** Mounted Web decisions only. Real backend commit, admission and lost replies are tested against PostgreSQL/TLS. */
test('private Timeline photos styled placement and indexed consent', async ({ context, page }, info) => {
    test.setTimeout(110_000);
    await signIn(page);
    const a = await createStop(page, '23.72', '10:05');
    // Keep both real stops within the match radius of the photo, but beyond Leaflet’s 50 px cluster at Fit zoom 16.
    const b = await createStop(page, '23.7216', '10:12');
    const facts = { instant: '2026-10-29T08:09:00Z', zone: 'Europe/Athens', latitude: 37.9802, longitude: 23.72078 };
    const stop = (id: number) => ({
        id, version: id === a ? 'v-a' : 'v-b', zone: 'Europe/Athens', instant: id === a ? '2026-10-29T08:05:00Z' : '2026-10-29T08:12:00Z'
    });
    let enabled = false, placement = 0, shared = false;
    let replaced = false;
    let searches = 0;
    const prefix = '**/timeline-photos/owner/';
    const image = await readFile(photoFixture);
    const writes: string[] = [];
    page.on('request', request => {
        const action = /^\/timeline-photos\/owner\/(prepare|save)$/.exec(new URL(request.url()).pathname)?.[1];
        if (request.method() === 'POST' && action) writes.push(action);
    });
    await context.route(prefix + 'settings', route => {
        if (route.request().method() === 'POST') {
            enabled = route.request().postDataJSON().enabled;
            return route.fulfill({ status: 204 });
        }
        return route.fulfill({ json: { connected: true, available: true, settings: { revision: 'r1', enabled, metres: 100, minutes: 15 },
            limits: { minMetres: 50, maxMetres: 5000, minMinutes: 1, maxMinutes: 120 } } });
    });
    await context.route(prefix + 'day?*', route => {
        searches++;
        return route.fulfill({ json: { state: 'exhausted', checked: 1, photos: [{ handle: 'photo', label: 'Coast.jpg',
            facts, attachedAt: placement || null, matches: [a, b].map((id, index) => ({ ...stop(id), location: id, metres: index ? 75 : 72,
                added: placement === id, dismissed: false })) }] } });
    });
    await context.route(prefix + 'stop/*', route => {
        const id = Number(new URL(route.request().url()).pathname.split('/').pop());
        return route.fulfill({ json: { stop: stop(id), connected: true, added: placement === id
            ? [{ handle: 'saved', preview: 'photo', shared, label: 'Coast.jpg' }] : [] } });
    });
    await context.route(prefix + 'catalog?page=1', route => route.fulfill({ json: { more: false,
        items: [{ label: 'New Coast preview.jpg', handle: 'changed-catalog-photo' }] } }));
    await context.route(prefix + 'preview', route => route.fulfill({ body: image, contentType: 'image/jpeg',
        headers: { 'X-Wayfarer-Photo-Selection': route.request().headers()['x-wayfarer-photo-reference'] === 'changed-catalog-photo'
            ? 'changed-preview-digest' : 'preview-digest-bound' } }));
    await context.route(prefix + 'review', route => {
        const input = route.request().postDataJSON();
        const kind = input.kind === 'share' ? 'share' : input.handle === 'changed-preview-digest' ? 'replace' : 'add';
        return route.fulfill({ json: { review: `${kind}-${input.location}`, kind, label: 'Coast.jpg', target: stop(input.location), facts } });
    });
    await context.route(prefix + 'prepare', route => route.fulfill({ json: { proof: 'exact-attempt' } }));
    await context.route(prefix + 'save', route => {
        const input = route.request().postDataJSON();
        const kind = input.review.split('-')[0];
        expect(input.review).toBe(`${kind}-${b}`);
        if (kind === 'share') {
            expect(input.confirmIndexed && input.showPublic).toBe(true);
            shared = true;
        } else if (kind === 'replace') {
            expect(input.confirmIndexed || input.showPublic).toBe(false);
            expect(placement).toBe(b);
            replaced = true;
            shared = false;
        } else {
            expect(kind).toBe('add');
            placement = b;
        }
        return route.fulfill({ json: { operation: input.operation, state: 'applied', location: placement,
            asset: 'asset-history', savedUse: 'saved-use', kind } });
    });
    await context.route(prefix + 'placement', route => route.fulfill({ json: { state: 'attached', location: stop(b), handle: 'saved', revision: 'saved-use' } }));

    await page.goto(day);
    await page.getByLabel('Match Immich photos').check();
    await page.getByRole('button', { name: 'Save matching settings' }).click();
    await expect(page.getByText('Search complete. 1 provider rows checked.')).toBeVisible();
    await expect(page.locator('#timeline-summary')).toContainText('2 known');
    const modal = page.locator('#locationModal');
    await page.locator(`#mapContainer [title="Record ${a}"]`).click();
    await expect(modal.getByText('Immich’s indexed time and position')).toBeVisible();
    await expect(modal.getByText(/72 m/)).toContainText(`Record ${a}`);
    await expect(modal.getByText(/75 m/)).toContainText(`Record ${b}`);
    expect(searches).toBe(1);
    await modal.getByRole('button', { name: 'Load photo preview' }).click();
    const preview = modal.getByRole('img', { name: 'Coast.jpg' });
    await expect(preview).toBeVisible();
    const style = await preview.evaluate(node => ({ maxWidth: getComputedStyle(node).maxWidth,
        modalOverflow: getComputedStyle(node.closest('.modal-body')!).overflowY }));
    expect(style).toEqual({ maxWidth: '100%', modalOverflow: 'auto' });
    const output = process.env.WAYFARER_BROWSER_EVIDENCE_DIRECTORY || info.outputDir;
    await mkdir(output, { recursive: true });
    await modal.screenshot({ path: join(output, 'timeline-photos-two-stops.png') });
    await modal.getByText(/75 m/).locator('..').getByRole('button', { name: 'Choose this stop' }).click();
    const add = modal.getByRole('button', { name: 'Add photo here' });
    await expect(add).toBeVisible();
    await expect(modal.getByText(`Add this photo to Record ${b} ·`, { exact: false })).toContainText('It will be owner only.');
    await add.click();
    await expect.poll(() => placement).toBe(b);
    await modal.locator('.btn-close').click();
    await page.locator(`#mapContainer [title="Record ${b}"]`).click();
    await expect(modal.getByText('Saved choice — Owner only')).toBeVisible();
    await modal.locator('.btn-close').click();
    await page.locator('#showRecords').click();
    await page.locator(`#recordRows [data-location-id="${b}"]`).click();
    await expect(modal.getByText('Saved choice — Owner only')).toBeVisible();

    await modal.getByRole('button', { name: 'Review sharing' }).click();
    await expect(modal.getByText('Immich’s indexed time may come from file dates.', { exact: false })).toBeVisible();
    await expect(modal.getByText('Point 37.9802, 23.72078 · Time 2026-10-29T08:09:00Z · Indexed zone Europe/Athens')).toBeVisible();
    const publish = modal.getByRole('button', { name: 'Show on public Timeline', exact: true });
    await expect(publish).toBeDisabled();
    const consentUrl = new URL(page.url());
    await modal.screenshot({ path: join(output, 'timeline-photos-indexed-consent.png') });
    expect(writes).toEqual(['prepare', 'save']);
    await modal.getByRole('button', { name: 'Keep private', exact: true }).click();
    await expect(publish).toHaveCount(0);
    const keepPrivateWrites = writes.length - 2;
    expect(keepPrivateWrites).toBe(0);
    expect(shared).toBe(false);
    await modal.getByRole('button', { name: 'Review sharing' }).click();
    await modal.getByRole('checkbox', { name: /I know where and when/ }).check();
    await publish.click();
    await expect(modal.getByText('Saved choice — Show on public Timeline')).toBeVisible();
    expect(writes).toEqual(['prepare', 'save', 'prepare', 'save']);

    await modal.getByRole('button', { name: 'Add Immich photo' }).click();
    const pickerRow = modal.getByText('New Coast preview.jpg', { exact: true }).locator('..');
    await pickerRow.getByRole('button', { name: 'Load photo preview' }).click();
    const newPreview = pickerRow.getByRole('img', { name: 'New Coast preview.jpg' });
    await expect.poll(() => newPreview.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBeGreaterThan(0);
    const reviewReplacement = pickerRow.getByRole('button', { name: 'Review placement' });
    await reviewReplacement.click();
    const replace = modal.getByRole('button', { name: 'Replace privately' });
    await expect(modal.getByText(`Replace the preview at Record ${b} ·`, { exact: false })).toContainText('retires its previous public link');
    await replace.scrollIntoViewIfNeeded();
    const replacementPreviewMaxWidth = await newPreview.evaluate(node => getComputedStyle(node).maxWidth);
    expect(replacementPreviewMaxWidth).toBe('100%');
    await modal.screenshot({ path: join(output, 'timeline-photos-private-replacement.png') });
    await replace.locator('..').getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(replace).toHaveCount(0);
    await expect(modal.getByText('Saved choice — Show on public Timeline')).toBeVisible();
    const cancelledReplacementWrites = writes.length - 4;
    expect(cancelledReplacementWrites).toBe(0);
    await reviewReplacement.click();
    await replace.click();
    await expect(modal.getByText('Saved choice — Owner only')).toBeVisible();
    expect(replaced).toBe(true);
    expect(writes).toEqual(['prepare', 'save', 'prepare', 'save', 'prepare', 'save']);
    await modal.getByRole('button', { name: 'Review sharing' }).click();
    await expect(publish).toBeDisabled();
    await modal.getByRole('checkbox', { name: /I know where and when/ }).check();
    await publish.click();
    await expect(modal.getByText('Saved choice — Show on public Timeline')).toBeVisible();
    expect(writes).toEqual(['prepare', 'save', 'prepare', 'save', 'prepare', 'save', 'prepare', 'save']);
    await writeFile(join(output, 'timeline-photos-styled.json'), JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        route: consentUrl.pathname + consentUrl.search, viewport: page.viewportSize(), locale: await page.locator('html').getAttribute('lang'),
        style, stopIds: [a, b], selected: b, facts, keepPrivateWrites, replacementPreviewMaxWidth, cancelledReplacementWrites, writes,
        boundary: 'real styled Web shell and Locations, controlled Timeline photo routes'
    }, null, 2));
});

/** A real visitor marker and Notes on both public shells, with the same admitted photo response. */
test('visitor Timeline photos load on the full page only', async ({ context, page }, info) => {
    const username = await signIn(page);
    const notes = 'Shared stop Notes survive';
    const id = await createStop(page, '24.5', '12:00', notes);
    await page.goto('/User/Timeline/Settings');
    await page.getByRole('switch', { name: 'Make Timeline Public' }).check();
    await page.locator('#TimeThresholdDropdown').selectOption('1d');
    await Promise.all([
        page.waitForResponse(response => response.url().endsWith('/User/Timeline/UpdateSettings')
            && response.request().method() === 'POST' && response.status() === 302),
        page.getByRole('button', { name: 'Save Changes' }).click()
    ]);
    await context.clearCookies();

    const list = `/timeline-photos/visitor/${id}`;
    const imageUrl = `${list}/image/00a8e792-1445-4db4-bf63-9eb0785a7c23`;
    const image = await readFile(photoFixture);
    const requests: string[] = [];
    page.on('request', request => {
        const path = new URL(request.url()).pathname;
        if (request.method() === 'GET' && /^\/timeline-photos\/visitor\/\d+$/.test(path)) requests.push(path);
    });
    await context.route(`**${list}`, route => route.fulfill({ json: [imageUrl] }));
    await context.route(`**${imageUrl}`, route => route.fulfill({ body: image, contentType: 'image/jpeg' }));

    const modal = page.locator('#locationModal');
    const photo = modal.getByRole('img', { name: 'Timeline photo' });
    const output = process.env.WAYFARER_BROWSER_EVIDENCE_DIRECTORY || info.outputDir;
    await mkdir(output, { recursive: true });
    const surfaces = [];
    for (const embedded of [false, true]) {
        const before = requests.length;
        const route = `/Public/Users/Timeline/${encodeURIComponent(username)}${embedded ? '/embed' : ''}?lat=37.98&lng=24.5&zoom=16`;
        await page.goto(route);
        await page.locator('#mapContainer img.leaflet-marker-icon').click();
        await expect(modal.getByText('Coordinates:', { exact: true })).toBeVisible();
        await expect(modal.getByText(notes, { exact: true })).toBeVisible();
        if (!embedded) {
            await photo.scrollIntoViewIfNeeded();
            await expect.poll(() => photo.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBeGreaterThan(0);
        }
        await modal.screenshot({ path: join(output, `timeline-photos-visitor-${embedded ? 'embed' : 'full'}.png`) });
        surfaces.push({ embedded, route, requests: requests.slice(before), photos: await photo.count() });
    }
    await writeFile(join(output, 'timeline-photos-visitor.json'), JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION, stop: id, viewport: page.viewportSize(),
        locale: await page.locator('html').getAttribute('lang'), surfaces,
        boundary: 'real public stop and Notes, controlled admitted visitor list and image'
    }, null, 2));
    expect(surfaces.map(surface => surface.requests)).toEqual([[list], []]);
    expect(surfaces.map(surface => surface.photos)).toEqual([1, 0]);
});
