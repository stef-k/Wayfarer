import { nearbyPicker } from './nearby.js';
import { button, element } from './http.js';

/** The ordered selection belongs to the entire dialog, not the current provider page. */
export const photoPicker = (root, request, onAdd, opener, onCheck, writableBase) => {
    const dialog = root.querySelector('[data-photo-picker]');
    const large = root.querySelector('[data-photo-picker-preview]');
    for (const modal of [dialog, large]) {
        const heading = modal.querySelector('h3');
        heading.id = `photo-dialog-${crypto.randomUUID()}`;
        modal.setAttribute('aria-labelledby', heading.id);
    }
    const read = (part) => dialog.querySelector(`[data-picker-${part}]`);
    const selected = new Map();
    const isCover = root.dataset.photoKind?.endsWith('-cover');
    const urls = new Set();
    let previewOpener;
    let pending;
    let context;
    let selectionVersion = 0;
    let session;
    let refusedDraft = null;
    let held = false;
    let refreshRequired = false;
    let reviewRequired = false;

    /** The same comparison authorizes the button and supplies the revision on submit. */
    const saveBase = () => selected.size && !reviewRequired ? writableBase() : null;

    /** Browsing and selection do not authorize a save while recovery or freshness is unresolved. */
    const renderSaveControls = () => {
        read('save').disabled = !saveBase();
        read('review').hidden = !reviewRequired;
        read('review').disabled = held;
        read('check').hidden = !held;
        read('check').textContent = refreshRequired ? 'Refresh gallery' : 'Check original save';
    };

    /** Dropping a selection from the ordered list also updates its current-page switch. */
    const renderSelection = () => {
        read('count').textContent = `(${selected.size})`;
        renderSaveControls();
        read('selected').replaceChildren(...Array.from(selected, ([key, item]) => {
            const row = element('li', null, 'mb-1');
            row.append(item.name, ' ', button('Remove', () => {
                change(key, item, false);
                read('save').focus();
            }));
            return row;
        }));
        read('grid').querySelectorAll('input[data-key]').forEach((input) => {
            input.checked = selected.has(input.dataset.key);
        });
    };

    /** Map insertion order is the owner's explicit selection order. */
    const change = (key, item, select) => {
        if (select && !selected.has(key)) {
            if (isCover) selected.clear();
            if (selected.size === 30) {
                read('save-status').textContent = 'Select at most 30 photos.';
            } else {
                selected.set(key, item);
            }
        } else if (!select) {
            selected.delete(key);
        }
        selectionVersion += 1;
        renderSelection();
        if (isCover) dialog.querySelectorAll('input[data-key]').forEach(choice => { choice.checked = selected.has(choice.dataset.key); });
    };

    /** Provider previews are same-origin responses. The selection token comes from the same bytes. */
    const loadTile = async (item, tile, signal) => {
        try {
            const response = await request(`picker-image?${new URLSearchParams({ handle: item.handle })}`, { signal });
            const token = response.headers.get('X-Wayfarer-Photo-Selection');
            const blob = await response.blob();
            if (!token || signal.aborted) return;
            const source = URL.createObjectURL(blob);
            urls.add(source);
            const image = element('img');
            image.src = source;
            image.alt = '';
            const preview = button('Preview', () => {
                previewOpener = preview;
                large.querySelector('[data-picker-preview-title]').textContent = item.name;
                large.querySelector('[data-picker-preview-image]').src = source;
                large.showModal();
            });
            preview.setAttribute('aria-label', `Preview ${item.name}`);
            const choice = element('input');
            choice.type = 'checkbox';
            choice.dataset.key = item.key;
            choice.checked = selected.has(item.key);
            choice.addEventListener('change', () => change(item.key, { name: item.name, token }, choice.checked));
            const label = element('label', null, 'd-flex gap-2 align-items-start');
            label.append(choice, item.name);
            tile.replaceChildren(image, label, preview);
        } catch {
            if (!signal.aborted) tile.append(element('p', 'Preview unavailable', 'small text-body-secondary'));
        }
    };

    /** Browser object URLs are scoped to one visible page. Selected items need only protected tokens. */
    const clearPage = () => {
        pending?.abort();
        for (const url of urls) URL.revokeObjectURL(url);
        urls.clear();
        read('grid').replaceChildren();
    };

    /** Switching albums or pages never resets the ordered selection. */
    const browse = async (next, focus = true) => {
        nearby.leave();
        clearPage();
        context = next;
        const controller = new AbortController();
        pending = controller;
        read('context').textContent = context.name;
        if (focus) read('context').focus();
        read('status').textContent = 'Loading…';
        read('back').disabled = true;
        read('next').disabled = true;
        const parameters = new URLSearchParams({ page: context.page, albums: context.albums });
        if (context.album) parameters.set('album', context.album);
        try {
            const result = await (await request(`picker?${parameters}`, { signal: controller.signal })).json();
            if (controller.signal.aborted) return;
            read('status').textContent = result.items.length ? `Page ${context.page}` : `No available entries on page ${context.page}.`;
            read('back').disabled = context.page <= 1;
            read('next').disabled = !result.more;
            for (const item of result.items) {
                const tile = element('div', null, 'trip-photo-tile border rounded p-2');
                read('grid').append(tile);
                if (context.albums) {
                    tile.append(button(item.name, () => browse({ page: 1, albums: false, album: item.handle, name: item.name })));
                } else {
                    tile.append(element('p', item.name, 'small mb-1'));
                    void loadTile(item, tile, controller.signal);
                }
            }
        } catch {
            if (!controller.signal.aborted) read('status').textContent = 'The Immich catalog could not be loaded.';
        }
    };

    /** Nearby results use the same checked preview and ordered selection as manual browsing. */
    const nearby = nearbyPicker(dialog, request, (items, message) => {
        clearPage();
        pending = new AbortController();
        read('context').textContent = 'Nearby';
        read('status').textContent = message;
        read('back').disabled = true;
        read('next').disabled = true;
        for (const item of items) {
            const tile = element('div', item.name, 'trip-photo-tile border rounded p-2');
            read('grid').append(tile);
            void loadTile(item, tile, pending.signal);
        }
    }, () => void browse({ page: 1, albums: false, name: 'All photos' }, false));

    /** Opening or canceling starts a fresh session, except an explicitly refused draft recovered after reload. */
    const open = () => {
        // The recovered draft can come from a different page load, so a local counter is not enough.
        session = crypto.randomUUID();
        selectionVersion = 0;
        selected.clear();
        if (refusedDraft) {
            for (const [key, item] of refusedDraft.items) selected.set(key, item);
            refusedDraft = null;
        }
        if (!held) read('save-status').textContent = '';
        reviewRequired = false;
        renderSelection();
        if (isCover) read('save').textContent = 'Use selected photo';
        dialog.showModal();
        void browse({ page: 1, albums: false, name: 'All photos' }, false);
    };

    /** A late result must not close a newer picker or destroy selections edited while the save was in flight. */
    const outcome = (result, attempt) => {
        const draft = attempt.draft;
        if (!draft) return;
        if (!dialog.open) {
            if (result.state === 'refused' && !session) refusedDraft = draft;
            return;
        }
        if (draft.session !== session) return;
        const newerSelection = draft.version !== selectionVersion;
        if (result.state === 'applied' && !newerSelection) {
            dialog.close();
        } else if (result.reason === 'gallery-changed' || result.state === 'applied') {
            reviewRequired = true;
            read('save-status').textContent = 'Review the current gallery before saving this selection. Your selection can be kept.';
            renderSaveControls();
        } else if (!newerSelection) {
            read('save-status').textContent = 'Nothing was added. Keep or correct your selections and try again.';
        }
    };

    large.addEventListener('close', () => previewOpener?.focus());
    dialog.addEventListener('close', () => {
        clearPage();
        nearby.reset();
        selected.clear();
        opener.focus();
    });
    read('all').addEventListener('click', () => browse({ page: 1, albums: false, name: 'All photos' }));
    read('albums').addEventListener('click', () => browse({ page: 1, albums: true, name: 'Albums' }));
    read('back').addEventListener('click', () => browse({ ...context, page: context.page - 1 }));
    read('next').addEventListener('click', () => browse({ ...context, page: context.page + 1 }));
    read('cancel').addEventListener('click', () => dialog.close());
    read('check').addEventListener('click', onCheck);
    read('review').addEventListener('click', () => {
        if (!dialog.open || held || !reviewRequired) return;
        // Return to the visible current gallery while carrying the selection into a deliberate reopen.
        refusedDraft = { items: Array.from(selected) };
        dialog.close();
    });
    read('save').addEventListener('click', () => {
        const base = saveBase();
        if (!dialog.open || !base) return;
        const draft = { session, version: selectionVersion, items: Array.from(selected) };
        onAdd(draft, draft.items.map(([, item]) => item.token), base);
    });

    /** Reports save or recovery status without discarding the selection. */
    const status = (message) => {
        read('save-status').textContent = message;
    };

    /** Updates the freshness fence without overwriting the selection or its status. */
    const hold = (value, needsRefresh) => {
        held = value;
        refreshRequired = needsRefresh;
        renderSaveControls();
    };
    return { open, outcome, status, hold, configureNearby: nearby.configure };
};
