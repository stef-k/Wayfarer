import { expect, test } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

test('styled Trip photos report a recovered save without closing a newer picker', async ({ context, page }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const prefix = `**/trip-photos/${trip}`;
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    let coveOperation = '';
    let lookups = 0;
    const writes: string[][] = [];
    const receiptStarted = Promise.withResolvers<void>();
    const releaseReceipt = Promise.withResolvers<void>();

    // Keep the actual owner route, layout and scripts. Control only photo responses and reply delivery.
    await context.route(`${prefix}/owner`, async route => route.fulfill({ json: {
        instance: await route.request().frame().locator('#trip-photos').getAttribute('data-instance'),
        revision: coveOperation ? 'after-cove' : 'before-cove', profileRevision: 'photo-profile',
        enabled: true, connected: true, folderRules: { roots: [], rules: [] }, photos: []
    } }));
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
        expect(revision).toBe('after-cove');
        return route.fulfill({ json: { operation, state: 'applied', savedRevision: 'after-pines' } });
    });
    await context.route(`${prefix}/receipt`, async route => {
        ++lookups;
        receiptStarted.resolve();
        await releaseReceipt.promise;
        return route.fulfill({ json: { operation: coveOperation, state: 'applied', savedRevision: 'after-cove' } });
    });

    await page.setViewportSize({ width: 1280, height: 720 });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const owner = page.locator('#trip-photos');
    const add = owner.getByRole('button', { name: 'Add photos' });
    const picker = owner.locator('[data-photo-picker]');
    const save = picker.getByRole('button', { name: 'Add selected' });
    await add.click();
    await picker.getByRole('checkbox', { name: 'Cove' }).check();
    await save.click();
    await expect(picker.locator('[data-picker-save-status]')).toContainText('Save unconfirmed');

    await page.reload();
    try {
        await receiptStarted.promise;
        await add.click();
        await picker.getByRole('checkbox', { name: 'Pines' }).check();
        await expect(picker.locator('[data-picker-selected] li')).toHaveText(['Pines Remove']);
        await page.screenshot({ path: info.outputPath('pines-before-cove-receipt.png') });
    } finally { releaseReceipt.resolve(); }
    await expect(owner.locator('[data-photo-status]')).toContainText('Photo change saved.');
    await page.screenshot({ path: info.outputPath('pines-after-cove-receipt.png') });
    const observation = await picker.evaluate(node => ({
        open: (node as HTMLDialogElement).open,
        selected: [...node.querySelectorAll('[data-picker-selected] li')].map(li => li.textContent),
        grid: getComputedStyle(node.querySelector('[data-picker-grid]')!).display,
        overflow: getComputedStyle(node).overflowY,
        viewport: [innerWidth, innerHeight]
    }));
    await writeFile(info.outputPath('picker-recovery.json'), JSON.stringify({ route: page.url(), writes, lookups, ...observation }));
    expect(observation).toMatchObject({ open: true, selected: ['Pines Remove'], grid: 'grid', overflow: 'auto' });

    // A deliberate new submission still closes its own unchanged picker when acknowledged.
    await expect(picker.getByRole('checkbox', { name: 'Pines' })).toBeChecked();
    await save.click();
    await expect(picker).not.toBeVisible();
    await expect(add).toBeFocused();
    expect(writes).toEqual([['Cove'], ['Pines']]);
    expect(lookups).toBe(1);
});
