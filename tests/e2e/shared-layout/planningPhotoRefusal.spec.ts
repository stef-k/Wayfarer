import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { mountPhotos, owner, tile } from './planningPhotoMount';

test('multi-add refusal follows the exact preview through reorder, review and reload', async ({ page }) => {
    let pendingOperation = '';
    let settled = false;
    let writes = 0;
    await mountPhotos(page, 'place', async (route, url) => {
        const endpoint = url.pathname.split('/').at(-1);
        if (endpoint === 'owner') return route.fulfill({ json: { ...owner, revision: settled ? 'after-tab-b' : owner.revision } });
        if (endpoint === 'picker') return route.fulfill({ json: { items: ['Pines', 'Cove'].map(tile), more: false } });
        if (endpoint === 'picker-image') {
            const name = url.searchParams.get('handle');
            return route.fulfill({ body: 'preview', headers: {
                'X-Wayfarer-Photo-Selection': name === 'Cove' && settled ? 'Cove-fresh' : name!
            } });
        }
        if (endpoint === 'receipt') {
            expect(route.request().method()).toBe('GET');
            settled = true;
            return route.fulfill({ json: { operation: pendingOperation, state: 'refused', reason: 'selection-changed',
                selectionFailures: [{ index: 1, reason: 'selection-changed' }] } });
        }
        ++writes;
        if (endpoint === 'prepare') return route.fulfill({ json: { proof: 'exact-permit' } });
        expect(endpoint).toBe('save');
        const edit = route.request().postDataJSON();
        expect(edit.selections).toEqual(['Pines', 'Cove']);
        pendingOperation = edit.operation;
        return route.abort('timedout');
    });

    const add = page.getByRole('button', { name: 'Add photos' });
    const picker = page.locator('[data-photo-picker]');
    const notice = picker.locator('[data-picker-save-status]');
    const selected = picker.locator('[data-picker-selected] li');
    const save = picker.getByRole('button', { name: 'Add selected' });
    const pines = picker.getByRole('checkbox', { name: 'Pines' });
    const cove = picker.getByRole('checkbox', { name: 'Cove' });
    await add.click();
    await pines.check();
    await cove.check();
    await save.click();
    await expect(notice).toContainText('Save unconfirmed');
    // This tray's position zero is index one in the original protected request.
    await pines.uncheck();
    await pines.check();
    await page.reload();
    await expect(page.locator('[data-photo-status]')).toContainText('The earlier photo change was not saved.');
    await add.click();
    const review = picker.getByRole('button', { name: 'Review current gallery' });
    await expect(review).toBeVisible();
    /** Captures the token-matched row and deliberate-save gate for each restoration. */
    const assertRefusedTray = async () => {
        await expect(selected.first()).toHaveText('Cove Remove Preview changed.');
        await expect(selected.last()).toHaveText('Pines Remove');
        await expect(save).toBeDisabled();
        return { notice: await notice.textContent(), selected: await selected.allTextContents(), canSave: await save.isEnabled() };
    };
    const reordered = await assertRefusedTray();
    await review.click();
    await add.click();
    const reviewed = await assertRefusedTray();
    await page.reload();
    await add.click();
    const restored = await assertRefusedTray();
    await save.dispatchEvent('click');
    expect(writes).toBe(2);

    await cove.uncheck();
    await expect(selected).toHaveText('Pines Remove');
    await cove.check();
    await expect(selected).toHaveText(['Pines Remove', 'Cove Remove']);
    await expect(notice).toContainText('The earlier photo change was not saved.');
    await expect(notice).not.toContainText('Remove the marked');
    await expect(save).toBeEnabled();
    await retain('place-multi-refusal', { reordered, reviewed, restored, writes,
        corrected: { notice: await notice.textContent(), selected: await selected.allTextContents(), canSave: await save.isEnabled() } });
});

const history = 'The earlier photo change was not saved. A selected preview changed. The submitted photo was Cove.';
const galleryCorrection = 'Remove the marked selections';
const coverCorrection = 'Choose the staged Immich cover photo again';

