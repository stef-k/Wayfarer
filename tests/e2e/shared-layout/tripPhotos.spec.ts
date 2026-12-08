import { expect, test } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

test('styled Trip picker keeps a refused preview across another save and corrects it deliberately', async ({ context, page }) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const prefix = `**/trip-photos/${trip}`;
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    const freshImage = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/resize.jpeg');
    const writes: { action: string; body: string | null; proof?: string }[] = [];
    const receiptStarted = Promise.withResolvers<void>();
    const releaseReceipt = Promise.withResolvers<void>();
    let instance = '';
    let refusedOperation = '';
    let pinesOperation = '';
    let revision = 'reviewed';
    let changed = false;
    /** Simulate the saved gallery, including a same-digest add leaving the existing attachment in place. */
    const privatePhoto = (id: string) => ({ id, shared: false, availability: 'available',
        visitorState: 'owner-only', url: `/trip-photos/${trip}/owner-image/${id}` });
    let photos: ReturnType<typeof privatePhoto>[] = [];

    // The real styled route owns the interaction. The routed PostgreSQL test owns admission and persistence.
    await context.route(`${prefix}/owner`, async route => {
        instance ||= await route.request().frame().locator('#trip-photos').getAttribute('data-instance') ?? '';
        return route.fulfill({ json: { instance, revision, profileRevision: 'same-source',
            enabled: true, connected: true, photos } });
    });
    await context.route(`${prefix}/picker?*`, route => route.fulfill({ json: {
        items: ['Pines', 'Cove'].map(name => ({ key: name, handle: name, name })), more: false
    } }));
    await context.route(`${prefix}/picker-image?*`, route => {
        const name = new URL(route.request().url()).searchParams.get('handle')!;
        const fresh = changed && name === 'Cove';
        return route.fulfill({ contentType: 'image/jpeg', body: fresh ? freshImage : image,
            headers: { 'X-Wayfarer-Photo-Selection': fresh ? 'Cove-fresh' : name } });
    });
    await context.route(`${prefix}/owner-image/*`, route => route.fulfill({ contentType: 'image/jpeg', body: image }));
    await context.route(`${prefix}/prepare`, route => {
        writes.push({ action: 'prepare', body: route.request().postData() });
        return route.fulfill({ json: { proof: `permit-${route.request().postDataJSON().operation}` } });
    });
    await context.route(`${prefix}/receipt`, async route => {
        expect(route.request().method()).toBe('GET');
        const proof = route.request().headers()['x-wayfarer-trip-attempt'];
        if (pinesOperation) {
            expect(proof).toBe(`permit-${pinesOperation}`);
            revision = 'pines-saved';
            photos = [privatePhoto('Pines')];
            return route.fulfill({ json: { operation: pinesOperation, state: 'applied', savedRevision: revision } });
        }
        expect(proof).toBe(`permit-${refusedOperation}`);
        receiptStarted.resolve();
        await releaseReceipt.promise;
        return route.fulfill({ json: { operation: refusedOperation, state: 'refused', reason: 'selection-changed',
            selectionFailures: [{ index: 1, reason: 'selection-changed' }] } });
    });
    await context.route(`${prefix}/save`, route => {
        const request = route.request();
        const edit = request.postDataJSON();
        const proof = request.headers()['x-wayfarer-trip-attempt'];
        expect(request.postData()).toBe(writes.at(-1)?.body);
        expect(proof).toBe(`permit-${edit.operation}`);
        expect(edit).toMatchObject({ instance, revision, kind: 'add' });
        writes.push({ action: 'save', body: request.postData(), proof });
        if (writes.length === 2) {
            expect(edit.selections).toEqual(['Pines', 'Cove']);
            refusedOperation = edit.operation;
            return route.abort('timedout');
        }
        if (writes.length === 4) {
            expect(edit.selections).toEqual(['Pines']);
            pinesOperation = edit.operation;
            return route.abort('timedout');
        }
        expect(edit.selections).toEqual(['Pines', 'Cove-fresh']);
        revision = 'corrected';
        photos = [...photos, privatePhoto('Cove-fresh')];
        return route.fulfill({ json: { operation: edit.operation, state: 'applied', savedRevision: revision } });
    });

    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const gallery = page.locator('#trip-photos');
    const rows = gallery.locator('[data-photo-gallery] > li');
    const add = gallery.getByRole('button', { name: 'Add photos' });
    await add.click();
    const picker = page.getByRole('dialog', { name: 'Add photos' });
    const pines = picker.getByRole('checkbox', { name: 'Pines' });
    const cove = picker.getByRole('checkbox', { name: 'Cove' });
    const save = picker.getByRole('button', { name: 'Add selected' });
    const tray = picker.locator('[data-picker-selected] li');
    const notice = picker.locator('[data-picker-save-status]');
    await pines.check();
    await cove.check();
    expect(writes).toHaveLength(0);
    await save.click();
    await expect(notice).toContainText('Save unconfirmed');
    let beforeReceipt: (string | null)[] = [];
    try {
        await page.reload();
        await receiptStarted.promise;
        await add.click();
        await expect(tray).toHaveText(['Pines Remove', 'Cove Remove']);
        await expect(save).toBeDisabled();
        beforeReceipt = await tray.allTextContents();
    } finally { releaseReceipt.resolve(); }
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove Preview changed.']);
    await expect(notice).toContainText('Remove the marked selections, then browse again for fresh previews.');
    await expect(save).toBeDisabled();
    await expect(rows).toHaveCount(0);

    // Keep editing during the Pines-only attempt, using the same Cove tile without fetching another preview.
    await picker.getByRole('button', { name: 'Remove Cove' }).click();
    await save.click();
    await expect(notice).toContainText('Save unconfirmed');
    await cove.check();
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove Preview changed.']);
    await picker.getByRole('button', { name: 'Check original save' }).click();
    const review = picker.getByRole('button', { name: 'Review current gallery' });
    await expect(review).toBeVisible();
    await expect(notice).toContainText('The earlier photo change was saved.');
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove Preview changed.']);
    await review.click();
    await add.click();
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove Preview changed.']);
    await expect(save).toBeDisabled();
    await page.reload();
    await expect(rows).toHaveCount(1);
    await add.click();
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove Preview changed.']);
    await expect(save).toBeDisabled();
    await save.dispatchEvent('click');
    const writesAfterBlockedSave = writes.length;
    expect(writesAfterBlockedSave).toBe(4);

    const geometry = await picker.evaluate(dialog => {
        const grid = dialog.querySelector('[data-picker-grid]')!;
        return { width: dialog.getBoundingClientRect().width, columns: getComputedStyle(grid).gridTemplateColumns,
            display: getComputedStyle(grid).display, overflow: getComputedStyle(dialog).overflowY };
    });
    expect(geometry.display).toBe('grid');
    expect(geometry.columns.split(' ').length).toBeGreaterThan(1);
    expect(geometry.overflow).toBe('auto');
    const refused = { text: await notice.textContent(), tray: await tray.allTextContents(), canSave: await save.isEnabled() };
    const evidence = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (evidence) await page.screenshot({ path: join(evidence, 'styled-trip-refused.png') });

    await picker.getByRole('button', { name: 'Remove Cove' }).press('Enter');
    const browse = picker.getByRole('button', { name: 'All photos' });
    await expect(browse).toBeFocused();
    changed = true;
    await browse.press('Enter');
    await cove.check();
    await expect(tray).toHaveText(['Pines Remove', 'Cove Remove']);
    await expect(notice).not.toContainText('Remove the marked');
    await expect(save).toBeEnabled();
    expect(writes).toHaveLength(4);
    await save.click();
    await expect(gallery.locator('[data-photo-status]')).toHaveText('Photo change saved.');
    await page.reload();
    await expect(rows).toHaveCount(2);
    await expect(rows.first().locator('img')).toHaveAttribute('src', /owner-image\/Pines$/);
    await expect(rows.last().locator('img')).toHaveAttribute('src', /owner-image\/Cove-fresh$/);
    await expect(rows.locator('div').filter({ hasText: 'Saved choice — Owner only' })).toHaveCount(2);
    expect(writes.map(item => item.action)).toEqual(['prepare', 'save', 'prepare', 'save', 'prepare', 'save']);
    if (evidence) {
        await page.screenshot({ path: join(evidence, 'styled-trip-corrected.png') });
        await writeFile(join(evidence, 'styled-trip-correction.json'), JSON.stringify({
            revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION, route: new URL(page.url()).pathname,
            viewport: page.viewportSize(), locale: await page.locator('html').getAttribute('lang'), geometry,
            beforeReceipt, refused, writesAfterBlockedSave, writes,
            reloaded: await rows.allTextContents()
        }, null, 2) + '\n');
    }
});

