import { expect, test } from '@playwright/test';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Recovered history from a deleted Trip cannot authorize or block the current Trip's first deliberate save. */
test('deleted Trip sharing recovery leaves the next Trip independently editable', async ({ context, page }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const deleted = '140ce7d2-70e0-42ab-ad4b-b6a6e2fcfc1f';
    const instance = '9bbe5fd5-f227-4360-82a4-5c0c6c07b82f';
    const operation = '61843c0d-d4bb-4a2d-b1ef-0d8caa3dc684';
    const path = '/visit-photos/owner/';
    let settingsUnavailable = true;
    await context.route(`**${path}receipt`, route => route.request().headers()['x-wayfarer-photo-reference'] === 'retired-proof'
        ? route.fulfill({ json: { operation, kind: 'switches', trip: deleted, tripInstance: instance, state: 'unknown', reason: 'receipt-retired' } })
        : route.fulfill({ status: 204 }));
    await context.route(`**${path}trip/${trip}`, route => settingsUnavailable
        ? route.fulfill({ status: 503 }) : route.fallback());
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const panel = page.locator('#journal-switches');
    const progress = panel.locator('[data-progress]');
    const journal = panel.locator('[data-journal]');
    const history = panel.locator('[data-journal-outcome]');
    const status = panel.locator('[data-journal-current]');
    const pending = panel.locator('[data-journal-pending]');
    const prefix = `wayfarer.visit-photos.1/${await panel.getAttribute('data-owner')}/switches/`;
    const retiredKey = prefix + operation;
    const newerKey = prefix + 'still-pending';
    await page.evaluate(({ retiredKey, newerKey }) => {
        localStorage.setItem(retiredKey, JSON.stringify({ proof: 'retired-proof' }));
        localStorage.setItem(newerKey, JSON.stringify({ proof: 'newer-proof' }));
    }, { retiredKey, newerKey });

    const calls: { method: string; route: string; body: unknown; reference?: string }[] = [];
    page.on('request', request => {
        const url = new URL(request.url());
        if (url.pathname.startsWith(path)) calls.push({ method: request.method(),
            route: url.pathname.slice(path.length), body: request.postDataJSON(),
            reference: request.headers()['x-wayfarer-photo-reference'] });
    });
    await page.reload();
    await expect(status).toHaveText('Current settings unavailable.');
    await expect(progress).toBeDisabled();
    await expect(journal).toBeDisabled();
    const gone = page.waitForResponse(response => response.url().endsWith(path + 'trip/' + deleted));
    const recover = panel.getByRole('button', { name: 'Recover sharing save' });
    await recover.click();
    expect((await gone).status()).toBe(404);
    await expect(recover).toBeEnabled();
    await expect(history).toContainText('Original save outcome unknown.');
    await expect(status).toHaveText('Current settings unavailable.');
    await expect(progress).toBeDisabled();
    await expect(journal).toBeDisabled();

    settingsUnavailable = false;
    const settings = page.waitForResponse(response => response.url().endsWith(path + 'trip/' + trip));
    await panel.getByRole('button', { name: 'Retry current settings' }).click();
    const { trip: live } = await (await settings).json();
    await expect(history).toContainText('The original Trip is no longer available.');
    await expect(progress).toBeEnabled();
    await expect(journal).toBeEnabled();
    await expect(status).toBeEmpty();
    await expect(pending).toContainText('Save unconfirmed');
    expect(await page.evaluate(key => localStorage.getItem(key), retiredKey)).toBeNull();
    expect(await page.evaluate(key => localStorage.getItem(key), newerKey)).toBe('{"proof":"newer-proof"}');
    const recovery = calls.slice();
    expect(recovery.every(call => call.method === 'GET')).toBe(true);

    const output = process.env.WAYFARER_BROWSER_EVIDENCE_DIRECTORY || info.outputDir;
    await mkdir(output, { recursive: true });
    const style = await panel.evaluate(node => ({ display: getComputedStyle(node).display, width: node.getBoundingClientRect().width }));
    expect(style.width).toBeGreaterThan(0);
    await panel.screenshot({ path: join(output, 'deleted-trip-recovered.png') });
    const notice = await history.textContent();
    await progress.click();
    await page.getByRole('button', { name: 'Save both reviewed settings' }).click();
    await expect(progress).toBeEnabled();
    await expect(progress).toBeChecked({ checked: !live.progress });
    const deliberate = calls.slice(recovery.length);
    expect(deliberate.map(call => `${call.method} ${call.route}`)).toEqual(['POST prepare', 'POST save', `GET trip/${trip}`]);
    expect(deliberate[0].body).toMatchObject({ switches: { trip, revision: live.revision, progress: !live.progress, journal: live.journal } });
    expect(deliberate[1].body).toEqual(deliberate[0].body);
    const { reference: proof, ...save } = deliberate[1];
    expect(proof).toBeTruthy();
    await writeFile(join(output, 'deleted-trip-recovered.json'), JSON.stringify({ route: new URL(page.url()).pathname,
        viewport: page.viewportSize(), style, deleted, instance, live, notice, recovery, deliberate: [deliberate[0], save, deliberate[2]] }, null, 2));
});
