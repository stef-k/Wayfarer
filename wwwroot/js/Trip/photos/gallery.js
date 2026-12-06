import { button, element, photoHttp } from './http.js';
import { photoPicker } from './picker.js';
import { photoSettings } from './settings.js';
import { photoRecovery } from './recovery.js';
import { coverDraftState, storedCoverDraft } from './coverDraft.js';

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
    let unavailable;
    let pending;
    let source;

    /** Navigation and closing discard the previous read and its temporary browser URL. */
    const release = () => {
        pending?.abort();
        image.removeAttribute('src');
        if (source) URL.revokeObjectURL(source);
        source = null;
    };

    /** Updates visual, text and navigation position from the identical projected order. */
    const show = async () => {
        release();
        const item = items[index];
        const text = `Trip photo ${item.position} of ${item.count}`;
        title.textContent = text;
        image.alt = text;
        previous.disabled = index === 0;
        next.disabled = index === items.length - 1;
        if (!unavailable) {
            image.src = item.url;
            return;
        }

        // Ask for the exact visitor URL again when opening a thumbnail or navigating.
        const reading = new AbortController();
        pending = reading;
        try {
            const response = await fetch(item.url, { cache: 'no-store', redirect: 'error', signal: reading.signal });
            if (!response.ok) throw new Error('Trip photo unavailable');
            const preview = await response.blob();
            if (reading.signal.aborted || !dialog.open) return;
            source = URL.createObjectURL(preview);
            image.src = source;
            await image.decode();
        } catch {
            if (reading.signal.aborted || !dialog.open) return;
            opener = unavailable(item);
            dialog.close();
        }
    };

    previous.addEventListener('click', () => { index -= 1; show(); if (previous.disabled) next.focus(); });
    next.addEventListener('click', () => { index += 1; show(); if (next.disabled) previous.focus(); });
    dialog.addEventListener('close', () => {
        release();
        opener?.focus();
    });
    return (list, item, trigger, onUnavailable) => {
        items = list;
        unavailable = onUnavailable;
        index = items.indexOf(item);
        opener = trigger;
        show();
        dialog.showModal();
    };
};

/** One image and generic caption. Provider source text is never used in visitor rendering. */
const photoButton = (item, items, open, onUnavailable) => {
    const trigger = button(`Photo ${item.position} of ${item.count}`, () => open(items, item, trigger, onUnavailable));
    const image = item.image ?? element('img');
    image.className = 'd-block rounded mb-1 mx-auto';
    image.alt = '';
    if (!item.image) {
        image.loading = 'lazy';
        image.src = item.url;
    }
    trigger.prepend(image);
    return trigger;
};

