import { button, element, photoHttp } from './http.js';
import { photoPicker } from './picker.js';
import { photoSettings } from './settings.js';
import { photoRecovery } from './recovery.js';

const root = document.querySelector('#trip-photos');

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
const ownerRows = (state, edit, open) => {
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
            () => edit('share', { attachment: item.id, shared: !item.shared })),
        up, down, button('Remove photo', () => edit('remove', { attachment: item.id })));
        row.append(controls);
        return row;
    });
};

/** Tracks independent historical outcome and fresh gallery state. Out-of-order refreshes cannot replace newer reads. */
const mountOwner = (root, request, open) => {
    const add = root.querySelector('[data-photo-add]');
    const config = root.querySelector('[data-photo-settings]');
    const check = root.querySelector('[data-photo-refresh]');
    const status = root.querySelector('[data-photo-status]');
    const retry = root.querySelector('[data-photo-retry]');
    const storageKey = `wayfarer.trip-photos.1/${root.dataset.owner}/${root.dataset.trip}/${root.dataset.instance}`;
    let saved;
    let generation = 0;
    let message = '';
    let stale = false;

    /** Keeps last-checked state labeled if a separate refresh fails. */
    const report = (text = message) => {
        message = text;
        status.textContent = [message, stale ? (saved ? 'Showing the last checked gallery.' :
            'Current gallery unavailable.') : ''].filter(Boolean).join(' ');
        retry.hidden = !message.startsWith('Save unconfirmed');
        check.hidden = !stale && retry.hidden && !recovery.awaitingGallery;
    };

    /** Hold gallery edits, but leave the last checked photos and separate settings available. */
    const updateEditControls = () => {
        const held = recovery.awaitingGallery;
        add.disabled = held || !saved || (!stale && (!saved.enabled || !saved.connected));
        root.querySelectorAll('[data-photo-edits]').forEach(controls => { controls.disabled = held; });
        picker.hold(held);
    };

    /** A fresh read never acts as proof of the outcome of an earlier write. */
    const refresh = async () => {
        const reading = ++generation;
        const releasesHold = recovery.awaitingGallery;
        try {
            const result = await (await request('owner')).json();
            if (reading !== generation) return;
            if (result.instance !== root.dataset.instance || !result.revision || !Array.isArray(result.photos))
                throw new Error('Invalid owner gallery');
            const rows = ownerRows(result, edit, open);
            saved = result;
            stale = false;
            root.hidden = !saved.enabled && !saved.connected && !saved.photos.length;
            root.querySelector('[data-photo-gallery]').replaceChildren(...rows);
            if (releasesHold) recovery.galleryRefreshed();
        } catch {
            if (reading !== generation) return;
            stale = true;
            root.hidden = false;
        }
        config.disabled = !saved;
        updateEditControls();
        report();
    };

    /** Sends an edit scoped to the precise gallery revision the owner saw. */
    const edit = (kind, fields, revision = saved?.revision, draft = null) => {
        if (!saved || !revision) return;
        void recovery.send({ operation: crypto.randomUUID(), instance: saved.instance, revision, kind, ...fields }, draft);
    };
    const picker = photoPicker(root, request, (revision, draft, selections) => edit('add', { selections }, revision, draft),
        add, () => recovery.awaitingGallery ? refresh() : recovery.check(), () => recovery.retry());
    const settings = photoSettings(root, request, refresh, config);
    const recovery = photoRecovery(request, storageKey, (text) => {
        report(text);
        picker.status(text);
    }, (result, attempt) => {
        const text = result.state === 'unknown' ? 'The previous save result is no longer retained. Its outcome is unknown.' :
            result.state === 'applied' ? 'Photo change saved.' :
                `Photo change not saved. ${refusals[result.reason] ?? 'Check the current gallery and try again.'}`;
        report(text);
        picker.status(text);
        if (result.state !== 'unknown') picker.outcome(result, attempt);
        updateEditControls();
        void refresh();
    });

    add.addEventListener('click', () => picker.open(saved.revision));
    config.addEventListener('click', () => settings.open(saved));
    check.addEventListener('click', () => { void recovery.check(); void refresh(); });
    retry.addEventListener('click', () => { void recovery.retry(); });
    void refresh();
    void recovery.check();
};

if (root) {
    const request = photoHttp(root);
    const open = lightbox(root);
    if (root.dataset.owner) mountOwner(root, request, open);
    else void mountVisitor(root, request, open);
}
