import { expect, test, type Page } from '@playwright/test';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

const day = '/User/Timeline/Chronological?viewType=day&year=2026&month=10&day=29&timeBasis=viewer&viewerZone=Europe%2FAthens';

/** Seeds real PostgreSQL Locations through the styled Create form and returns their saved identities. */
async function createStop(page: Page, longitude: string, time: string) {
    await page.goto('/User/Location/Create');
    await page.locator('#Latitude').fill('37.98');
    await page.locator('#Longitude').fill(longitude);
    await page.locator('#LocalTimestamp').fill(`2026-10-29T${time}`);
    await page.getByRole('button', { name: 'Add Location', exact: true }).click();
    await page.getByRole('link', { name: 'Open saved Location / Edit' }).click();
    return Number(await page.locator('#locationForm').getAttribute('data-location-id'));
}

/** Mounted Web decisions only. Real backend commit, admission and lost replies are tested against PostgreSQL/TLS. */
test('private Timeline photos styled placement and indexed consent', async ({ context, page }, info) => {
    test.setTimeout(110_000);
    const config = loadSharedLayoutConfig();
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(config.username);
    await page.getByLabel('Password').fill(config.password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    const a = await createStop(page, '23.72', '10:05');
    // Keep both real stops within the match radius of the photo, but beyond Leaflet’s 50 px cluster at Fit zoom 16.
    const b = await createStop(page, '23.7216', '10:12');
    const facts = { instant: '2026-10-29T08:09:00Z', zone: 'Europe/Athens', latitude: 37.9802, longitude: 23.72078 };
    const stop = (id: number) => ({
        id, version: id === a ? 'v-a' : 'v-b', zone: 'Europe/Athens', instant: id === a ? '2026-10-29T08:05:00Z' : '2026-10-29T08:12:00Z'
    });
    let enabled = false, placement = 0, shared = false;
    let searches = 0;
    const prefix = '**/timeline-photos/owner/';
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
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
    await context.route(prefix + 'preview', route => route.fulfill({ body: image, contentType: 'image/jpeg',
        headers: { 'X-Wayfarer-Photo-Selection': 'preview-digest-bound' } }));
    await context.route(prefix + 'review', route => {
        const input = route.request().postDataJSON();
        return route.fulfill({ json: { review: input.kind === 'share' ? 'share-reviewed' : `add-${input.location}`,
            kind: input.kind === 'share' ? 'share' : 'add', label: 'Coast.jpg', target: stop(input.location), facts } });
    });
    await context.route(prefix + 'prepare', route => route.fulfill({ json: { proof: 'exact-attempt' } }));
    await context.route(prefix + 'save', route => {
        const input = route.request().postDataJSON();
        if (input.review === 'share-reviewed') {
            expect(input.confirmIndexed && input.showPublic).toBe(true);
            shared = true;
        } else {
            expect(input.review).toBe(`add-${b}`);
            placement = b;
        }
        return route.fulfill({ json: { operation: input.operation, state: 'applied', location: placement,
            asset: 'asset-history', savedUse: 'saved-use', kind: shared ? 'share' : 'add' } });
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
    await modal.getByRole('button', { name: 'Add photo here' }).click();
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
    await modal.screenshot({ path: join(output, 'timeline-photos-indexed-consent.png') });
    await modal.getByRole('button', { name: 'Keep private', exact: true }).click();
    expect(shared).toBe(false);
    await modal.getByRole('button', { name: 'Review sharing' }).click();
    await modal.getByRole('checkbox', { name: /I know where and when/ }).check();
    await publish.click();
    await expect(modal.getByText('Saved choice — Show on public Timeline')).toBeVisible();
    await writeFile(join(output, 'timeline-photos-styled.json'), JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        route: new URL(page.url()).pathname, viewport: page.viewportSize(), locale: await page.locator('html').getAttribute('lang'),
        style, stopIds: [a, b], selected: b, boundary: 'real styled Web shell and Locations, controlled Timeline photo routes'
    }, null, 2));
});