test('styled Trip photos picker preserves order and recovers a lost reply independently of current state', async ({ context, page }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const prefix = `**/trip-photos/${trip}`;
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    const draft = { roots: [], rules: [] };
    const attachments = ['third', 'second'].map(id => ({
        id, shared: id === 'second', availability: 'available', visitorState: id === 'second' ? 'visible' : 'owner-only',
        url: `/trip-photos/${trip}/owner-image/${id}`
    }));
    let instance = '';
    let saved = false;
    let failFreshRead = false;
    let retainedOperation = '';
    let prepares = 0;
    let writes = 0;
    let lookedUp = false;
    const commit = Promise.withResolvers<void>();
    const drop = Promise.withResolvers<void>();

    // Use real viewer HTML, scripts and styles. Only the photo API transport is controlled to reproduce reply loss.
    await context.route(`${prefix}/owner`, async route => {
        if (!instance) instance = await route.request().frame().locator('#trip-photos').getAttribute('data-instance') ?? '';
        if (failFreshRead) return route.fulfill({ status: 503 });
        return route.fulfill({ json: {
            instance, revision: saved ? 'current-after-reorder' : 'reviewed', profileRevision: 'photo-profile',
            enabled: true, connected: true, folderRules: draft, photos: saved ? attachments : []
        } });
    });
    await context.route(`${prefix}/picker?*`, route => {
        const first = new URL(route.request().url()).searchParams.get('page') === '1';
        const names = first ? ['Cove'] : ['Pines', 'Hillside'];
        return route.fulfill({ json: {
            items: names.map(name => ({ key: name, handle: name, name })), more: first
        } });
    });
    await context.route(`${prefix}/picker-image?*`, route => route.fulfill({
        contentType: 'image/jpeg', body: image,
        headers: { 'X-Wayfarer-Photo-Selection': new URL(route.request().url()).searchParams.get('handle') ?? '' }
    }));
    await context.route(`${prefix}/owner-image/*`, route => route.fulfill({ contentType: 'image/jpeg', body: image }));
    await context.route(`${prefix}/prepare`, route => {
        ++prepares;
        return route.fulfill({ json: { proof: 'retained-attempt' } });
    });
    await context.route(`${prefix}/save`, async route => {
        ++writes;
        const body = route.request().postDataJSON();
        expect(body.selections).toEqual(['Cove', 'Pines']);
        expect(body.revision).toBe('reviewed');
        retainedOperation = body.operation;
        saved = true;
        commit.resolve();
        await drop.promise;
        await route.abort('timedout');
    });
    await context.route(`${prefix}/receipt`, route => {
        expect(route.request().headers()['x-wayfarer-trip-attempt']).toBe('retained-attempt');
        lookedUp = true;
        return route.fulfill({ json: {
            operation: retainedOperation, state: 'applied', savedRevision: 'historical-commit', changed: ['first', 'second']
        } });
    });

    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const gallery = page.locator('#trip-photos');
    const add = gallery.getByRole('button', { name: 'Add photos' });
    await add.click();
    const picker = page.getByRole('dialog', { name: 'Add photos' });
    await expect(picker.getByRole('button', { name: 'All photos' })).toBeFocused();
    const covePreview = picker.getByRole('button', { name: 'Preview Cove' });
    await covePreview.focus();
    await page.keyboard.press('Enter');
    const preview = page.getByRole('dialog', { name: 'Cove' });
    await expect(preview.getByRole('button', { name: 'Back to picker' })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(covePreview).toBeFocused();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await page.keyboard.press('Escape');
    await expect(add).toBeFocused();
    await add.click();
    await expect(picker.getByRole('checkbox', { name: 'Cove' })).not.toBeChecked();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await picker.getByRole('button', { name: 'Next page' }).click();
    await expect(picker.getByRole('heading', { name: 'All photos' })).toBeFocused();
    await picker.getByRole('checkbox', { name: 'Pines' }).check();
    await expect(picker.locator('[data-picker-selected] li')).toHaveText(['Cove Remove', 'Pines Remove']);

    const geometry = await picker.evaluate(dialog => {
        const rect = dialog.getBoundingClientRect();
        const grid = dialog.querySelector('[data-picker-grid]')!;
        return { width: rect.width, viewport: innerWidth, height: innerHeight, columns: getComputedStyle(grid).gridTemplateColumns,
            display: getComputedStyle(grid).display, overflow: getComputedStyle(dialog).overflowY };
    });
    expect(geometry.display).toBe('grid');
    expect(geometry.overflow).toBe('auto');
    expect(geometry.width).toBeLessThan(geometry.viewport);
    expect(geometry.columns.split(' ').length).toBeGreaterThan(1);
    const measurements = info.outputPath('trip-photo-geometry.json');
    await writeFile(measurements, JSON.stringify({ route: page.url(), ...geometry }));
    await info.attach('Trip picker geometry', { path: measurements, contentType: 'application/json' });
    await page.screenshot({ path: info.outputPath('trip-photo-picker.png') });

    await picker.getByRole('button', { name: 'Add selected' }).click();
    try {
        await commit.promise;
        await picker.getByRole('checkbox', { name: 'Hillside' }).check();
    } finally { drop.resolve(); }
    await expect(picker.getByRole('status').last()).toContainText('Save unconfirmed');
    await expect(picker.locator('[data-picker-selected] li')).toHaveText(['Cove Remove', 'Pines Remove', 'Hillside Remove']);
    failFreshRead = true;
    await page.reload();
    await expect(gallery.getByRole('status').first()).toContainText('Photo change saved.');
    await expect(gallery.getByRole('status').first()).toContainText('Current gallery unavailable.');
    expect(lookedUp).toBe(true);
    failFreshRead = false;
    // The receipt has settled. Refresh only reads the newer owner order.
    const refresh = gallery.getByRole('button', { name: 'Refresh gallery', exact: true });
    const recoveryText = await gallery.getByRole('status').first().textContent();
    const [read] = await Promise.all([
        page.waitForResponse(response => response.url().endsWith(`/trip-photos/${trip}/owner`) && response.status() === 200),
        refresh.click()
    ]);
    const rows = gallery.locator('[data-photo-gallery] > li');
    await expect(rows).toHaveCount(2);
    await expect(rows.first()).toContainText('Saved choice — Owner only');
    await expect(rows.last()).toContainText('Visitor visibility at last check — Visible');
    await expect(rows.first().locator('img')).toHaveAttribute('src', /owner-image\/third$/);
    await expect(rows.last().locator('img')).toHaveAttribute('src', /owner-image\/second$/);
    expect(await read.json()).toMatchObject({ revision: 'current-after-reorder' });
    expect({ prepares, writes }).toEqual({ prepares: 1, writes: 1 });
    const screenshot = await page.screenshot({ path: info.outputPath('trip-photo-owner.png') });
    const evidence = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (evidence) {
        await writeFile(join(evidence, 'styled-trip-refresh.png'), screenshot);
        await writeFile(join(evidence, 'styled-trip-refresh.json'), JSON.stringify({
            revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
            route: new URL(page.url()).pathname, locale: await page.locator('html').getAttribute('lang'),
            picker: geometry, recoveryText,
            read: { method: read.request().method(), status: read.status(), revision: 'current-after-reorder' },
            order: await rows.locator('img').evaluateAll(images => images.map(image => image.getAttribute('src')?.split('/').at(-1))),
            prepares, writes
        }, null, 2) + '\n');
    }

    // Empty live visitor projection leaves the real public Trip readable, with no gallery node.
    await context.clearCookies();
    await page.goto(`/Public/Trips/${trip}`);
    await expect(page.locator('#trip-view')).toBeVisible();
    await expect(page.locator('#trip-photos')).toHaveCount(0);
});

test('denied thumbnails and lightbox reads retire visitor captions and navigation', async ({ context, page }) => {
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const photos = [1, 2].map(position => ({
        position, count: 2, url: `/trip-photos/${trip}/image/${position}`
    }));
    const preview = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    await context.route(`**/trip-photos/${trip}/visitor/*`, route => route.fulfill({ json: photos }));
    await context.route(`**${photos[0].url}`, route => route.fulfill({ status: 404 }));
    let shared = true;
    await context.route(`**${photos[1].url}`, route => shared
        ? route.fulfill({ contentType: 'image/jpeg', body: preview, headers: { 'Cache-Control': 'no-store' } })
        : route.fulfill({ status: 404 }));

    await page.goto(`/Public/Trips/${trip}`);
    const gallery = page.locator('#trip-photos');
    const onlyPhoto = gallery.getByRole('button', { name: 'Photo 1 of 1', exact: true });
    await onlyPhoto.click();
    const dialog = gallery.getByRole('dialog');
    await expect(dialog.getByRole('heading')).toHaveText('Trip photo 1 of 1');
    await expect(dialog.locator('img')).toHaveJSProperty('naturalWidth', 64);
    await expect(dialog.locator('img')).toHaveCSS('object-fit', 'contain');
    await expect(dialog.getByRole('button', { name: 'Next photo' })).toBeDisabled();
    const evidence = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (evidence) {
        await page.screenshot({ path: join(evidence, 'visitor-one-photo.png') });
        await writeFile(join(evidence, 'visitor-one-photo.json'), JSON.stringify({
            revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
            route: new URL(page.url()).pathname, viewport: page.viewportSize(), locale: await page.locator('html').getAttribute('lang'),
            title: await dialog.getByRole('heading').textContent(), objectFit: await dialog.locator('img').evaluate(node => getComputedStyle(node).objectFit)
        }));
    }
    await dialog.getByRole('button', { name: 'Close' }).click();

    // A later lightbox read can lose its own approval after the thumbnail has been delivered.
    shared = false;
    await onlyPhoto.click();
    await expect(gallery).toHaveCount(0);
    await expect(page.locator('#trip-view')).toBeVisible();
});
