import { expect, test } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

const preview = () => readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
const rows = (...urls: string[]) => urls.map((url, index) => ({ url, position: index + 1, count: urls.length }));

test('styled public Place names the only preview that loads', async ({ context, page }) => {
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const source = `/trip-photos/${trip}/review-planning-image/`;
    const image = await preview();
    // Keep the real public route, itinerary and styles. Only the photo responses are controlled.
    await context.route('**/planning/place/*/visitor', route => route.fulfill({ json: rows(source + 'denied', source + 'visible') }));
    await context.route(`**${source}denied`, route => route.fulfill({ status: 404 }));
    await context.route(`**${source}visible`, route => route.fulfill({ body: image, contentType: 'image/jpeg' }));

    await page.goto(`/Public/Trips/${trip}`);
    const gallery = page.locator('[data-planning-gallery][data-photo-kind=place]').first();
    await expect(gallery.locator('a')).toHaveCount(1);
    const retained = gallery.getByRole('img');
    await expect(retained).toHaveJSProperty('naturalWidth', 64);
    await expect(gallery).toHaveCSS('display', 'flex');
    await expect(retained).toHaveCSS('width', '48px');
    await expect(page.locator('#trip-view')).toBeVisible();

    const evidence = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (evidence) {
        const facts = await retained.evaluate(img => ({ width: img.getBoundingClientRect().width,
            galleryDisplay: getComputedStyle(img.parentElement!.parentElement!).display, locale: document.documentElement.lang,
            theme: document.documentElement.getAttribute('data-bs-theme') }));
        await writeFile(join(evidence, 'planning-gallery.json'), JSON.stringify({
            revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION, route: new URL(page.url()).pathname,
            viewport: page.viewportSize(), accessibility: await retained.ariaSnapshot(), ...facts
        }));
        await gallery.screenshot({ path: join(evidence, 'planning-gallery.png') });
    }
    await expect(retained).toHaveAccessibleName('Photo 1 of 1');
});

test('mounted planning galleries preserve listing order and omit a wholly denied gallery', async ({ page }) => {
    const origin = 'http://localhost:34193';
    const image = await preview();
    const releaseFirst = Promise.withResolvers<void>();
    await page.route(`${origin}/**`, async route => {
        const path = new URL(route.request().url()).pathname;
        if (path === '/') return route.fulfill({ contentType: 'text/html', body: `
            <section>Region details<div data-planning-gallery data-photo-trip="trip" data-photo-kind="region" data-photo-target="region" hidden></div></section>
            <section><button>Area details</button><div data-planning-gallery data-photo-trip="trip" data-photo-kind="area" data-photo-target="area" hidden></div></section>
            <script type="module" src="/publicPlanning.js"></script>` });
        if (path === '/publicPlanning.js') return route.fulfill({ contentType: 'application/javascript',
            body: await readFile('wwwroot/js/Trip/photos/publicPlanning.js') });
        if (path.endsWith('/region/visitor')) return route.fulfill({ json: rows('/first', '/denied', '/second') });
        if (path.endsWith('/area/visitor')) return route.fulfill({ json: rows('/area-denied') });
        if (path === '/first') await releaseFirst.promise;
        if (path === '/first' || path === '/second') return route.fulfill({ body: image, contentType: 'image/jpeg' });
        return route.fulfill({ status: 404 });
    });

    const secondDelivered = page.waitForEvent('requestfinished', request => request.url() === `${origin}/second`);
    const denied = page.waitForEvent('requestfinished', request => request.url() === `${origin}/area-denied`);
    await page.goto(origin, { waitUntil: 'domcontentloaded' });
    try { await secondDelivered; } finally { releaseFirst.resolve(); }
    await denied;
    const region = page.locator('[data-photo-kind=region]');
    const links = region.getByRole('link');
    await expect(links).toHaveCount(2);
    await expect(links.nth(0)).toHaveAttribute('href', '/first');
    await expect(links.nth(0)).toHaveAccessibleName('Photo 1 of 2');
    await expect(links.nth(1)).toHaveAttribute('href', '/second');
    await expect(links.nth(1)).toHaveAccessibleName('Photo 2 of 2');
    await expect(page.locator('[data-photo-kind=area]')).toBeHidden();
    await page.getByRole('button', { name: 'Area details' }).click();
});
