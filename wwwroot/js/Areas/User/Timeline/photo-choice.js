import { button, element } from '../../../Trip/photos/http.js';
import { indexedConsent, stopText, timelinePhotoPreview } from './photo-detail.js';

/** Shows the exact saved target and explicit choice without replacing unrelated Location detail. */
export const reviewTimelinePhoto = async (request, recovery, current, kind, handle,
    location = current.id, version = current.stop.version) => {
    const trigger = document.activeElement;
    const draft = element('div', '', 'border rounded p-2 my-2');
    draft.tabIndex = -1;
    current.draft = draft;
    current.editor.replaceChildren(draft);
    draft.append(element('p', 'Checking photo and record…', 'small'));
    try {
        const state = await (await request('review', { body: JSON.stringify({ location, version, kind, handle }) })).json();
        if (!draft.isConnected) return;
        draft.replaceChildren();
        const cancel = () => { draft.remove(); trigger?.focus(); };
        const save = consent => recovery.send(state.review, consent, { detail: current, draft });
        const text = {
            add: `Add this photo to ${state.target ? stopText(state.target) : 'the chosen stop'}? It will be owner only.`,
            move: `Move from ${stopText(state.source)} to ${stopText(state.target)}? This retires its previous link and starts owner only.`,
            dismiss: 'Dismiss this photo for this stop only?',
            'undo-dismiss': 'Show this suggestion for this stop again?',
            remove: 'Remove this attachment and dismiss this suggestion? The Immich original is unchanged.',
            'undo-add': 'Undo this addition? The Immich original is unchanged.',
            unshare: 'Retire the public image link and keep the photo attached privately?'
        };
        if (state.kind === 'share') indexedConsent(draft, state.facts, save, cancel);
        else {
            const labels = { add: 'Add photo here', move: 'Move photo here', dismiss: 'Dismiss suggestion',
                'undo-dismiss': 'Restore suggestion', remove: 'Remove attached photo', 'undo-add': 'Undo addition', unshare: 'Unshare photo' };
            draft.append(element('p', text[state.kind]), button(labels[state.kind], () => save(false), 'btn btn-primary btn-sm'),
                ' ', button('Cancel', cancel));
        }
        draft.focus();
    } catch {
        if (draft.isConnected) draft.replaceChildren(element('p',
            'The photo or record could not be verified. For sharing, check the exact indexed GPS, time and time zone in Immich. Reopen or keep the photo private.'));
    }
};

/** Pages manually selectable owned photos without applying the matching thresholds. */
export const manualTimelinePhotos = async (request, choose, container, page) => {
    container.replaceChildren(element('p', 'Loading owned Immich photos…'));
    try {
        const data = await (await request(`catalog?page=${page}`)).json();
        if (!container.isConnected) return;
        container.replaceChildren(element('h5', 'Owned Immich photos'));
        for (const photo of data.items) {
            const row = element('div', '', 'mb-2');
            row.append(element('strong', photo.label), ' ');
            timelinePhotoPreview(row, request, photo.handle, photo.label, selection => {
                if (selection) row.append(button('Review placement', () => choose(selection)));
            });
            container.append(row);
        }
        if (!data.items.length) container.append(element('p', 'No photos on this page.'));
        if (page > 1) container.append(button('Previous photos', () => manualTimelinePhotos(request, choose, container, page - 1)), ' ');
        if (data.more) container.append(button('Next photos', () => manualTimelinePhotos(request, choose, container, page + 1)), ' ');
        container.append(button('Close picker', () => container.replaceChildren()));
    } catch { container.replaceChildren(element('p', 'Immich photos unavailable. Try opening the picker again.')); }
};
