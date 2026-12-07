import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Models Cove's committed save, held receipt and independently verified owner revisions. */
async function controlPhotoRecovery(context: BrowserContext, page: Page, trip: string) {
    const prefix = `**/trip-photos/${trip}`;
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    let coveOperation = '';
    let lookups = 0;
    let coveChecked = false;
    let failFreshRead = true;
    let pinesSaved = false;
    const writes: string[][] = [];
    const mutations: { endpoint: string; body: { operation: string; revision: string; selections: string[] } }[] = [];
    const receiptStarted = Promise.withResolvers<void>();
    const releaseReceipt = Promise.withResolvers<void>();
    const photos = ['cove', 'shore', 'pines'].map(id => ({
        id, shared: false, availability: 'available', visitorState: 'owner-only'
    }));
    const currentPhotos = () => photos.slice(0, pinesSaved ? 3 : coveOperation ? 2 : 0);

    // Keep the actual owner route, layout and scripts. Record every photo POST, including prepare.
    page.on('request', request => {
        const path = new URL(request.url()).pathname;
        if (request.method() === 'POST' && path.startsWith(`/trip-photos/${trip}/`)) {
            mutations.push({ endpoint: path.split('/').at(-1)!, body: request.postDataJSON() });
        }
    });
    await context.route(`${prefix}/owner`, async route => {
        if (coveChecked && failFreshRead) return route.fulfill({ status: 503 });
        return route.fulfill({ json: {
            instance: await route.request().frame().locator('#trip-photos').getAttribute('data-instance'),
            revision: pinesSaved ? 'after-pines' : coveChecked ? 'verified-after-cove' :
                coveOperation ? 'seen-while-checking' : 'before-cove',
            profileRevision: 'photo-profile', enabled: true, connected: true, folderRules: { roots: [], rules: [] },
            photos: currentPhotos()
        } });
    });
    await context.route(`${prefix}/picker?*`, route => route.fulfill({ json: {
        items: ['Cove', 'Pines'].map(name => ({ key: name, handle: name, name })), more: false
    } }));
    await context.route(`${prefix}/picker-image?*`, route => route.fulfill({
        contentType: 'image/jpeg', body: image,
        headers: { 'X-Wayfarer-Photo-Selection': new URL(route.request().url()).searchParams.get('handle') ?? '' }
    }));
    await context.route(`${prefix}/prepare`, route => route.fulfill({ json: { proof: 'picker-attempt' } }));
    await context.route(`${prefix}/save`, async route => {
        const { operation, revision, selections } = route.request().postDataJSON();
        writes.push(selections);
        if (writes.length === 1) {
            expect(selections).toEqual(['Cove']);
            expect(revision).toBe('before-cove');
            coveOperation = operation;
            return route.abort('timedout');
        }
        expect(selections).toEqual(['Pines']);
        if (revision !== 'verified-after-cove' || pinesSaved) {
            return route.fulfill({ json: { operation, state: 'refused', reason: 'gallery-changed' } });
        }
        pinesSaved = true;
        return route.fulfill({ json: { operation, state: 'applied', savedRevision: 'after-pines' } });
    });
    await context.route(`${prefix}/receipt`, async route => {
        ++lookups;
        receiptStarted.resolve();
        await releaseReceipt.promise;
        coveChecked = true;
        return route.fulfill({ json: { operation: coveOperation, state: 'applied', savedRevision: 'cove-at-commit' } });
    });
    return {
        receiptStarted: receiptStarted.promise, releaseReceipt: releaseReceipt.resolve,
        restoreOwnerRead: () => { failFreshRead = false; }, writes, mutations,
        get lookups() { return lookups; }, get coveOperation() { return coveOperation; },
        gallery: () => currentPhotos().map(photo => photo.id)
    };
}

/** Use the managed account and actual styled Trip Viewer in both picker histories. */
async function openTripPhotos(context: BrowserContext, page: Page) {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const transport = await controlPhotoRecovery(context, page, trip);
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const owner = page.locator('#trip-photos');
    return { owner, transport };
}

