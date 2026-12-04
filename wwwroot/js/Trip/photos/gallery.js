import { button, element, photoHttp } from './http.js';
import { photoPicker } from './picker.js';
import { photoSettings } from './settings.js';
import { photoRecovery } from './recovery.js';
import { coverDraftState } from './coverDraft.js';

const visibility = {
    visible: 'Visible',
    'owner-only': 'Hidden — owner only',
    'trip-private': 'Hidden — Trip private',
    'folder-ineligible': 'Hidden — folder not eligible',
    'preview-changed': 'Hidden — preview changed',
    'media-unavailable': 'Hidden — media unavailable'
};

const refusals = {
    'gallery-changed': 'The saved gallery or connection changed.',
    'selection-changed': 'A selected preview changed. Remove it from the selection and deliberately select the new preview.',
    'photo-unavailable': 'At least one selected photo is unavailable.',
    'media-unavailable': 'The media is unavailable.',
    'preview-changed': 'The preview changed. Reselect it to attach the new image owner-only.',
    'gallery-limit': 'This gallery can contain at most 30 photos.',
    'attempt-expired': 'The attempt expired without a retained save result.'
};

/** Gallery navigation only knows the projection given to it, never hidden rows. */
const lightbox = (root) => {
    const dialog = root.querySelector('[data-photo-view]');
    const title = dialog.querySelector('[data-photo-view-title]');
    const image = dialog.querySelector('[data-photo-view-image]');
    const previous = dialog.querySelector('[data-photo-prev]');
    const next = dialog.querySelector('[data-photo-next]');
    let items = [];
    let index = 0;
    let opener;

    /** Updates visual, text and navigation position from the identical projected order. */
    const show = () => {
        const item = items[index];
        const text = `Trip photo ${item.position} of ${item.count}`;
        title.textContent = text;
        image.alt = text;
        image.src = item.url;
        previous.disabled = index === 0;
        next.disabled = index === items.length - 1;
    };

    previous.addEventListener('click', () => { index -= 1; show(); if (previous.disabled) next.focus(); });
    next.addEventListener('click', () => { index += 1; show(); if (next.disabled) previous.focus(); });
    dialog.addEventListener('close', () => {
        image.removeAttribute('src');
        opener?.focus();
    });
    return (list, item, trigger) => {
        items = list;
        index = items.indexOf(item);
        opener = trigger;
        show();
        dialog.showModal();
    };
};

/** One image and generic caption. Provider source text is never used in visitor rendering. */
const photoButton = (item, items, open) => {
    const trigger = button(`Photo ${item.position} of ${item.count}`, () => open(items, item, trigger));
    const image = element('img', null, 'd-block rounded mb-1 mx-auto');
    image.src = item.url;
    image.alt = '';
    image.loading = 'lazy';
    trigger.prepend(image);
    return trigger;
};

/** A visitor always uses the anonymous projection, even while signed in as an unrelated account. */
const mountVisitor = async (root, request, open) => {
    try {
        const items = await (await request(`visitor/${root.dataset.instance}`)).json();
        if (!items.length) { root.remove(); return; }
        root.querySelector('[data-photo-gallery]').classList.add('d-flex', 'flex-wrap', 'gap-2');
        root.querySelector('[data-photo-gallery]').replaceChildren(...items.map((item) => {
            const row = element('li');
            row.append(photoButton(item, items, open));
            return row;
        }));
        root.hidden = false;
    } catch { root.remove(); } // The Trip remains the complete surface when photos cannot be checked.
};

/** Owner list shows saved consent independently from the current availability and last visitor check. */
const ownerRows = (state, edit, open, cover) => {
    const photos = state.photos.map((item, index) => ({ ...item, position: index + 1, count: state.photos.length }));
    const previewable = photos.filter((item) => item.url);
    const order = photos.map((photo) => photo.id);
    return photos.map((item, index) => {
        const row = element('li', null, 'border-top py-2');
        if (item.url) row.append(photoButton(item, previewable, open));
        else row.append(element('p', `Photo ${item.position}`, 'fw-semibold mb-1'));
        row.append(element('div', `Saved choice — ${item.shared ? 'Show on public Trip' : 'Owner only'}`, 'small'));
        row.append(element('div', `Visitor visibility at last check — ${visibility[item.visitorState]}`, 'small text-body-secondary'));
        if (item.availability === 'preview-changed') {
            row.append(element('p', 'Preview changed. Reselect this photo to attach it again as owner only.', 'small'));
        } else if (item.availability === 'media-unavailable') {
            row.append(element('p', 'Media unavailable.', 'small'));
        }
        const controls = element('fieldset', null, 'd-flex flex-wrap gap-1 mt-1');
        controls.dataset.photoEdits = '';
        const move = (offset) => {
            const next = [...order];
            [next[index], next[index + offset]] = [next[index + offset], next[index]];
            edit('order', { order: next });
        };
        const up = button('Move up', () => move(-1));
        const down = button('Move down', () => move(1));
        up.disabled = index === 0;
        down.disabled = index === photos.length - 1;
        controls.append(button(item.shared ? 'Stop sharing' : 'Show on public Trip',
            () => edit('share', { attachment: item.id, shared: !item.shared })));
        if (!cover) controls.append(up, down, button('Remove photo', () => edit('remove', { attachment: item.id })));
        row.append(controls);
        return row;
    });
};