test('a later attributed or batch-only refusal preserves earlier exact-preview guidance', async ({ page }) => {
    const writes: string[] = [];
    await mountPhotos(page, 'place', async (route, url) => {
        const endpoint = url.pathname.split('/').at(-1)!;
        if (endpoint === 'owner') return route.fulfill({ json: owner });
        if (endpoint === 'picker') return route.fulfill({ json: { items: ['Cove', 'Pines', 'Dunes'].map(tile), more: false } });
        if (endpoint === 'picker-image') return route.fulfill({ body: 'preview', headers: {
            'X-Wayfarer-Photo-Selection': url.searchParams.get('handle')!
        } });
        writes.push(endpoint);
        if (endpoint === 'prepare') return route.fulfill({ json: { proof: 'permit' } });
        expect(endpoint).toBe('save');
        const { operation, selections } = route.request().postDataJSON();
        expect(selections).toEqual(writes.length === 2 ? ['Pines'] : ['Dunes']);
        return route.fulfill({ json: { operation, state: 'refused', reason: 'photo-unavailable',
            ...(writes.length === 2 ? { selectionFailures: [{ index: 0, reason: 'photo-unavailable' }] } : {}) } });
    });

    // Older tabs kept the draft and its first receipt in a single record.
    await page.evaluate(text => sessionStorage.setItem(
        'wayfarer.trip-photos.1/owner/trip/place/target/selection-refusal/lifetime', JSON.stringify({
            text, failures: [{ token: 'Cove', reason: 'selection-changed' }],
            draft: { session: 'legacy', version: 1, items: [['Cove', { token: 'Cove', name: 'Cove' }]] }
        })), history);
    await page.reload();
    const add = page.getByRole('button', { name: 'Add photos' });
    const picker = page.locator('[data-photo-picker]');
    const notice = picker.locator('[data-picker-save-status]');
    const tray = picker.locator('[data-picker-selected] li');
    const save = picker.getByRole('button', { name: 'Add selected' });
    const choice = (name: string) => picker.getByRole('checkbox', { name, exact: true });
    await add.click();
    await expect(tray).toHaveText(['Cove Remove Preview changed.']);
    await choice('Cove').uncheck();
    await choice('Pines').check();
    await save.click();
    await expect(tray).toHaveText(['Pines Remove Preview unavailable.']);
    await choice('Cove').check();
    const attributed = ['Pines Remove Preview unavailable.', 'Cove Remove Preview changed.'];
    await expect(tray).toHaveText(attributed);

    await choice('Pines').uncheck();
    await choice('Cove').uncheck();
    await choice('Dunes').check();
    await save.click();
    await expect(notice).toContainText('The submitted photo was Dunes.');
    await choice('Pines').check();
    await choice('Cove').check();
    await page.reload();
    await add.click();
    await expect(notice).toContainText('The submitted photo was Dunes.');
    await expect(tray).toHaveText(['Dunes Remove', ...attributed]);
    await expect(save).toBeDisabled();
    await save.dispatchEvent('click');
    expect(writes).toEqual(['prepare', 'save', 'prepare', 'save']);
    await retain('successive-refusals', { tray: await tray.allTextContents(), notice: await notice.textContent(), writes });
});