test('styled Trip photos report a recovered save without closing a newer picker', async ({ context, page }, info) => {
    const { owner, transport } = await openTripPhotos(context, page);
    const { writes, mutations } = transport;
    const status = owner.locator('[data-photo-status]');
    const edits = owner.locator('[data-photo-edits]');
    const add = owner.locator('[data-photo-add]');
    const picker = owner.locator('[data-photo-picker]');
    const save = picker.getByRole('button', { name: 'Add selected' });
    await add.click();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await save.click();
    await expect(picker.locator('[data-picker-save-status]')).toContainText('Save unconfirmed');

    await page.reload();
    try {
        await transport.receiptStarted;
        await expect(edits).toHaveCount(2);
        for (const name of ['Show on public Trip', 'Remove photo', 'Move down']) {
            const action = edits.first().getByRole('button', { name });
            await expect(action).toBeDisabled();
            await action.dispatchEvent('click');
        }
        await add.click();
        await picker.getByRole('button', { name: 'Preview Pines' }).click();
        const preview = owner.getByRole('dialog', { name: 'Pines' });
        await expect(preview.locator('[data-picker-preview-image]')).toHaveJSProperty('naturalWidth', 64);
        await page.screenshot({ path: info.outputPath('pines-preview-during-cove-receipt.png') });
        await preview.getByRole('button', { name: 'Back to picker' }).click();
        await picker.getByRole('button', { name: 'Remove Cove' }).click();
        await picker.getByRole('checkbox', { name: 'Pines' }).check();
        await expect(picker.locator('[data-picker-selected] li')).toHaveText(['Pines Remove']);
        await expect(save).toBeDisabled();
        await save.dispatchEvent('click');
        expect(mutations.map(({ endpoint }) => endpoint)).toEqual(['prepare', 'save']);
        await page.screenshot({ path: info.outputPath('pines-before-cove-receipt.png') });
    } finally { transport.releaseReceipt(); }
    await expect(status).toContainText('Photo change saved.');
    await expect(status).toContainText('Showing the last checked gallery.');
    await expect(add).toBeDisabled();
    await expect(save).toBeDisabled();
    await expect(edits.first()).toHaveJSProperty('disabled', true);
    await expect(picker.getByRole('checkbox', { name: 'Pines' })).toBeChecked();
    transport.restoreOwnerRead();
    await picker.getByRole('button', { name: 'Refresh gallery' }).click();
    await picker.getByRole('button', { name: 'Review current gallery' }).click();
    await add.click();
    await expect(save).toBeEnabled();
    expect(mutations).toHaveLength(2);
    await page.screenshot({ path: info.outputPath('pines-after-cove-receipt.png') });
    const observation = await picker.evaluate(node => ({
        open: (node as HTMLDialogElement).open,
        selected: [...node.querySelectorAll('[data-picker-selected] li')].map(li => li.textContent),
        grid: getComputedStyle(node.querySelector('[data-picker-grid]')!).display,
        overflow: getComputedStyle(node).overflowY,
        viewport: [innerWidth, innerHeight]
    }));
    expect(observation).toMatchObject({ open: true, selected: ['Pines Remove'], grid: 'grid', overflow: 'auto' });

    // A deliberate new submission still closes its own unchanged picker when acknowledged.
    await expect(picker.getByRole('checkbox', { name: 'Pines' })).toBeChecked();
    await save.click();
    await expect(picker).not.toBeVisible();
    await expect(edits).toHaveCount(3);
    await expect(add).toBeFocused();
    expect(writes).toEqual([['Cove'], ['Pines']]);
    expect(transport.lookups).toBe(1);
    expect(mutations.map(({ endpoint }) => endpoint)).toEqual(['prepare', 'save', 'prepare', 'save']);
    expect(mutations[2].body).toEqual(mutations[3].body);
    expect(mutations[3].body.operation).not.toBe(transport.coveOperation);
    await writeFile(info.outputPath('picker-recovery.json'), JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        route: new URL(page.url()).pathname, locale: await page.locator('html').getAttribute('lang'),
        writes, lookups: transport.lookups, mutations, duringRecovery: { newMutations: 0, saveDisabled: true },
        stale: { saveDisabled: true, openerDisabled: true, selectionKept: true }, ...observation
    }, null, 2));
});

