import { button, element } from '../../../Trip/photos/http.js';

/** Photo previews are loaded only when requested. Object URLs are released when the detail is replaced. */
export const timelinePhotoPreview = (host, request, reference, label, ready) => {
    const load = button('Load photo preview', async () => {
        load.disabled = true;
        let url;
        try {
            const response = await request('preview', { reference });
            if (!load.isConnected) return;
            url = URL.createObjectURL(await response.blob());
            if (!load.isConnected) { URL.revokeObjectURL(url); return; }
            const image = element('img', '', 'img-fluid rounded d-block my-2 timeline-photo-preview');
            image.alt = label;
            image.width = 320;
            image.addEventListener('load', () => URL.revokeObjectURL(url), { once: true });
            image.addEventListener('error', () => URL.revokeObjectURL(url), { once: true });
            image.src = url;
            load.replaceWith(image);
            ready?.(response.headers.get('X-Wayfarer-Photo-Selection'));
        } catch {
            if (url) URL.revokeObjectURL(url);
            load.disabled = false;
            load.textContent = 'Preview unavailable. Retry';
        }
    });
    host.append(load);
};

/** Display a saved event in its recorded zone alongside its exact authoritative UTC instant. */
export const stopText = stop => {
    const instant = new Date(stop.instant);
    let local;
    try {
        local = new Intl.DateTimeFormat(document.documentElement.lang, {
            dateStyle: 'medium', timeStyle: 'medium', timeZone: stop.zone
        }).format(instant);
    } catch { local = instant.toLocaleString('en', { timeZone: 'UTC' }) + ' UTC'; }
    return `Record ${stop.id ?? stop.location} · ${local} (${stop.zone})`;
};

/** The first explicit decision confirms the exact indexed values. The second saves the public choice. */
export const indexedConsent = (host, facts, submit, cancel) => {
    host.append(element('h5', 'Verify the Immich-indexed point and time'),
        element('p', `Point ${facts.latitude}, ${facts.longitude} · Time ${facts.instant} · Indexed zone ${facts.zone}`),
        element('p', 'Immich’s indexed time may come from file dates. Confirm only if you know where and when the photo was taken and both values match. Correct photo metadata in Immich. If unsure, keep the photo private.'));
    const check = document.createElement('input');
    check.type = 'checkbox';
    const label = element('label', '', 'd-flex gap-2 align-items-start mb-2');
    label.append(check, 'I know where and when this photo was taken and both indexed values match.');
    const share = button('Show on public Timeline', () => submit(true), 'btn btn-primary btn-sm');
    share.disabled = true;
    check.addEventListener('change', () => { share.disabled = !check.checked; });
    host.append(label, share, ' ', button('Keep private', cancel));
};

/** Private Added details use a separate live visibility check, never the saved share flag alone. */
export const addedTimelinePhotos = (host, uses, request, review) => {
    host.append(element('h5', 'Added'));
    if (!uses.length) host.append(element('p', 'No photos added.', 'small'));
    for (const use of uses) {
        const card = element('div', '', 'border rounded p-2 mb-2');
        const status = element('p', 'Last checked visitor visibility — Not checked', 'small mb-1');
        const check = button('Check visitor visibility', async () => {
            try {
                const result = await (await request('visibility', { reference: use.handle })).json();
                const labels = { visible: 'Visible', 'owner-only': 'Owner only', 'timeline-withheld': 'Withheld by Timeline rules',
                    'folder-ineligible': 'Withheld by folder rules', 'preview-changed': 'Preview or indexed facts changed',
                    'media-unavailable': 'Media unavailable' };
                status.textContent = 'Last checked visitor visibility — ' + (labels[result.state] ?? 'Unavailable');
                if (result.url) {
                    const link = element('a', 'Open visitor image', 'ms-2');
                    link.href = result.url;
                    link.target = '_blank';
                    link.rel = 'noopener';
                    status.append(link);
                }
            } catch { status.textContent = 'Last checked visitor visibility — Unavailable'; }
        });
        card.append(element('strong', use.label),
            element('p', 'Saved choice — ' + (use.shared ? 'Show on public Timeline' : 'Owner only'), 'small mb-1'),
            status, check, ' ',
            button(use.shared ? 'Unshare' : 'Review sharing', () => review(use.shared ? 'unshare' : 'share', use.handle)), ' ',
            button('Remove photo', () => review('remove', use.handle)));
        if (use.preview) timelinePhotoPreview(card, request, use.preview, use.label);
        host.append(card);
    }
};

/** Shows all qualifying stops, even when opened from just one map marker or record. */
export const suggestedTimelinePhotos = (host, photos, id, request, review) => {
    host.replaceChildren(element('h5', 'Suggested'), element('p', 'Immich’s indexed time and position', 'small'));
    const matches = photos.filter(photo => photo.matches.some(stop => stop.location === id));
    if (!matches.length) host.append(element('p', 'No matching photos in the checked results.', 'small'));
    for (const photo of matches) {
        const card = element('div', '', 'border rounded p-2 mb-2');
        card.append(element('strong', photo.label), element('p',
            `${photo.facts.instant} · ${photo.facts.zone} · ${photo.facts.latitude}, ${photo.facts.longitude}`, 'small mb-1'));
        const actions = element('div');
        const draw = selection => {
            actions.replaceChildren();
            for (const stop of photo.matches) {
                const row = element('div', '', 'd-flex align-items-center gap-2 my-1 flex-wrap');
                row.append(element('span', `${stopText(stop)} · ${Math.round(stop.metres)} m`));
                if (stop.added) row.append(element('span', 'Added', 'badge text-bg-secondary'));
                else if (stop.dismissed) row.append(button('Undo dismissal', () => review('undo-dismiss', photo.handle, stop)));
                else {
                    if (selection) row.append(button(photo.attachedAt ? 'Review move here' : 'Choose this stop',
                        () => review('choose', selection, stop)));
                    row.append(button('Dismiss for this stop', () => review('dismiss', photo.handle, stop)));
                }
                actions.append(row);
            }
        };
        draw(null);
        timelinePhotoPreview(card, request, photo.handle, photo.label, draw);
        card.append(actions);
        host.append(card);
    }
};
