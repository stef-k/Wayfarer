import { button, element } from '../../../Trip/photos/http.js';
import { indexedConsent, stopText, timelinePhotoPreview } from './photo-detail.js';

/** Only a Move has a source stop. Format the stops required by the returned action. */
const confirmationCopy = state => {
    switch (state.kind) {
        case 'add': {
            const target = state.target ? stopText(state.target) : 'the chosen stop';
            return ['Add photo here', `Add this photo to ${target}? It will be owner only.`];
        }
        case 'move':
            return ['Move photo here',
                `Move from ${stopText(state.source)} to ${stopText(state.target)}? This retires its previous link and starts owner only.`];
        case 'replace':
            return ['Replace privately',
                `Replace the preview at ${stopText(state.target)}? This keeps the photo here, retires its previous public link, and starts owner only.`];
        case 'dismiss':
            return ['Dismiss suggestion', 'Dismiss this photo for this stop only?'];
        case 'undo-dismiss':
            return ['Restore suggestion', 'Show this suggestion for this stop again?'];
        case 'remove':
            return ['Remove attached photo', 'Remove this attachment and dismiss this suggestion? The Immich original is unchanged.'];
        case 'undo-add':
            return ['Undo addition', 'Undo this addition? The Immich original is unchanged.'];
        case 'unshare':
            return ['Unshare photo', 'Retire the public image link and keep the photo attached privately?'];
        default:
            throw new Error('Unrecognized Timeline photo review action.');
    }
};

/** Shows the exact saved target and explicit choice without replacing unrelated Location detail. */
export const reviewTimelinePhoto = async (request, recovery, current, isCurrent, kind, handle,
    location = current.id, version = current.stop.version) => {
    const trigger = document.activeElement;
    const draft = element('div', '', 'border rounded p-2 my-2');
    draft.tabIndex = -1;
    current.draft = draft;
    const ownsDraft = () => isCurrent() && current.draft === draft && draft.isConnected;
    current.editor.replaceChildren(draft);
    draft.append(element('p', 'Checking photo and record…', 'small'));
    try {
        const state = await (await request('review', { body: JSON.stringify({ location, version, kind, handle }) })).json();
        if (!ownsDraft()) return;
        draft.replaceChildren();
        const cancel = () => {
            if (!ownsDraft()) return;
            draft.remove();
            trigger?.focus();
        };
        const save = consent => {
            if (ownsDraft()) return recovery.send(state.review, consent, { detail: current, draft, location });
        };
        if (state.kind === 'share') indexedConsent(draft, state.facts, save, cancel);
        else {
            const [label, text] = confirmationCopy(state);
            draft.append(element('p', text), button(label, () => save(false), 'btn btn-primary btn-sm'),
                ' ', button('Cancel', cancel));
        }
        draft.focus();
    } catch {
        if (ownsDraft()) draft.replaceChildren(element('p',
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
