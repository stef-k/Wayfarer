import { button, element } from '../../../Trip/photos/http.js';
import { createTimelinePhotoRecovery } from './photo-recovery.js';
import { createTimelinePhotoDay } from './photo-day.js';
import { addedTimelinePhotos, suggestedTimelinePhotos } from './photo-detail.js';
import { manualTimelinePhotos, reviewTimelinePhoto } from './photo-choice.js';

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
    // The open Location can support legacy proofs that never contained an asset reference.
    const check = button('Check original photo save', () => recovery.check(detail?.id));
    check.hidden = true;
    noticeHost.append(report, check);
    let detail;
    let lastNotice = '';
    const day = createTimelinePhotoDay(dayHost, request, () => redrawSuggestions());
    const recovery = createTimelinePhotoRecovery(request, sessionStorage, `timeline-photo:1:${subject}`, (value, canCheck) => {
        noticeHost.hidden = false;
        report.textContent = value;
        lastNotice = value;
        if (detail?.status) detail.status.textContent = value;
        check.hidden = !canCheck;
    }, (outcome, submitted) => {
        if (detail && detail === submitted?.detail && detail.draft === submitted.draft && submitted.draft.isConnected) {
            const refresh = open(detail.host, detail.id, outcome);
            refresh.catch(() => {});
        }
        day.refresh?.().catch(() => {});
    });
    recovery.check();

    /** Detached or superseded Location controls cannot start or confirm a review. */
    const review = (current, ...args) => {
        const isCurrent = () => detail === current && current.host.isConnected;
        if (isCurrent() && !recovery.blocked()) return reviewTimelinePhoto(request, recovery, current, isCurrent, ...args);
    };
    const redrawSuggestions = () => {
        const current = detail;
        if (!current?.suggested?.isConnected) return;
        if (!day.photos.length) { current.suggested.replaceChildren(); return; }
        suggestedTimelinePhotos(current.suggested, day.photos, current.id, request, (kind, handle, stop) =>
            review(current, kind, handle, stop.location, stop.version));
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
            if (result.connected) host.append(button('Add Immich photo', () =>
                manualTimelinePhotos(request, selection => review(current, 'choose', selection), picker, 1)));
            if (!dayHost) {
                const [year, month, day] = (result.stop.recordedDate || result.stop.instant.slice(0, 10)).split('-');
                const link = element('a', 'Open day', 'btn btn-link btn-sm');
                link.href = '/User/Timeline/Chronological?' + new URLSearchParams({ viewType: 'day', year, month, day,
                    timeBasis: result.stop.recordedDate ? 'capture' : 'viewer', viewerZone: 'Etc/UTC' });
                host.append(link);
            }
            host.append(picker, current.suggested);
            addedTimelinePhotos(host, result.added, request, (kind, handle) => review(current, kind, handle));
            if (outcome?.state === 'applied' && outcome.kind === 'add') {
                // Receipt asset identity is historical. Find the exact current use before offering Undo add.
                const placement = await (await request('placement', { reference: outcome.asset })).json();
                if (detail !== current || !host.isConnected) return;
                if (placement.location?.id === outcome.location && placement.handle &&
                    placement.revision === outcome.savedUse)
                    host.append(button('Undo add', () => review(current, 'undo-add', placement.handle,
                        placement.location.id, placement.location.version)));
            }
            host.append(current.editor, current.status);
            redrawSuggestions();
        } catch { if (detail === current && host.isConnected) host.append(element('p', 'Photos unavailable.', 'small')); }
    };
    return { open, sync: day.sync, clear() { detail = null; day.sync(null); } };
};