/** Tracks independent historical outcome and fresh gallery state. Out-of-order refreshes cannot replace newer reads. */
const mountOwner = (root, request, open, coverDraft = null) => {
    const cover = root.dataset.photoKind?.endsWith('-cover');
    const saveCover = root.querySelector('[data-cover-save]');
    const useUrl = root.querySelector('[data-cover-url]');
    const clear = root.querySelector('[data-cover-clear]');
    const coverState = cover ? coverDraftState(root, coverDraft) : null;
    let staged = null;
    let coverPickerBase = null;
    const add = root.querySelector('[data-photo-add]');
    const config = root.querySelector('[data-photo-settings]');
    const check = root.querySelector('[data-photo-refresh]');
    const status = root.querySelector('[data-photo-status]');
    const retry = root.querySelector('[data-photo-retry]');
    const { owner, trip, photoKind, photoTarget, instance } = root.dataset;
    const storageKey = `wayfarer.trip-photos.1/${owner}/${trip}/${photoKind ? `${photoKind}/${photoTarget}` : instance}`;
    const stagedKey = `${storageKey}/cover-draft`;
    if (cover) {
        try { staged = JSON.parse(sessionStorage.getItem(stagedKey) ?? 'null'); }
        catch { /* Nothing recoverable from local draft storage. */ }
    }
    const rememberStage = (value) => {
        staged = value;
        if (value) sessionStorage.setItem(stagedKey, JSON.stringify(value));
        else sessionStorage.removeItem(stagedKey);
    };
    let saved;
    let generation = 0;
    let message = '';
    let stale = false;

    /** Keeps last-checked state labeled if a separate refresh fails. */
    const report = (text = message) => {
        message = text;
        const subject = cover ? 'cover' : 'gallery';
        status.textContent = [message, stale ? (saved ? `Showing the last checked ${subject}.` :
            `Current ${subject} unavailable.`) : ''].filter(Boolean).join(' ');
        retry.hidden = !message.startsWith('Save unconfirmed');
        if (cover) status.textContent += staged ? ' Immich photo selected. Save cover to replace the saved source.' : '';
        check.hidden = !cover && !stale && retry.hidden && !recovery.awaitingGallery;
    };

    /** Hold gallery edits, but leave the last checked photos and separate settings available. */
    const updateEditControls = () => {
        const held = recovery.awaitingGallery || message.startsWith('Save unconfirmed');
        add.disabled = held || !saved || (!stale && (!saved.enabled || !saved.connected));
        root.querySelectorAll('[data-photo-edits]').forEach(controls => { controls.disabled = held; });
        picker.hold(held);
        if (!cover) return;
        add.textContent = 'Choose Immich cover';
        saveCover.hidden = !staged;
        useUrl.hidden = !saved;
        clear.hidden = !saved?.photos.length && !saved?.coverUrl && !staged;
        const coverHeld = held || stale || /^(Checking the original save|Retrying the original save|Pending change)/.test(message);
        saveCover.disabled = useUrl.disabled = clear.disabled = coverHeld;
        coverState.render(coverHeld);
    };

    /** A fresh read never acts as proof of the outcome of an earlier write. */
    const refresh = async () => {
        const reading = ++generation;
        const releasesHold = recovery.awaitingGallery;
        try {
            const result = await (await request('owner')).json();
            if (reading !== generation) return;
            if ((!photoKind && result.instance !== instance) || !result.instance || !result.revision || !Array.isArray(result.photos))
                throw new Error('Invalid owner gallery');
            const rows = ownerRows(result, edit, open, cover);
            saved = result;
            coverState?.observe(saved);
            stale = false;
            root.hidden = !saved.enabled && !saved.connected && !saved.photos.length;
            root.querySelector('[data-photo-gallery]').replaceChildren(...rows);
            picker.configureNearby(photoKind === 'place' ? result : null);
            if (releasesHold) recovery.galleryRefreshed();
        } catch {
            if (reading !== generation) return;
            stale = true;
            root.hidden = false;
        }
        if (config) config.disabled = !saved;
        updateEditControls();
        report();
    };

    /** Sends an edit scoped to the precise gallery revision the owner saw. */
    const edit = (kind, fields, revision = saved?.revision, draft = null) => {
        if (!saved || !revision) return;
        void recovery.send({ operation: crypto.randomUUID(), instance: saved.instance, revision, kind,
            ...(cover ? { coverBase: saved.coverUrl, coverVersion: saved.coverVersion } : {}), ...fields }, draft);
    };
    const picker = photoPicker(root, request, (revision, draft, selections) => {
        if (!cover) {
            edit('add', { selections }, revision, draft);
            return;
        }
        rememberStage({ key: crypto.randomUUID(), revision, instance: coverPickerBase.instance,
            coverBase: coverPickerBase.coverUrl, coverVersion: coverPickerBase.coverVersion, selections });
        root.querySelector('[data-photo-picker]').close();
        updateEditControls();
        report('');
    }, add, () => recovery.awaitingGallery ? refresh() : recovery.check(), () => recovery.retry());
    const settings = config ? photoSettings(root, request, refresh, config) : null;
    const recovery = photoRecovery(request, storageKey, (text) => {
        report(text);
        picker.status(text);
        updateEditControls();
    }, (result, attempt, historical) => {
        const text = result.state === 'unknown' ? 'The previous save result is no longer retained. Its outcome is unknown.' :
            result.state === 'applied' ? 'Photo change saved.' :
                `Photo change not saved. ${refusals[result.reason] ?? 'Check the current gallery and try again.'}`;
        report(text);
        picker.status(text);
        if (!cover && result.state !== 'unknown') picker.outcome(result, attempt);
        coverState?.outcome(result, attempt, historical);
        if (cover && result.state === 'applied' && staged && staged.key === attempt.draft?.key) rememberStage(null);
        if (cover && result.state === 'refused' && attempt.draft?.stage && !staged)
            rememberStage(attempt.draft.stage);
        updateEditControls();
        void refresh();
    });

    add.addEventListener('click', () => {
        if (cover) coverPickerBase = saved;
        picker.open(saved.revision);
    });
    config?.addEventListener('click', () => settings?.open(saved));
    saveCover?.addEventListener('click', () => {
        if (!staged) return;
        if (staged.instance !== saved.instance || staged.revision !== saved.revision || staged.coverVersion !== saved.coverVersion) {
            report('The saved cover changed. Choose a photo again to review the current cover.');
            return;
        }
        edit('cover-photo', { selections: staged.selections, coverBase: staged.coverBase, coverVersion: staged.coverVersion }, staged.revision,
            { key: staged.key, stage: staged, input: coverDraft?.read() });
    });
    /** URL and clear actions stay on the original comparison until deliberate review. */
    const replaceCover = (kind, fields) => {
        const base = coverState.base;
        if (!base || base.instance !== saved?.instance) {
            report('Review the saved cover before replacing it.');
            return;
        }
        edit(kind, { ...base, ...fields }, base.revision, { key: staged?.key, input: coverDraft?.read() });
    };
    useUrl?.addEventListener('click', () => {
        const input = coverDraft?.read();
        if (!input || !/^https?:\/\//i.test(input.trim())) {
            report('Enter a supported HTTP or HTTPS cover image URL.');
            return;
        }
        replaceCover('cover-url', { url: input });
    });
    clear?.addEventListener('click', () => replaceCover('clear-cover', {}));
    check.addEventListener('click', () => { void recovery.check(); void refresh(); });
    retry.addEventListener('click', () => { void recovery.retry(); });
    void refresh();
    void recovery.check();
};

/**
 * Mounts one editor without mutating its surrounding structural draft.
 * @param {HTMLElement} root
 * @param {{read: () => string, write: (url: string) => void} | null} coverDraft
 */
export const mountPhotoGallery = (root, coverDraft = null) => {
    const request = photoHttp(root);
    const open = lightbox(root);
    if (root.dataset.owner) mountOwner(root, request, open, coverDraft);
    else void mountVisitor(root, request, open);
};

const tripGallery = document.querySelector('#trip-photos');
if (tripGallery) mountPhotoGallery(tripGallery);