/** Loses Cove's reply and serves its refusal only after the owner has a draft to check. */
async function mountRefusal(page: Page, kind: string, { legacy = false, keepPines = false } = {}) {
    const cover = kind.endsWith('-cover');
    let cove = '';
    let refusalReady = false;
    let replacedPreview = false;
    let current = { ...owner, profileRevision: 'same-source' };
    const requests: { method: string; path: string; endpoint: string; status: number; body: string | null; proof?: string }[] = [];
    await mountPhotos(page, kind, async (route, url) => {
        const request = route.request();
        const endpoint = url.pathname.split('/').at(-1)!;
        const body = request.postData();
        /** Records the actual HTTP request without recording preview bytes or auth headers. */
        const record = (status: number) => requests.push({ method: request.method(), path: url.pathname, endpoint,
            status, body, proof: request.headers()['x-wayfarer-trip-attempt'] });
        if (endpoint === 'owner') { record(200); return route.fulfill({ json: current }); }
        if (endpoint === 'picker') return route.fulfill({ json: { items: ['Cove', 'Pines'].map(tile), more: false } });
        if (endpoint === 'picker-image') {
            const name = url.searchParams.get('handle')!;
            return route.fulfill({ body: 'preview',
                headers: { 'X-Wayfarer-Photo-Selection': name === 'Cove' && replacedPreview ? 'Cove-fresh' : name } });
        }
        if (endpoint === 'receipt') {
            if (!refusalReady) { record(204); return route.fulfill({ status: 204 }); }
            record(200);
            return route.fulfill({ json: { operation: cove, state: 'refused', reason: 'selection-changed',
                ...(legacy ? {} : { selectionFailures: [{ index: keepPines ? 1 : 0, reason: 'selection-changed' }] }) } });
        }
        if (endpoint === 'prepare') {
            record(200);
            return route.fulfill({ json: { proof: request.postDataJSON().selections[0] + '-permit' } });
        }
        expect(endpoint).toBe('save');
        const edit = request.postDataJSON();
        if (!cove) {
            cove = edit.operation;
            record(0);
            return route.abort('timedout');
        }
        record(200);
        current = { ...current, revision: 'after-pines' };
        return route.fulfill({ json: { operation: edit.operation, state: 'applied', savedRevision: current.revision } });
    });

    const picker = page.locator('[data-photo-picker]');
    const notice = picker.locator('[data-picker-save-status]');
    const galleryStatus = page.locator('[data-photo-status]');
    const open = page.getByRole('button', { name: cover ? 'Choose Immich cover' : 'Add photos' });
    const confirm = picker.getByRole('button', { name: cover ? 'Use selected photo' : 'Add selected' });
    const saveCover = page.getByRole('button', { name: 'Save cover', exact: true });
    const cancel = picker.getByRole('button', { name: 'Cancel' });
    const check = picker.getByRole('button', { name: 'Check original save', exact: true });
    const coveChoice = picker.getByRole('checkbox', { name: 'Cove' });
    const pines = picker.getByRole('checkbox', { name: 'Pines' });

    await open.click();
    if (keepPines) await pines.check();
    await coveChoice.check();
    if (legacy) await pines.check();
    await confirm.click();
    if (cover) await saveCover.click();
    await expect(cover ? galleryStatus : notice).toContainText('Save unconfirmed');
    return { picker, notice, galleryStatus, open, confirm, saveCover, cancel, check, coveChoice, pines, requests,
        writes: () => requests.filter(request => request.method === 'POST'),
        replacePreview: () => { replacedPreview = true; },
        settle: (revision = owner.revision) => { refusalReady = true; current = { ...current, revision }; } };
}

/** Retains the decision beside its exact controlled transport record on request. */
async function retain(name: string, evidence: object) {
    const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (output) await writeFile(join(output, `${name}.json`), JSON.stringify({
        head: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION, ...evidence
    }, null, 2) + '\n');
}

