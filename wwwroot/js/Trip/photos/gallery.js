import { button, element, photoHttp } from './http.js';
import { photoPicker } from './picker.js';
import { storedPickerDraft } from './pickerDraft.js';
import { photoSettings } from './settings.js';
import { photoRecovery } from './recovery.js';
import { coverComparison, coverDraftState, sameCoverComparison, storedCoverDraft } from './coverDraft.js';
import { refusalText, refusedSelection, selectionProblem, storedSelectionRefusal } from './refusal.js';

const visibility = {
    visible: 'Visible',
    'owner-only': 'Hidden — owner only',
    'trip-private': 'Hidden — Trip private',
    'folder-ineligible': 'Hidden — folder not eligible',
    'preview-changed': 'Hidden — preview changed',
    'media-unavailable': 'Hidden — media unavailable'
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
    const add = root.querySelector('[data-photo-add]');
    const config = root.querySelector('[data-photo-settings]');
    const check = root.querySelector('[data-photo-refresh]');
    const checkLabel = check.textContent;
    const status = root.querySelector('[data-photo-status]');
    const retry = root.querySelector('[data-photo-retry]');
    const pickerRetry = root.querySelector('[data-picker-retry]');
    const { owner, trip, photoKind, photoTarget, instance } = root.dataset;
    const storageKey = `wayfarer.trip-photos.1/${owner}/${trip}${photoKind ? `/${photoKind}/${photoTarget}` : ''}`;
    const refusal = storedSelectionRefusal(storageKey, instance);
    const stage = cover ? storedCoverDraft(storageKey, instance) : null;
    const coverState = cover ? coverDraftState(root, coverDraft, base => {
        if (stageNeedsReview()) stage.set({ ...stage.value, ...base });
        render('');
    }) : null;
    let saved;
    let generation = 0;
    let message = '';
    let history = '';
    let editRefusal = '';
    let stale = false;
    let readingOwner = false;
    let reopenRequired = !instance;
    let verifyingRetry = false;
    const reopenMessage = 'This page no longer shows the current target. Reopen it before changing photos.';
    const subject = cover ? 'cover' : 'gallery';
    const refreshLabel = `Refresh ${subject}`;

    /** A verified lifetime permits browsing independently of its pending writes. */
    const canBrowse = () => !reopenRequired && !stale && saved?.enabled && saved.connected;
    /** Every edit requires current state and a settled earlier attempt. */
    const writesHeld = () => !root.isConnected || reopenRequired || stale || readingOwner || verifyingRetry || recovery.held;

    /** One mode supplies both the controls and their compared target. A null base is not an existing comparison. */
    const pickerDecision = base => {
        if (reopenRequired) return { notice: reopenMessage };
        if (readingOwner) return { notice: `Checking the current ${subject}…` };
        if (stale || recovery.awaitingGallery) return { check: refreshLabel,
            notice: `The current ${subject} could not be verified. Refresh to continue, or reopen if the target is gone.` };
        if (recovery.busy || verifyingRetry) return {};
        if (recovery.pending) return { check: 'Check original save' };
        if (!canBrowse() || writesHeld()) return { notice: 'Photo selection is not available for this target.' };
        const current = { ...coverComparison(saved), profileRevision: saved.profileRevision };
        if (!base) return { writable: current };
        if (!matchesSaved(base) || base.profileRevision !== current.profileRevision) return { review: current,
            notice: `Review the current ${subject} before saving this selection. Your selection can be kept.` };
        return { writable: base };
    };

    /** Compares exactly the fields required by the routed save, including independent cover changes. */
    const matchesSaved = base => cover ? sameCoverComparison(base, saved) :
        Boolean(saved && base?.instance === saved.instance && base.revision === saved.revision);
    /** A stage is not authority to replace a different saved source. */
    const stageNeedsReview = () => stage?.value && !matchesSaved(stage.value);
    /** A staged choice with an exact refused token must be replaced by a fresh preview before Save cover. */
    const coverProblem = () => !reopenRequired && selectionProblem(refusal.value?.failures, stage?.value?.selections?.[0]);

    /** A replacement observed by a preview or owner read permanently fences this mounted editor. */
    const markReplaced = () => {
        reopenRequired = true;
        if (config) config.disabled = true;
        render();
    };

    /** Keep history, the current read and the actions available to continue separate. */
    const render = (text = message) => {
        message = text;
        const held = writesHeld();
        const freshness = reopenRequired ? reopenMessage : stale ? (saved ? `Showing the last checked ${subject}.` :
            `Current ${subject} unavailable.`) : '';
        const pending = recovery.pending;
        status.textContent = [message, editRefusal || refusal.value?.text, history, freshness].filter(Boolean).join(' ');
        retry.hidden = pickerRetry.hidden = !pending || recovery.busy;
        retry.disabled = pickerRetry.disabled = !root.isConnected || reopenRequired || readingOwner || verifyingRetry;
        check.hidden = !cover && !stale && !pending && !recovery.awaitingGallery && !recovery.hasPrevious;
        check.disabled = readingOwner || verifyingRetry;
        const onlyRefresh = !pending && !recovery.hasPrevious && (stale || recovery.awaitingGallery) && !reopenRequired;
        check.textContent = onlyRefresh ? refreshLabel : checkLabel;
        add.disabled = !canBrowse();
        root.querySelectorAll('[data-photo-edits]').forEach(controls => { controls.disabled = held; });
        picker.render();
        if (!cover) return;
        const staged = stage.value;
        const needsReview = stageNeedsReview();
        const problem = coverProblem();
        const sourceReviewed = matchesSaved(coverState.base);
        if (staged) {
            const selection = staged.name ? `${staged.name} selected.` : 'Immich photo selected.';
            const correction = problem && `${problem} Choose the staged Immich cover photo again to get a fresh preview.`;
            const next = held ? 'Selection kept.' : needsReview ? 'Review the saved cover before saving your selection.' :
                correction ? '' : 'Save cover to replace the saved source.';
            status.textContent += ` ${[selection, next, correction].filter(Boolean).join(' ')}`;
        }
        add.textContent = 'Choose Immich cover';
        saveCover.hidden = !staged;
        useUrl.hidden = !saved;
        clear.hidden = !saved?.photos.length && !saved?.coverUrl && !staged;
        saveCover.disabled = held || needsReview || Boolean(problem);
        useUrl.disabled = clear.disabled = held || !sourceReviewed;
        coverState.render(held, needsReview);
    };

    /** A fresh read never acts as proof of the outcome of an earlier write. */
    const refresh = async () => {
        if (!root.isConnected) return false;
        if (reopenRequired) {
            root.hidden = false;
            render();
            return false;
        }
        const reading = ++generation;
        const releasesHold = recovery.awaitingGallery;
        readingOwner = true;
        render();
        try {
            const result = await (await request('owner')).json();
            if (reading !== generation || !root.isConnected) return false;
            if (!result.instance || !result.revision || !Array.isArray(result.photos))
                throw new Error('Invalid owner gallery');
            if (reopenRequired || result.instance !== instance) {
                readingOwner = false;
                root.hidden = false;
                markReplaced();
                return false;
            }
            const rows = ownerRows(result, edit, open, cover);
            saved = result;
            coverState?.observe(saved);
            stale = false;
            root.hidden = !saved.enabled && !saved.connected && !saved.photos.length;
            root.querySelector('[data-photo-gallery]').replaceChildren(...rows);
            picker.configureNearby(photoKind === 'place' ? result : null);
            if (releasesHold) recovery.galleryRefreshed();
        } catch {
            if (reading !== generation || !root.isConnected) return false;
            stale = true;
            root.hidden = false;
        }
        if (config) config.disabled = reopenRequired || !saved;
        readingOwner = false;
        render();
        return !stale;
    };

    /** Sends an edit scoped to the precise gallery revision the owner saw. */
    const edit = (kind, fields, base = saved && coverComparison(saved), draft = null) => {
        if (writesHeld() || !matchesSaved(base)) return;
        const { revision, coverBase, coverVersion } = base;
        void recovery.send({ operation: crypto.randomUUID(), revision, kind,
            ...(cover ? { coverBase, coverVersion } : {}), ...fields, instance }, draft);
    };
    /** Retry only after a same-lifetime read, and only with this lifetime's exact retained attempt. */
    const retryPrevious = async () => {
        if (retry.hidden || retry.disabled) return;
        verifyingRetry = true;
        render();
        try {
            if (await refresh()) await recovery.retry(instance);
        } finally {
            verifyingRetry = false;
            render();
        }
    };
    /** Share receipt history independently of the exact tokens that can still need correction. */
    const decidePicker = base => ({
        ...pickerDecision(base), history: editRefusal || refusal.value?.text,
        failures: reopenRequired ? null : refusal.value?.failures
    });
    const settings = config ? photoSettings(root, request, refresh, config) : null;
    const recovery = photoRecovery(request, storageKey, (text) => {
        if (text !== undefined) picker.status(text);
        render(text);
    }, (result, attempt, historical) => {
        const submitted = JSON.parse(attempt.body);
        const sameLifetime = submitted.instance === instance;
        const selectionEdit = sameLifetime && ['add', 'cover-photo'].includes(submitted.kind);
        editRefusal = result.state === 'refused' && !selectionEdit ? refusalText(result.reason, attempt.draft) : '';
        if (selectionEdit && result.state === 'refused') refusal.set(refusedSelection(result, submitted, attempt.draft));
        if (selectionEdit && result.state === 'applied') refusal.set(null);
        const text = result.state === 'unknown' ? 'The previous save result is no longer retained. Its outcome is unknown.' :
            result.state === 'applied' ? 'Photo change saved.' : '';
        picker.status(result.state === 'applied' ? 'The earlier photo change was saved.' : text);
        if (sameLifetime) {
            if (!cover && selectionEdit && result.state === 'applied') picker.applied(attempt.draft);
            coverState?.outcome(result, attempt, historical);
            if (stage?.value && result.state === 'applied' && stage.value.key === attempt.draft?.key) stage.set(null);
            if (stage && result.state === 'refused' && attempt.draft?.stage && !stage.value)
                stage.set(attempt.draft.stage);
        }
        render(text);
        void refresh();
    }, {
        instance,
        tripGallery: !photoKind,
        refreshGallery: () => void refresh(),
        ownsView: () => root.isConnected,
        // A read accepted during prepare, or an unmounted editor, can invalidate even a successful permit.
        canDispatch: (edit, draft) => !reopenRequired && !stale && matchesSaved(edit) &&
            (!draft?.base || draft.base.profileRevision === saved.profileRevision),
        // A receipt for an earlier lifetime reports history without touching current controls or drafts.
        reportHistory: text => { history = text; render(); }
    });
    const drafts = storedPickerDraft(storageKey, instance, refusal.value?.draft, recovery.retained);
    const picker = photoPicker(root, request, (draft, selections, base) => {
        if (!cover) {
            edit('add', { selections }, base, draft);
            return;
        }
        stage.set({ key: crypto.randomUUID(), ...base, name: draft.items[0][1].name, selections });
        render('');
    }, add, () => stale || recovery.awaitingGallery ? refresh() : recovery.check(), decidePicker, markReplaced, drafts);

    add.addEventListener('click', () => {
        if (!root.isConnected || !canBrowse()) return;
        picker.open();
    });
    config?.addEventListener('click', () => settings?.open(saved));
    saveCover?.addEventListener('click', () => {
        const staged = stage.value;
        if (!staged || coverProblem()) return;
        edit('cover-photo', { selections: staged.selections }, staged,
            { key: staged.key, stage: staged, input: coverDraft?.read() });
    });
    /** URL and clear actions stay on the original comparison until deliberate review. */
    const replaceCover = (kind, fields) => {
        const base = coverState.base;
        if (writesHeld() || !matchesSaved(base)) return;
        edit(kind, fields, base, { key: stage?.value?.key, input: coverDraft?.read() });
    };
    useUrl?.addEventListener('click', () => {
        if (useUrl.disabled) return;
        const input = coverDraft?.read();
        if (!input || !/^https?:\/\//i.test(input.trim())) {
            render('Enter a supported HTTP or HTTPS cover image URL.');
            return;
        }
        replaceCover('cover-url', { url: input });
    });
    clear?.addEventListener('click', () => replaceCover('clear-cover', {}));
    check.addEventListener('click', () => {
        if (check.disabled) return;
        void recovery.check();
        void refresh();
    });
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
