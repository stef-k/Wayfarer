import { expect, test } from '@playwright/test';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Real styled Visit History and Edit routes. Transport fixtures exercise visible decisions only. */
test('styled Visit journal move, Notes draft and independent sharing consent', async ({ context, page }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const visitPrefix = '**/visit-photos/owner/';
    const image = await readFile('tests/Wayfarer.Tests/Fixtures/Imaging/quality.jpeg');
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/View/${trip}`);
    const history = page.locator('#visitHistoryModal');
    await page.locator('[data-bs-target="#visitHistoryModal"]').first().click();
    const edits = await history.locator('a[href*="/Visit/Edit"]').evaluateAll(links => links.map(link => (link as HTMLAnchorElement).href));
    expect(edits).toHaveLength(3);
    const visitId = (url: string) => new URL(url).pathname.split('/').pop()!;
    const [friday, monday, overlap] = edits.map(visitId);
    const visit = (id: string, arrived: string, ended: string) =>
        ({ id, version: id, name: 'Browser place', arrived, ended, lastSeen: ended, trip });
    const mon = visit(monday, '2026-11-30T10:05:23Z', '2026-11-30T10:20:23Z');
    const otherMatch = visit(overlap, '2026-11-29T23:00:00Z', '2026-11-30T10:26:23Z');
    const fri = visit(friday, '2026-12-04T10:05:23Z', '2026-12-04T10:20:23Z');
    const indexed = { latitude: 37.9802, longitude: 23.7301, instant: '2026-11-30T10:13:01Z', zone: 'Europe/Athens' };
    const attachment = { handle: 'existing', preview: 'media', label: 'Museum.jpg' };
    let placement = friday;
    let included = false;
    let switches = { id: trip, revision: 't1', public: true, progress: false, journal: false, activated: false };
    let searched = 0;
    await context.route(visitPrefix + 'visit/*', route => {
        const id = visitId(route.request().url());
        return route.fulfill({ json: {
            visit: [fri, mon, otherMatch].find(item => item.id === id), available: true, connected: true,
            settings: { enabled: true, metres: 100, minutes: 15 },
            limits: { minMetres: 50, maxMetres: 5000, minMinutes: 1, maxMinutes: 120 },
            added: placement === id ? [{ ...attachment, included }] : []
        } });
    });
    await context.route(visitPrefix + 'suggested/*', route => {
        searched++;
        return route.fulfill({ json: { state: 'exhausted', checked: 1, requests: 1, elapsedMs: 21,
            photos: [{ label: 'Museum.jpg', facts: indexed, matches: [mon, otherMatch].map((target, index) =>
                ({ visit: target, metres: 28 + index, handle: 'media' })) }] } });
    });
    await context.route(visitPrefix + 'preview', route => route.fulfill({ body: image, contentType: 'image/jpeg',
        headers: { 'X-Wayfarer-Photo-Selection': 'preview-digest-bound' } }));
    await context.route(visitPrefix + 'review', route => {
        const input = route.request().postDataJSON();
        expect(input.visit).toBe(monday);
        return route.fulfill({ json: input.kind === 'share' ? {
            kind: 'share', review: 'review-share', target: mon, facts: indexed, preview: 'media'
        } : { kind: 'move', review: 'review-move', target: mon, source: fri, preview: 'media' } });
    });
    await context.route(visitPrefix + 'trip/*', route => route.fulfill({ json: { trip: switches,
        bulk: [{ visit: mon, photo: attachment }] } }));
    await context.route(visitPrefix + 'prepare', route => route.fulfill({ json: { proof: 'exact-attempt' } }));
    await context.route(visitPrefix + 'save', route => {
        const input = route.request().postDataJSON();
        if (input.switches) {
            expect(input.switches).toMatchObject({ progress: false, journal: true, revision: 't1' });
            expect(input.reviews).toEqual(['review-share']);
            expect(input.include && input.confirmIndexed).toBe(true);
            switches = { ...switches, revision: 't2', journal: true, activated: true };
            included = true;
        } else {
            expect(input.reviews).toEqual(['review-move']);
            placement = monday;
        }
        return route.fulfill({ json: { operation: input.operation, state: 'applied', trip, visit: placement,
            kind: input.switches ? 'switches' : 'move', progress: false, journal: true, approved: 1 } });
    });

    await history.locator('a[href*="/Visit/Edit"]').nth(1).click();
    const panel = page.locator('#visit-photos');
    const decision = panel.getByRole('dialog');
    await expect(panel.getByText('No photos added.')).toBeVisible();
    expect(searched).toBe(0);
    const notes = page.locator('#notes .rich-notes-content');
    await notes.fill('Unsaved Visit Notes must stay here');
    await panel.getByRole('button', { name: 'Find photos' }).click();
    await expect(panel.getByText(/28 m/)).toContainText('2026-11-30T10:05:23Z');
    await expect(panel.getByText(/29 m/)).toContainText('2026-11-29T23:00:00Z');
    await panel.getByRole('button', { name: 'Preview and choose' }).first().click();
    await decision.getByRole('button', { name: 'Review placement' }).click();
    await expect(decision.getByText(/Currently at.*2026-12-04/)).toBeVisible();
    await expect(decision.getByText(/starts private with both exceptions off/)).toBeVisible();
    const style = await decision.getByRole('img').evaluate(img => ({
        width: getComputedStyle(img).maxWidth, height: getComputedStyle(img).maxHeight,
        dialogWidth: img.closest('dialog')!.getBoundingClientRect().width
    }));
    expect(style.width).toBe('100%');
    expect(style.height).toBe('192px');
    expect(style.dialogWidth).toBeLessThan(page.viewportSize()!.width);
    const output = process.env.WAYFARER_BROWSER_EVIDENCE_DIRECTORY || info.outputDir;
    await mkdir(output, { recursive: true });
    const visitRoute = new URL(page.url()).pathname;
    await decision.screenshot({ path: join(output, 'visit-photo-move.png') });
    await decision.getByRole('button', { name: 'Move here privately' }).click();
    await expect(panel.getByText('Private addition', { exact: false })).toBeVisible();
    await expect(notes).toHaveText('Unsaved Visit Notes must stay here');

    await page.goto(`/User/Trip/View/${trip}`);
    await page.getByRole('switch', { name: 'Show Journal Photos' }).click();
    const offer = page.getByRole('dialog', { name: 'Review Trip sharing' });
    await expect(offer.getByRole('checkbox', { name: 'Also turn on Show Visit Progress' })).not.toBeChecked();
    await expect(offer.getByText('Visit progress off. Journal photos on.')).toBeVisible();
    await offer.getByRole('button', { name: 'Review photo' }).click();
    await expect(offer.getByText(/The time may come from file dates/)).toBeVisible();
    await expect(offer.getByText(/37.9802, 23.7301.*10:13:01Z.*Europe\/Athens/)).toBeVisible();
    await offer.getByRole('checkbox', { name: 'I confirm these exact facts and include this photo' }).check();
    await offer.screenshot({ path: join(output, 'visit-photo-journal-consent.png') });
    await offer.getByRole('button', { name: 'Save both reviewed settings' }).click();
    await expect(page.getByRole('switch', { name: 'Show Journal Photos' })).toBeChecked();
    await expect(page.getByRole('switch', { name: 'Show Visit Progress' })).not.toBeChecked();
    await page.getByRole('switch', { name: 'Show Visit Progress' }).click();
    await expect(offer.getByText('Visit progress on. Journal photos on.')).toBeVisible();
    await offer.getByRole('button', { name: 'Cancel' }).click();
    await expect(page.getByRole('switch', { name: 'Show Visit Progress' })).not.toBeChecked();
    await writeFile(join(output, 'visit-photo-styled.json'), JSON.stringify({
        revision: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION,
        visitRoute, tripRoute: new URL(page.url()).pathname, viewport: page.viewportSize(),
        locale: await page.locator('html').getAttribute('lang'), style, searched,
        boundary: 'real styled Visit History, Edit and Trip viewer; controlled Visit photo transport'
    }, null, 2));
});
