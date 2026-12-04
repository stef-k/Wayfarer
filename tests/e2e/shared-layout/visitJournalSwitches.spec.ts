import { expect, test, type Page } from '@playwright/test';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

const owner = '/visit-photos/owner';
const trip = process.env.WAYFARER_E2E_TRIP_ID!;
const viewer = `/User/Trip/View/${trip}`;
const settings = `${owner}/trip/${trip}`;

/** Reuse the managed owner account and the actual Trip Viewer. */
async function openViewer(page: Page) {
    const { username, password } = loadSharedLayoutConfig();
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(viewer);
}

/** Commit both reviewed switches through the real prepare/save endpoints. */
async function saveSharing(page: Page, enabled: boolean) {
    await page.getByRole('switch', { name: 'Show Visit Progress' }).click();
    const dialog = page.getByRole('dialog', { name: 'Review Trip sharing' });
    await dialog.getByRole('checkbox', { name: `Also turn ${enabled ? 'on' : 'off'} Show Journal Photos` }).check();
    const receipt = page.waitForResponse(response => response.url().endsWith(`${owner}/save`));
    await dialog.getByRole('button', { name: 'Save both reviewed settings' }).click();
    const response = await receipt;
    expect(response.status()).toBe(200);
    expect(await response.json()).toMatchObject({ state: 'applied', progress: enabled, journal: enabled });
    return response.request().postDataJSON().switches.revision;
}

/** Reopen the styled History in the same document and inspect its progress presentation. */
async function checkHistory(page: Page, shared: boolean, screenshot?: string) {
    await page.locator('[data-bs-target="#visitHistoryModal"]').first().click();
    const history = page.locator('#visitHistoryModal');
    const badge = history.locator('#modalShareStatus');
    const copy = history.locator('#btnCopyProgressLink');
    await expect(badge).toHaveText(shared ? /visible to public/i : /private/i);
    await expect(badge).toHaveClass(shared ? /bg-success/ : /bg-secondary/);
    await expect(copy).toBeVisible({ visible: shared });
    if (screenshot) {
        await expect(copy).toHaveCSS('display', 'none');
        await history.locator('.modal-footer').screenshot({ path: screenshot });
    }
    await history.locator('.modal-footer [data-bs-dismiss="modal"]').last().click();
    await expect(history).toBeHidden();
}

/** The receipt renders during the interrupted read, without authorizing another write. */
test('styled Visit journal renders the applied pair and requires a fresh revision after a 503', async ({ context, page }, info) => {
    await openViewer(page);
    const panel = page.locator('#journal-switches');
    const progress = panel.getByRole('switch', { name: 'Show Visit Progress' });
    const journal = panel.getByRole('switch', { name: 'Show Journal Photos' });
    const status = panel.locator('[data-journal-status]');
    const output = process.env.WAYFARER_BROWSER_EVIDENCE_DIRECTORY || info.outputDir;
    await saveSharing(page, true);
    await expect(progress).toBeEnabled();
    await checkHistory(page, true);

    const writes: string[] = [];
    page.on('request', request => {
        const path = new URL(request.url()).pathname;
        if (path === `${owner}/prepare` || path === `${owner}/save`) writes.push(path);
    });
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    await page.route(`**${settings}`, async route => {
        await held;
        await route.fulfill({ status: 503 });
    }, { times: 1 });
    const failedRead = page.waitForResponse(response => response.url().endsWith(settings));
    try {
        await saveSharing(page, false);
        await expect(progress).not.toBeChecked();
        await expect(journal).not.toBeChecked();
        await expect(status).toContainText('Checking current settings');
    } finally { release(); }
    expect((await failedRead).status()).toBe(503);
    await expect(status).toContainText('Original save applied. Visit progress off, journal photos off.');
    await expect(status).toContainText('Current settings unavailable.');
    await expect(progress).toBeDisabled();
    await expect(journal).toBeDisabled();
    await panel.screenshot({ path: join(output, 'sharing-unavailable.png') });
    await checkHistory(page, false, join(output, 'history-unavailable.png'));
    await progress.locator('..').click();
    await expect(panel.getByRole('dialog')).toBeHidden();
    const oneWrite = [`${owner}/prepare`, `${owner}/save`];
    expect(writes).toEqual(oneWrite);

    const other = await context.newPage();
    await other.goto(viewer);
    const priorRevision = await saveSharing(other, true);
    await other.close();
    const retryRead = page.waitForResponse(response => response.url().endsWith(settings));
    await panel.getByRole('button', { name: 'Retry current settings' }).click();
    const fresh = await retryRead;
    expect(fresh.status()).toBe(200);
    const { trip: current } = await fresh.json();
    expect(current.revision).not.toBe(priorRevision);
    await expect(progress).toBeEnabled();
    await expect(progress).toBeChecked();
    await expect(journal).toBeChecked();
    await expect(status).not.toContainText('Current settings unavailable.');
    await checkHistory(page, true);
    expect(writes).toEqual(oneWrite);
    expect(await saveSharing(page, false)).toBe(current.revision);
    await expect(progress).toBeEnabled();
    expect(writes).toEqual([...oneWrite, ...oneWrite]);
    console.log(JSON.stringify({ route: viewer, viewport: page.viewportSize(), lang: await page.locator('html').getAttribute('lang'),
        badge: 'Private / bg-secondary after the 503', copyLink: 'computed display: none', writesBeforeExplicitEdit: oneWrite }));
});
