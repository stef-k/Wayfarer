import { expect, test, type TestInfo, type Page } from '@playwright/test';
import { readFile, copyFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

const fixture = 'tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg';

/** Retains only explicitly requested screenshots and measurements outside the disposable fixture. */
async function capture(page: Page, info: TestInfo, name: string, measurements: object) {
    const png = info.outputPath(`${name}.png`);
    const json = info.outputPath(`${name}.json`);
    await page.screenshot({ path: png });
    await writeFile(json, JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        route: new URL(page.url()).pathname, viewport: page.viewportSize(), locale: await page.locator('html').getAttribute('lang'),
        ...measurements
    }, null, 2));
    await info.attach(name, { path: png, contentType: 'image/png' });
    const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (output) {
        await copyFile(png, join(output, `${name}.png`));
        await copyFile(json, join(output, `${name}.json`));
    }
}

test('planning photos styled cover stages after picker cancel without saving other Trip edits', async ({ context, page }, info) => {
    const config = loadSharedLayoutConfig();
    const id = process.env.WAYFARER_E2E_TRIP_ID!;
    const prefix = `**/trip-photos/${id}/planning/trip-cover/${id}`;
    const image = await readFile(fixture);
    const snapshot = page.waitForResponse(response => new URL(response.url()).pathname === `/api/trips/${id}/editor`);
    const attached = '6b043b9d-748c-4349-8ef9-3bc77552e350';
    const editedUrl = 'https://images.example.test/edited.jpg';
    let saved = false;
    const writes: (string | null)[] = [];
    await context.route(`${prefix}/owner`, async route => route.fulfill({ json: {
        instance: (await (await snapshot).json()).metadata.photoInstanceId,
        revision: saved ? 'new-revision' : 'old-revision', coverVersion: 'version',
        enabled: true, connected: true, coverUrl: null, photos: saved ? [{ id: attached, shared: false,
            availability: 'available', visitorState: 'owner-only', url: `/trip-photos/${id}/planning/trip-cover/${id}/owner-image/${attached}` }] : []
    } }));
    await context.route(`${prefix}/picker?*`, route => route.fulfill({ json: {
        items: ['Cove', 'Pines'].map(name => ({ key: name, handle: name, name })), more: false
    } }));
    await context.route(`${prefix}/picker-image?*`, route => route.fulfill({ body: image, contentType: 'image/jpeg',
        headers: { 'X-Wayfarer-Photo-Selection': new URL(route.request().url()).searchParams.get('handle')! } }));
    await context.route(`${prefix}/owner-image/*`, route => route.fulfill({ body: image, contentType: 'image/jpeg' }));
    await context.route(`${prefix}/prepare`, route => route.fulfill({ json: { proof: 'exact-attempt' } }));
    await context.route(`${prefix}/receipt`, route => route.fulfill({ status: 204 }));
    await context.route(`${prefix}/save`, async route => {
        const input = route.request().postDataJSON();
        expect(input).toMatchObject({ instance: (await (await snapshot).json()).metadata.photoInstanceId,
            kind: 'cover-photo', selections: ['Cove'], revision: 'old-revision' });
        writes.push(route.request().postData());
        if (writes.length === 1) return route.abort('timedout');
        expect(writes[1]).toBe(writes[0]);
        saved = true;
        return route.fulfill({ json: { operation: input.operation, state: 'applied', savedRevision: 'new-revision', changed: [attached] } });
    });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(config.username);
    await page.getByLabel('Password').fill(config.password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/Edit/${id}`);
    const form = page.locator('#trip-editor-metadata-form');
    await expect(form).not.toHaveAttribute('inert', '');
    const name = form.getByLabel('Name', { exact: true });
    await name.fill('Unsaved Trip name');
    await expect(name).toHaveValue('Unsaved Trip name');
    const url = form.getByLabel('Cover Image URL', { exact: true });
    await url.fill(editedUrl);
    const opener = page.getByRole('button', { name: 'Choose Immich cover' });
    await opener.click();
    const picker = page.getByRole('dialog', { name: 'Add photos' });
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await page.keyboard.press('Escape');
    await expect(opener).toBeFocused();
    await expect(url).toHaveValue(editedUrl);
    expect(writes).toHaveLength(0);
    await opener.click();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    const grid = await picker.locator('[data-picker-grid]').evaluate(node => ({
        display: getComputedStyle(node).display, columns: getComputedStyle(node).gridTemplateColumns
    }));
    expect(grid.display).toBe('grid');
    await capture(page, info, 'planning-cover-picker', grid);
    await picker.getByRole('button', { name: 'Use selected photo' }).click();
    expect(writes).toHaveLength(0);
    await expect(name).toHaveValue('Unsaved Trip name');
    await page.getByRole('button', { name: 'Save cover', exact: true }).click();
    await expect(page.locator('[data-photo-kind="trip-cover"] [data-photo-status]')).toContainText('Save unconfirmed');

    // On the real editor route, Retry must be actionable inside the modal with a newer selection.
    await opener.click();
    const pines = picker.getByRole('checkbox', { name: 'Pines' });
    await pines.check();
    await picker.getByRole('button', { name: 'Check original save' }).click();
    const retry = picker.getByRole('button', { name: 'Retry original save' });
    await retry.scrollIntoViewIfNeeded();
    const retryDisplay = await retry.evaluate(node => getComputedStyle(node).display);
    expect(retryDisplay).not.toBe('none');
    await capture(page, info, 'planning-cover-retry-in-picker', { retryDisplay, grid, selected: 'Pines', theme: 'default' });
    await retry.click();
    await expect(page.getByText('Saved choice — Owner only')).toBeVisible();
    await expect(pines).toBeChecked();
    await expect(name).toHaveValue('Unsaved Trip name');
    expect(writes).toHaveLength(2);
});

test('planning photos styled discovery card restores its normal map slot on foreground recheck', async ({ context, page }, info) => {
    const id = process.env.WAYFARER_E2E_TRIP_ID!;
    const live = `/trip-photos/${id}/planning/trip-cover/${id}/image/db0fb6ac-14c3-4f82-961f-e9a9dc201c5f`;
    const body = await readFile(fixture);
    let allowed = true;
    await context.route(`**/trip-photos/${id}/cover`, route =>
        route.fulfill({ json: { livePreviewUrl: allowed ? live : null } }));
    await context.route(`**${live}`, route => route.fulfill({ status: allowed ? 200 : 404, contentType: 'image/jpeg', body }));
    await page.goto('/Public/Trips?q=Shared+layout+browser+Trip&view=grid');
    const card = page.locator(`[data-trip-id="${id}"]`);
    const slot = card.locator('[data-live-cover]');
    const liveImage = slot.locator('[data-live-image]');
    await slot.scrollIntoViewIfNeeded();
    await expect(liveImage).toBeVisible();
    const coverStyle = await liveImage.evaluate(image => getComputedStyle(image).objectFit);
    expect(coverStyle).toBe('cover');
    await capture(page, info, 'planning-discovery-cover', { objectFit: coverStyle });
    allowed = false;
    // Chromium headless does not switch visibility reliably between tabs. Trigger the real foreground handler.
    await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
    await expect(liveImage).toBeHidden();
    await expect(slot.locator('[data-cover-fallback]')).toBeVisible();
    await expect(card).toContainText('Shared layout browser Trip');
    await capture(page, info, 'planning-discovery-fallback', {
        liveImageHidden: await liveImage.isHidden(), fallbackVisible: await slot.locator('[data-cover-fallback]').isVisible()
    });
});
