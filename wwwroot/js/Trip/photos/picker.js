import { nearbyPicker } from './nearby.js';
import { button, element } from './http.js';
import { selectionProblem } from './refusal.js';

/** The ordered selection belongs to the entire dialog, not the current provider page. */
export const photoPicker = (root, request, onAdd, opener, onCheck, decide, onReplaced, refusal) => {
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
    let carriedDraft = refusal.value?.draft;
    let base;
    let message = '';
    let renderedFailures;

    /** Comparison and exact-token correction independently gate the deliberate save. */
    const blocked = failures => Array.from(selected.values()).some(item => selectionProblem(failures, item.token));

    /** Retain the current editable order, not a restored copy of the pre-edit submission. */
    const snapshot = () => ({ session, version: selectionVersion, items: Array.from(selected), base });

    /** Keep the affected rows in sync even when a refusal arrives after the owner edits the tray. */
    const render = (selectionChanged = false) => {
        const state = decide(base);
        if (!base && state.writable) {
            base = state.writable;
            if (dialog.open && refusal.value?.draft) refusal.keepDraft(snapshot());
        }
        const needsCorrection = blocked(state.failures);
        read('save').disabled = !selected.size || !state.writable || needsCorrection;
        read('review').hidden = !state.review;
        read('check').hidden = !state.check;
        if (state.check) read('check').textContent = state.check;
        const correction = needsCorrection ? 'Remove the marked selections, then browse again for fresh previews.' : '';
        read('save-status').textContent = [message, state.history, correction, state.notice].filter(Boolean).join(' ');
        if (selectionChanged || renderedFailures !== state.failures) renderSelection(state.failures);
        renderedFailures = state.failures;
    };

    /** Dropping a selection from the ordered list also updates its current-page switch. */
    const renderSelection = failures => {
        read('count').textContent = `(${selected.size})`;
        read('selected').replaceChildren(...Array.from(selected, ([key, item]) => {
            const row = element('li', null, 'mb-1');
            const problem = selectionProblem(failures, item.token);
            const remove = button('Remove', () => {
                change(key, item, false);
                const nextProblem = read('selected').querySelector('[data-picker-refused] button');
                (nextProblem ?? (problem || read('save').disabled ? read('all') : read('save'))).focus();
            });
            remove.setAttribute('aria-label', `Remove ${item.name}`);
            row.append(item.name, ' ', remove);
            if (problem) {
                row.dataset.pickerRefused = '';
                row.append(' ', element('span', problem, 'fw-semibold text-danger'));
            }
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
                render(true);
                read('save-status').append(' Select at most 30 photos.');
                return;
            }
            selected.set(key, item);
        } else if (!select) {
            selected.delete(key);
        }
        selectionVersion += 1;
        if (refusal.value?.draft) refusal.keepDraft(snapshot());
        render(true);
        if (isCover) dialog.querySelectorAll('input[data-key]').forEach(choice => { choice.checked = selected.has(choice.dataset.key); });
    };

    /** Provider previews are same-origin responses. The selection token comes from the same bytes. */
    const loadTile = async (item, tile, signal) => {
        try {
            const query = new URLSearchParams({ handle: item.handle, instance: root.dataset.instance });
            const response = await request(`picker-image?${query}`, { signal });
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
        } catch (error) {
            if (signal.aborted) return;
            if (error.status === 409) onReplaced();
            tile.append(element('p', 'Preview unavailable', 'small text-body-secondary'));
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

    /** Only a draft carried from review or recovered from a receipt keeps its comparison across opens. */
    const open = () => {
        // The recovered draft can come from a different page load, so a local counter is not enough.
        session = crypto.randomUUID();
        selectionVersion = 0;
        selected.clear();
        base = carriedDraft?.base ?? null;
        if (carriedDraft) {
            for (const [key, item] of carriedDraft.items) selected.set(key, item);
            carriedDraft = null;
        }
        if (decide(null).writable) message = '';
        render(true);
        if (isCover) {
            read('save').textContent = 'Use selected photo';
            read('review').textContent = 'Review current cover';
        }
        dialog.showModal();
        void browse({ page: 1, albums: false, name: 'All photos' }, false);
    };

    /** A version match is meaningful only in the same still-open dialog. */
    const matchesDraft = draft => Boolean(dialog.open && draft && draft.session === session && draft.version === selectionVersion);

    /** Retain a refused tray for correction, but never replace a newer open selection with the submitted tray. */
    const outcome = (result, attempt) => {
        const draft = attempt.draft;
        if (!draft) return;
        if (result.state === 'refused') {
            if (dialog.open) refusal.keepDraft(snapshot());
            else if (!session) {
                carriedDraft = { ...draft, base: draft.base ?? JSON.parse(attempt.body) };
                refusal.keepDraft(carriedDraft);
            }
        }
        if (result.state === 'applied') {
            carriedDraft = null;
            if (matchesDraft(draft)) dialog.close();
        }
    };

    large.addEventListener('close', () => previewOpener?.focus());
    dialog.addEventListener('close', () => {
        if (dialog.open) return;
        clearPage();
        nearby.reset();
        selected.clear();
        if (!carriedDraft && refusal.value?.draft) refusal.keepDraft(null);
        opener.focus();
    });
    read('all').addEventListener('click', () => browse({ page: 1, albums: false, name: 'All photos' }));
    read('albums').addEventListener('click', () => browse({ page: 1, albums: true, name: 'Albums' }));
    read('back').addEventListener('click', () => browse({ ...context, page: context.page - 1 }));
    read('next').addEventListener('click', () => browse({ ...context, page: context.page + 1 }));
    read('cancel').addEventListener('click', () => dialog.close());
    read('check').addEventListener('click', () => { if (dialog.open && decide(base).check) onCheck(); });
    read('review').addEventListener('click', () => {
        const { review } = decide(base);
        if (!dialog.open || !review) return;
        // Carry exactly the comparison the owner returned to review, not a later response on reopen.
        carriedDraft = { ...snapshot(), base: review };
        if (refusal.value?.draft) refusal.keepDraft(carriedDraft);
        dialog.close();
    });
    read('save').addEventListener('click', () => {
        const { writable, failures } = decide(base);
        if (!dialog.open || !selected.size || !writable || blocked(failures)) return;
        const draft = { ...snapshot(), base: writable };
        onAdd(draft, draft.items.map(([, item]) => item.token), writable);
    });

    /** Reports save or recovery status without discarding the selection. */
    const status = (text) => { message = text; };
    return { open, outcome, status, render, configureNearby: nearby.configure };
};