// Replay the retained Place counterexample through the same owner controls on the styled Trip Viewer.
test('styled Trip photos require review to save a newer selection in the same picker', async ({ context, page }, info) => {
    const { owner, transport } = await openTripPhotos(context, page);
    const add = owner.locator('[data-photo-add]');
    const picker = owner.locator('[data-photo-picker]');
    const save = picker.getByRole('button', { name: 'Add selected' });
    const review = picker.getByRole('button', { name: 'Review current gallery' });
    const notice = picker.locator('[data-picker-save-status]');
    const check = picker.getByRole('button', { name: 'Check original save' });
    const cove = picker.getByRole('checkbox', { name: 'Cove' });
    const pines = picker.getByRole('checkbox', { name: 'Pines' });
    const edits = owner.locator('[data-photo-edits]');
    const selected = picker.locator('[data-picker-selected] li');
    await add.click();
    await cove.check();
    await save.click();
    await expect(notice).toContainText('Save unconfirmed');
    await cove.uncheck();
    await pines.check();
    transport.restoreOwnerRead();
    transport.releaseReceipt();
    await check.click();
    await expect(edits).toHaveCount(2);
    await expect(picker.locator('[data-picker-check]')).toBeHidden();
    await expect(selected).toHaveText(['Pines Remove']);
    await expect(notice).toContainText('The earlier photo change was saved.');
    await expect(notice).toContainText('Review the current gallery');
    await expect(review).toBeEnabled();
    await review.scrollIntoViewIfNeeded();
    const screenshots = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    const retain = (name: string) => screenshots ? join(screenshots, name) : info.outputPath(name);
    const evidence = { revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        route: new URL(page.url()).pathname, viewport: page.viewportSize(), theme: 'default',
        locale: await page.locator('html').getAttribute('lang') };
    const before = { notice: await notice.textContent(), selected: await selected.allTextContents(),
        saveEnabled: await save.isEnabled(), reviewEnabled: await review.isEnabled(), gallery: transport.gallery(),
        grid: await picker.locator('[data-picker-grid]').evaluate(node => getComputedStyle(node).display) };
    expect(before.grid).toBe('grid');
    await page.screenshot({ path: retain('same-dialog-review-required.png') });
    await save.dispatchEvent('click');
    await writeFile(retain('same-dialog-before-review.json'), JSON.stringify({ ...evidence, before }, null, 2));
    expect(transport.mutations.map(({ endpoint }) => endpoint)).toEqual(['prepare', 'save']);
    expect(before.saveEnabled).toBe(false);

    await review.click();
    await expect(picker).toBeHidden();
    await expect(add).toBeFocused();
    await add.click();
    await expect(pines).toBeChecked();
    await expect(notice).toBeEmpty();
    await expect(save).toBeEnabled();
    const reviewed = { notice: await notice.textContent(), saveEnabled: await save.isEnabled() };
    expect(transport.mutations).toHaveLength(2);
    await save.click();
    await expect(picker).toBeHidden();
    await expect(edits).toHaveCount(3);
    const status = owner.locator('[data-photo-status]');
    await expect(status).toHaveText('Photo change saved.');
    expect(transport.writes).toEqual([['Cove'], ['Pines']]);
    expect(transport.gallery()).toEqual(['cove', 'shore', 'pines']);
    const [prepare, commit] = transport.mutations.slice(2);
    expect([prepare.endpoint, commit.endpoint]).toEqual(['prepare', 'save']);
    expect(prepare.body).toEqual(commit.body);
    expect(commit.body).toMatchObject({ instance: await owner.getAttribute('data-instance'),
        kind: 'add', revision: 'verified-after-cove', selections: ['Pines'] });
    expect(commit.body.operation).not.toBe(transport.coveOperation);
    await writeFile(retain('same-dialog-reviewed-save.json'), JSON.stringify({ ...evidence, before, reviewed,
        requests: transport.mutations, result: { status: await status.textContent(),
            gallery: transport.gallery(), renderedRows: await edits.count() } }, null, 2));
});
