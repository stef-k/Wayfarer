import { button, element } from '../../../Trip/photos/http.js';
import { createTimelinePhotoRecovery } from './photo-recovery.js';
import { createTimelinePhotoDay } from './photo-day.js';
import { addedTimelinePhotos, indexedConsent, stopText, suggestedTimelinePhotos, timelinePhotoPreview } from './photo-detail.js';

/** Shared private Web owner for the calendar map, Records and all-history map. */
export const createTimelinePhotos = (dayHost, noticeHost) => {
    const documentOwner = document.getElementById('browser-antiforgery');
    const subject = documentOwner?.dataset.subjectId;
    if (!subject || !noticeHost) return { open() {}, sync() {}, clear() {} };
    const request = async (route, { body, reference, signal } = {}) => {
        const headers = {};
        if (body !== undefined) {
            headers['Content-Type'] = 'application/json';
            headers.RequestVerificationToken = documentOwner.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
        }
        if (reference) headers['X-Wayfarer-Photo-Reference'] = reference;
        const response = await fetch('/timeline-photos/owner/' + route, {
            body, headers, signal, method: body === undefined ? 'GET' : 'POST',
            cache: 'no-store', credentials: 'same-origin', redirect: 'error'
        });
        if (!response.ok) throw new Error('Photo request unavailable');
        return response;
    };
    const report = element('p', '', 'small mb-1');
    report.setAttribute('role', 'status');
    const check = button('Check original photo save', () => recovery.check());
    check.hidden = true;
    noticeHost.append(report, check);
    let detail;
    let lastNotice = '';
    const day = createTimelinePhotoDay(dayHost, request, () => redrawSuggestions());
    const recovery = createTimelinePhotoRecovery(request, sessionStorage, `timeline-photo:1:${subject}`, value => {
        noticeHost.hidden = false;
        report.textContent = value;
        lastNotice = value;
        if (detail?.status) detail.status.textContent = value;
        check.hidden = !value.startsWith('Save unconfirmed');
    }, (outcome, submitted) => {
        if (detail === submitted?.detail && detail.draft === submitted.draft && submitted.draft.isConnected) {
            const refresh = open(detail.host, detail.id, outcome);
            refresh.catch(() => {});
        }
        day.refresh?.().catch(() => {});
    });
    recovery.check();

    const redrawSuggestions = () => {
        if (!detail?.suggested?.isConnected) return;
        if (!day.photos.length) { detail.suggested.replaceChildren(); return; }
        suggestedTimelinePhotos(detail.suggested, day.photos, detail.id, request, (kind, handle, stop) =>
            review(detail, kind, handle, stop.location, stop.version));
    };
    const review = async (current, kind, handle, location = current.id, version = current.stop.version) => {
        const draft = element('div', '', 'border rounded p-2 my-2');
        current.draft = draft;
        current.editor.replaceChildren(draft);
        draft.append(element('p', 'Checking photo and record…', 'small'));
        try {
            const state = await (await request('review', { body: JSON.stringify({ location, version, kind, handle }) })).json();
            if (!draft.isConnected) return;
            draft.replaceChildren();
            const cancel = () => draft.remove();
            const save = consent => recovery.send(state.review, consent, { detail: current, draft });
            const text = {
                add: 'Add this photo to the chosen stop? It will be owner only.',
                move: `Move from ${state.source ? stopText(state.source) : 'the previous stop'}? This retires its previous link and starts owner only.`,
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
        } catch {
            if (draft.isConnected) draft.replaceChildren(element('p',
                'The photo or record could not be verified. For sharing, check the exact indexed GPS, time and time zone in Immich. Reopen or keep the photo private.'));
        }
    };

    const manual = async (current, container, page) => {
        container.replaceChildren(element('p', 'Loading owned Immich photos…'));
        try {
            const data = await (await request(`catalog?page=${page}`)).json();
            if (!container.isConnected) return;
            container.replaceChildren(element('h5', 'Owned Immich photos'));
            for (const photo of data.items) {
                const row = element('div', '', 'mb-2');
                row.append(element('strong', photo.label), ' ');
                timelinePhotoPreview(row, request, photo.handle, photo.label, selection => {
                    if (selection) row.append(button('Review placement', () => review(current, 'choose', selection)));
                });
                container.append(row);
            }
            if (!data.items.length) container.append(element('p', 'No photos on this page.'));
            if (page > 1) container.append(button('Previous photos', () => manual(current, container, page - 1)), ' ');
            if (data.more) container.append(button('Next photos', () => manual(current, container, page + 1)), ' ');
            container.append(button('Close picker', () => container.replaceChildren()));
        } catch { container.replaceChildren(element('p', 'Immich photos unavailable. Try opening the picker again.')); }
    };

    const open = async (host, id, outcome) => {
        const current = { host, id };
        detail = current;
        host.replaceChildren();
        try {
            const result = await (await request(`stop/${id}`)).json();
            if (detail !== current || !host.isConnected || (!result.connected && !result.added.length)) return;
            current.stop = result.stop;
            current.editor = element('div');
            current.status = element('p', lastNotice, 'small mt-2');
            current.status.setAttribute('role', 'status');
            current.suggested = element('div');
            const picker = element('div', '', 'my-2');
            if (result.connected) host.append(button('Add Immich photo', () => manual(current, picker, 1)));
            if (!dayHost && result.stop.recordedDate) {
                const [year, month, day] = result.stop.recordedDate.split('-');
                const link = element('a', 'Open day', 'btn btn-link btn-sm');
                link.href = '/User/Timeline/Chronological?' + new URLSearchParams({ dateType: 'day', year, month, day, timeBasis: 'capture' });
                host.append(link);
            }
            host.append(picker, current.suggested);
            addedTimelinePhotos(host, result.added, request, (kind, handle) => review(current, kind, handle));
            if (outcome?.state === 'applied' && outcome.kind === 'add' && outcome.location === id) {
                // Receipt asset identity is historical. Find the exact current use before offering Undo add.
                const placement = await (await request('placement', { reference: outcome.asset })).json();
                if (detail === current && placement.location?.id === id && placement.handle)
                    host.append(button('Undo add', () => review(current, 'undo-add', placement.handle)));
            }
            host.append(current.editor, current.status);
            redrawSuggestions();
        } catch { if (detail === current && host.isConnected) host.append(element('p', 'Photos unavailable.', 'small')); }
    };
    return { open, sync: day.sync, clear() { detail = null; day.sync(null); } };
};
