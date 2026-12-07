import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { mountPhotos, owner, tile } from './planningPhotoMount';

const history = 'The earlier photo change was not saved. A selected preview changed. The submitted photo was Cove.';
const galleryCorrection = 'Remove it from the selection';
const coverCorrection = 'Choose the staged Immich cover photo again';

/** Loses Cove's reply and serves its refusal only after the owner has a draft to check. */
async function mountRefusal(page: Page, kind: string) {
    const cover = kind.endsWith('-cover');
    let cove = '';
    let refusalReady = false;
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
        if (endpoint === 'picker-image') return route.fulfill({ body: 'preview',
            headers: { 'X-Wayfarer-Photo-Selection': url.searchParams.get('handle')! } });
        if (endpoint === 'receipt') {
            if (!refusalReady) { record(204); return route.fulfill({ status: 204 }); }
            record(200);
            return route.fulfill({ json: { operation: cove, state: 'refused', reason: 'selection-changed' } });
        }
        if (endpoint === 'prepare') {
            record(200);
            return route.fulfill({ json: { proof: request.postDataJSON().selections[0] + '-permit' } });
        }
        expect(endpoint).toBe('save');
        const edit = request.postDataJSON();
        if (edit.selections[0] === 'Cove') {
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
    await coveChoice.check();
    await confirm.click();
    if (cover) await saveCover.click();
    await expect(cover ? galleryStatus : notice).toContainText('Save unconfirmed');
    return { picker, notice, galleryStatus, open, confirm, saveCover, cancel, check, coveChoice, pines, requests,
        writes: () => requests.filter(request => request.method === 'POST'),
        settle: (revision = owner.revision) => { refusalReady = true; current = { ...current, revision }; } };
}

/** Retains the decision beside its exact controlled transport record on request. */
async function retain(name: string, evidence: object) {
    const output = process.env.WAYFARER_PHOTO_EVIDENCE_DIR;
    if (output) await writeFile(join(output, `${name}.json`), JSON.stringify({
        head: process.env.WAYFARER_PHOTO_EVIDENCE_REVISION, ...evidence
    }, null, 2) + '\n');
}

for (const draft of ['unchanged', 'edited before refusal', 'reopened']) {
    test(`photo refusal guidance follows the current Place draft (${draft})`, async ({ page }) => {
        const photo = await mountRefusal(page, 'place');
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
        } else if (draft === 'edited before refusal') {
            await coveChoice.uncheck();
            await pines.check();
        }

        const revision = draft === 'reopened' ? 'tab-b-current' : owner.revision;
        photo.settle(revision);
        await check.click();
        await expect(notice).toContainText(history);
        await expect(confirm).toBeEnabled();
        let unchanged;
        if (draft === 'unchanged') {
            await expect(coveChoice).toBeChecked();
            await expect(notice).toContainText(galleryCorrection);
            unchanged = await notice.textContent();
            await coveChoice.uncheck();
            await pines.check();
        }

        await expect(picker.locator('[data-picker-selected] li')).toHaveText('Pines Remove');
        await expect(pines).toBeChecked();
        await expect(notice).toContainText(history);
        await expect(notice).not.toContainText(galleryCorrection);
        expect(writes()).toHaveLength(2);
        const ready = { text: await notice.textContent(), selected: await pines.isChecked(), enabled: await confirm.isEnabled() };
        await confirm.click();
        await expect(galleryStatus).toHaveText('Photo change saved.');
        await expect(picker).toBeHidden();
        expect(writes().map(request => request.endpoint)).toEqual(['prepare', 'save', 'prepare', 'save']);
        const [, original, prepare, save] = writes();
        expect(save.body).toBe(prepare.body);
        expect(save.proof).toBe('Pines-permit');
        expect(JSON.parse(save.body!)).toMatchObject({ instance: owner.instance, revision, kind: 'add', selections: ['Pines'] });
        expect(JSON.parse(save.body!).operation).not.toBe(JSON.parse(original.body!).operation);
        await retain(`place-${draft.replaceAll(' ', '-')}`, { unchanged, ready, requests });
    });
}

test('photo refusal guides the unchanged Region cover stage, not the next picker selection', async ({ page }) => {
    const photo = await mountRefusal(page, 'region-cover');
    const { picker, notice, galleryStatus, open, confirm, saveCover, check, cancel, pines, requests, writes } = photo;
    await open.click();
    await pines.check();
    photo.settle();
    await check.click();
    await expect(notice).toContainText(history);
    await expect(notice).not.toContainText(coverCorrection);
    await expect(confirm).toBeEnabled();
    const newerPicker = await notice.textContent();
    await cancel.click();
    await expect(galleryStatus).toContainText(coverCorrection);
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