for (const draft of ['replaced before reload', 'reopened', 'legacy receipt', 'cleared', 'cancelled']) {
    test(`photo refusal guidance follows the current Place draft (${draft})`, async ({ page }) => {
        const legacy = draft === 'legacy receipt';
        const keepPines = draft === 'replaced before reload';
        const photo = await mountRefusal(page, 'place', { legacy, keepPines });
        const { picker, notice, galleryStatus, open, confirm, cancel, check, coveChoice, pines, requests, writes } = photo;
        if (draft === 'reopened') {
            await cancel.click();
            await open.click();
            await pines.check();
            await Promise.all([
                page.waitForResponse(response => response.url().endsWith('/receipt') && response.status() === 204),
                check.click()
            ]);
            await expect(notice).toContainText('Save unconfirmed');
            await expect(confirm).toBeDisabled();
            expect(requests.some(request => request.endpoint === 'receipt' && request.status === 204)).toBe(true);
            expect(writes()).toHaveLength(2);
        } else if (keepPines) {
            await coveChoice.uncheck();
            photo.replacePreview();
            await picker.getByRole('button', { name: 'All photos' }).click();
            await coveChoice.check();
        } else if (draft === 'cleared') {
            await coveChoice.uncheck();
        } else if (draft === 'cancelled') {
            await cancel.click();
        } else if (legacy) {
            // Reopen a retained attempt written before there was separate picker intent storage.
            await page.evaluate(() => sessionStorage.removeItem(
                'wayfarer.trip-photos.1/owner/trip/place/target/picker-draft/lifetime'));
        }

        const revision = draft === 'reopened' ? 'tab-b-current' : owner.revision;
        photo.settle(revision);
        if (draft !== 'reopened') {
            await page.reload();
            await expect(galleryStatus).toContainText('The earlier photo change was not saved.');
            await open.click();
        } else {
            await check.click();
        }
        const historical = legacy || keepPines ? 'The earlier photo change was not saved. A selected preview changed.' : history;
        await expect(notice).toContainText(historical);
        const tray = picker.locator('[data-picker-selected] li');
        if (draft === 'cleared' || draft === 'cancelled') {
            await expect(tray).toHaveCount(0);
            await expect(coveChoice).not.toBeChecked();
            await expect(notice).not.toContainText(galleryCorrection);
            await expect(confirm).toBeDisabled();
            expect(writes()).toHaveLength(2);
            await retain(`place-${draft}`, { tray: await tray.allTextContents(), notice: await notice.textContent(), requests });
            return;
        } else if (legacy) {
            await expect(tray).toHaveText(['Cove Remove', 'Pines Remove']);
            await expect(notice).not.toContainText(galleryCorrection);
            await expect(confirm).toBeEnabled();
            await coveChoice.uncheck();
        }

        const nextSelections = keepPines ? ['Pines', 'Cove-fresh'] : ['Pines'];
        await expect(tray).toHaveText(nextSelections.map(token => `${token.replace('-fresh', '')} Remove`));
        await expect(pines).toBeChecked();
        await expect(notice).toContainText(historical);
        await expect(notice).not.toContainText(galleryCorrection);
        await expect(confirm).toBeEnabled();
        expect(writes()).toHaveLength(2);
        const ready = { text: await notice.textContent(), tray: await tray.allTextContents(), enabled: await confirm.isEnabled() };
        await confirm.click();
        await expect(galleryStatus).toHaveText('Photo change saved.');
        await expect(picker).toBeHidden();
        expect(writes().map(request => request.endpoint)).toEqual(['prepare', 'save', 'prepare', 'save']);
        const [, original, prepare, save] = writes();
        expect(save.body).toBe(prepare.body);
        expect(save.proof).toBe('Pines-permit');
        expect(JSON.parse(save.body!)).toMatchObject({ instance: owner.instance, revision, kind: 'add', selections: nextSelections });
        expect(JSON.parse(save.body!).operation).not.toBe(JSON.parse(original.body!).operation);
        await retain(`place-${draft.replaceAll(' ', '-')}`, { ready, requests });
    });
}

test('photo refusal guides the unchanged Region cover stage, not the next picker selection', async ({ page }) => {
    const photo = await mountRefusal(page, 'region-cover');
    const { picker, notice, galleryStatus, open, confirm, saveCover, check, cancel, pines, requests, writes } = photo;
    await open.click();
    await pines.check();
    await page.reload();
    await expect(galleryStatus).toContainText('Save unconfirmed');
    await open.click();
    await expect(pines).toBeChecked();
    photo.settle();
    await check.click();
    await expect(notice).toContainText(history);
    await expect(notice).not.toContainText(coverCorrection);
    await expect(confirm).toBeEnabled();
    const newerPicker = await notice.textContent();
    await cancel.click();
    await expect(galleryStatus).toContainText(coverCorrection);
    await expect(saveCover).toBeDisabled();
    await saveCover.dispatchEvent('click');
    const refusedStage = await galleryStatus.textContent();
    await open.click();
    await pines.check();
    await confirm.click();
    await expect(picker).toBeHidden();
    await expect(galleryStatus).toContainText('Pines selected. Save cover to replace the saved source.');
    await expect(galleryStatus).not.toContainText(coverCorrection);
    const newerStage = await galleryStatus.textContent();
    expect(writes()).toHaveLength(2);
    await saveCover.click();
    await expect(galleryStatus).toHaveText('Photo change saved.');
    expect(writes().map(request => request.endpoint)).toEqual(['prepare', 'save', 'prepare', 'save']);
    const [, , prepare, save] = writes();
    expect(save.body).toBe(prepare.body);
    expect(save.proof).toBe('Pines-permit');
    expect(JSON.parse(save.body!)).toMatchObject({ instance: owner.instance, revision: owner.revision,
        kind: 'cover-photo', coverVersion: owner.coverVersion, selections: ['Pines'] });
    await retain('region-cover', { newerPicker, refusedStage, newerStage, requests });
});