/** A visitor always uses the anonymous projection, even while signed in as an unrelated account. */
const mountVisitor = async (root, request, open) => {
    try {
        const items = await (await request(`visitor/${root.dataset.instance}`)).json();
        const results = await Promise.all(items.map(async ({ url }) => {
            const image = new Image();
            image.src = url;
            try {
                await image.decode();
                return { url, image };
            } catch { return null; }
        }));
        const visible = results.filter(Boolean);
        const gallery = root.querySelector('[data-photo-gallery]');
        gallery.classList.add('d-flex', 'flex-wrap', 'gap-2');

        /** Removing a denied image also retires its caption and lightbox position. */
        const remove = (item) => {
            const index = visible.indexOf(item);
            visible.splice(index, 1);
            render();
            return gallery.children[Math.min(index, visible.length - 1)]?.querySelector('button');
        };

        /** Build labels and keyboard navigation from the same ordered set of decoded previews. */
        const render = () => {
            if (!visible.length) { root.remove(); return; }
            gallery.replaceChildren(...visible.map((item, index) => {
                item.position = index + 1;
                item.count = visible.length;
                const row = element('li');
                row.append(photoButton(item, visible, open, remove));
                return row;
            }));
            root.hidden = false;
        };
        render();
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
    let pickerBase = null;
    let pickerOpenedWhileHeld = false;
    const add = root.querySelector('[data-photo-add]');
    const config = root.querySelector('[data-photo-settings]');
    const check = root.querySelector('[data-photo-refresh]');
    const status = root.querySelector('[data-photo-status]');
    const retry = root.querySelector('[data-photo-retry]');
    const pickerRetry = root.querySelector('[data-picker-retry]');
    const { owner, trip, photoKind, photoTarget, instance } = root.dataset;
    const storageKey = `wayfarer.trip-photos.1/${owner}/${trip}/${photoKind ? `${photoKind}/${photoTarget}` : instance}`;
    const stage = cover ? storedCoverDraft(storageKey, instance) : null;
    let saved;
    let generation = 0;
    let message = '';
    let history = '';
    let stale = false;
    let reopenRequired = !instance;
    let verifyingRetry = false;
    const reopenMessage = 'This page no longer shows the current target. Reopen it before changing photos.';

    /** A verified lifetime permits browsing independently of its pending writes. */
    const canBrowse = () => !reopenRequired && !stale && saved?.enabled && saved.connected;
    /** Every edit requires current state and a settled earlier attempt. */
    const writesHeld = () => reopenRequired || stale || recovery.held;

    /** Keeps last-checked state labeled if a separate refresh fails. */
    const report = (text = message) => {
        message = text;
        const subject = cover ? 'cover' : 'gallery';
        status.textContent = [message, history, reopenRequired ? reopenMessage : stale ? (saved ? `Showing the last checked ${subject}.` :
            `Current ${subject} unavailable.`) : ''].filter(Boolean).join(' ');
        // The modal and page offer the same retry, independently of the hold on new writes.
        retry.hidden = pickerRetry.hidden = !recovery.pending || !message.startsWith('Save unconfirmed');
        retry.disabled = pickerRetry.disabled = reopenRequired || verifyingRetry;
        if (stage?.value) status.textContent += reopenRequired ? ' Immich selection kept.' :
            ' Immich photo selected. Save cover to replace the saved source.';
        if (reopenRequired) picker.status(reopenMessage);
        check.hidden = !cover && !stale && retry.hidden && !recovery.awaitingGallery && !recovery.hasPrevious;
    };

    /** Leave the last checked photos and separate settings available without authorizing edits. */
    const updateEditControls = () => {
        const held = writesHeld();
        add.disabled = !canBrowse();
        root.querySelectorAll('[data-photo-edits]').forEach(controls => { controls.disabled = held; });
        picker.hold(held, stale || recovery.awaitingGallery);
        if (!cover) return;
        const staged = stage.value;
        add.textContent = 'Choose Immich cover';
        saveCover.hidden = !staged;
        useUrl.hidden = !saved;
        clear.hidden = !saved?.photos.length && !saved?.coverUrl && !staged;
        saveCover.disabled = useUrl.disabled = clear.disabled = held;
        coverState.render(held);
    };

    /** A fresh read never acts as proof of the outcome of an earlier write. */
    const refresh = async () => {
        if (reopenRequired) {
            root.hidden = false;
            updateEditControls();
            report();
            return false;
        }
        const reading = ++generation;
        const releasesHold = recovery.awaitingGallery;
        try {
            const result = await (await request('owner')).json();
            if (reading !== generation) return false;
            if (!result.instance || !result.revision || !Array.isArray(result.photos))
                throw new Error('Invalid owner gallery');
            if (result.instance !== instance) {
                reopenRequired = true;
                throw new Error('Photo target replaced');
            }
            const rows = ownerRows(result, edit, open, cover);
            saved = result;
            coverState?.observe(saved);
            stale = false;
            root.hidden = !saved.enabled && !saved.connected && !saved.photos.length;
            root.querySelector('[data-photo-gallery]').replaceChildren(...rows);
            picker.configureNearby(photoKind === 'place' ? result : null);
            if (releasesHold) {
                recovery.galleryRefreshed();
                // A picker opened for browsing did not yet have a writable comparison.
                if (pickerOpenedWhileHeld) pickerBase = result;
                pickerOpenedWhileHeld = false;
            }
        } catch {
            if (reading !== generation) return false;
            stale = true;
            root.hidden = false;
        }
        if (config) config.disabled = reopenRequired || !saved;
        updateEditControls();
        report();
        return !stale;
    };

    /** Sends an edit scoped to the precise gallery revision the owner saw. */
    const edit = (kind, fields, revision = saved?.revision, draft = null) => {
        if (writesHeld() || !saved || !revision) return;
        void recovery.send({ operation: crypto.randomUUID(), revision, kind,
            ...(cover ? { coverBase: saved.coverUrl, coverVersion: saved.coverVersion } : {}), ...fields, instance }, draft);
    };
    /** Retry only after a same-lifetime read, and only with this lifetime's exact retained attempt. */
    const retryPrevious = async () => {
        if (retry.hidden || retry.disabled) return;
        verifyingRetry = true;
        report();
        try {
            if (await refresh()) await recovery.retry(instance);
        } finally {
            verifyingRetry = false;
            report();
        }
    };
    const picker = photoPicker(root, request, (draft, selections) => {
        if (writesHeld() || !pickerBase) return;
        pickerOpenedWhileHeld = false;
        const { revision, instance, coverUrl, coverVersion } = pickerBase;
        if (!cover) {
            edit('add', { selections }, revision, draft);
            return;
        }
        stage.set({ key: crypto.randomUUID(), revision, instance, coverBase: coverUrl, coverVersion, selections });
        root.querySelector('[data-photo-picker]').close();
        updateEditControls();
        report('');
    }, add, () => stale || recovery.awaitingGallery ? refresh() : recovery.check());
    const settings = config ? photoSettings(root, request, refresh, config) : null;
    const recovery = photoRecovery(request, storageKey, (text) => {
        if (text !== undefined) picker.status(text);
        report(text);
        updateEditControls();
    }, (result, attempt, historical) => {
        const text = result.state === 'unknown' ? 'The previous save result is no longer retained. Its outcome is unknown.' :
            result.state === 'applied' ? 'Photo change saved.' :
                `Photo change not saved. ${refusals[result.reason] ?? 'Check the current gallery and try again.'}`;
        picker.status(text);
        report(text);
        if (JSON.parse(attempt.body).instance === instance) {
            if (!cover && result.state !== 'unknown') picker.outcome(result, attempt);
            coverState?.outcome(result, attempt, historical);
            if (stage?.value && result.state === 'applied' && stage.value.key === attempt.draft?.key) stage.set(null);
            if (stage && result.state === 'refused' && attempt.draft?.stage && !stage.value)
                stage.set(attempt.draft.stage);
        }
        updateEditControls();
        void refresh();
    }, {
        instance: photoKind ? instance : undefined,
        // A receipt for an earlier lifetime reports history without touching current controls or drafts.
        reportHistory: text => { history = text; report(); }
    });

    add.addEventListener('click', () => {
        if (!canBrowse()) return;
        pickerBase = saved;
        pickerOpenedWhileHeld = recovery.held;
        picker.open();
    });
    config?.addEventListener('click', () => settings?.open(saved));
    saveCover?.addEventListener('click', () => {
        const staged = stage.value;
        if (!staged || !saved || writesHeld()) return;
        if (staged.instance !== saved.instance || staged.revision !== saved.revision || staged.coverVersion !== saved.coverVersion) {
            report('The saved cover changed. Choose a photo again to review the current cover.');
            return;
        }
        edit('cover-photo', { selections: staged.selections, coverBase: staged.coverBase, coverVersion: staged.coverVersion }, staged.revision,
            { key: staged.key, stage: staged, input: coverDraft?.read() });
    });
    /** URL and clear actions stay on the original comparison until deliberate review. */
    const replaceCover = (kind, fields) => {
        if (writesHeld()) return;
        const base = coverState.base;
        if (!base || base.instance !== saved?.instance) {
            report('Review the saved cover before replacing it.');
            return;
        }
        edit(kind, { ...base, ...fields }, base.revision, { key: stage?.value?.key, input: coverDraft?.read() });
    };
    useUrl?.addEventListener('click', () => {
        if (writesHeld()) return;
        const input = coverDraft?.read();
        if (!input || !/^https?:\/\//i.test(input.trim())) {
            report('Enter a supported HTTP or HTTPS cover image URL.');
            return;
        }
        replaceCover('cover-url', { url: input });
    });
    clear?.addEventListener('click', () => replaceCover('clear-cover', {}));
    check.addEventListener('click', () => { void recovery.check(); void refresh(); });
    retry.addEventListener('click', retryPrevious);
    pickerRetry.addEventListener('click', retryPrevious);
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
