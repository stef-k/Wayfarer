import { action, checkbox, facts, interval, node, preview, read, recovery, request, reviewFailure } from './owner.js';

const root = document.querySelector('#visit-photos');

if (root) {
    const at = root.dataset.visit;
    const get = selector => root.querySelector(selector);
    const status = get('[data-journal-current]');
    const dialog = get('[data-journal-dialog]');
    const added = get('[data-added]');
    const suggested = get('[data-suggested]');
    const manual = get('[data-manual]');
    let detail;
    let matchingDirty = false;
    let generation = 0;
    let dialogVersion = 0;
    let detailRead = 0;
    /** A Visit panel can unblock only a legacy proof with no exact asset to look up. */
    const { save, blocked } = recovery(root, 'placement', async result => {
        const panel = reload().catch(() => false);
        const placement = result.asset ? await currentPlacement(result.asset) : null;
        const panelFresh = await panel;
        const panelNotice = panelFresh
            ? !result.asset && result.state === 'unknown' ? 'Current Visit checked.' : ''
            : 'Current Visit photo settings unavailable.';
        return { fresh: result.asset ? !!placement : panelFresh,
            text: [placement ?? 'Current placement unavailable.', panelNotice].filter(Boolean).join(' ') };
    });

    /** The asset may now be attached to a different Visit, or to none. */
    async function currentPlacement(asset) {
        try {
            const current = await read('placement', { reference: asset });
            if (current?.state === 'attached' && current.visit?.id && typeof current.included === 'boolean')
                return `Now at ${interval(current.visit)}. ${current.included ? 'Included' : 'Private'}.`;
            if (current?.state === 'not-attached') return 'Not attached.';
        } catch { /* The placement itself could not be read. */ }
        return null;
    }
    const fail = async task => {
        try { await task(); } catch (error) { status.textContent = reviewFailure(error, 'Unavailable or changed. Reload the current Visit photo state and try a fresh review.'); }
    };
    const close = () => { dialogVersion++; dialog.close(); };
    dialog.addEventListener('cancel', event => { event.preventDefault(); close(); });
    const show = (...content) => {
        dialog.replaceChildren(...content, action('Cancel', close));
        if (!dialog.open) dialog.showModal();
    };

    /** A dismissed or superseded read no longer owns the dialog, focus, or feedback. */
    const showReviewed = async build => {
        const version = ++dialogVersion;
        const isCurrent = () => dialogVersion === version;
        try {
            const content = await build(isCurrent);
            if (isCurrent()) show(...content);
        } catch (error) {
            if (isCurrent()) throw error;
        }
    };
    const review = (visit, kind, handle) => read('review', { body: JSON.stringify({ visit: visit.id, version: visit.version, kind, handle }) });

    // A provider preview is passive. Only a separate confirmation dispatches an exact choice.
    const decide = (visit, item, kind, onSaved = () => {}) => !blocked() && showReviewed(async isCurrent => {
        const result = await review(visit, kind, item.handle);
        if (!isCurrent()) return [];
        const confirm = result.kind === 'share' ? checkbox('I confirm this photo was taken at the indexed point and exact time shown') : null;
        const content = [node('h3', {
            add: 'Add privately', replace: 'Replace saved photo privately', move: 'Move here', share: 'Include in journal photos',
            dismiss: 'Dismiss suggestion', 'undo-dismiss': 'Undo dismissal', 'undo-add': 'Undo add',
            unshare: 'Unshare and retire the public URL', 'keep-private': 'Keep private', remove: 'Remove from Visit',
            'delay-on': 'Show before the delay ends', 'area-on': 'Show despite a Hidden Area',
            'delay-off': 'Withdraw delay exception', 'area-off': 'Withdraw Hidden Area exception'
        }[result.kind], 'h5'), node('p', interval(result.target))];
        if (result.source) content.push(node('p', `Currently at ${interval(result.source)}. Moving retires the old URL and starts private with both exceptions off.`));
        if (result.kind === 'replace') content.push(node('p', 'Replacing this photo retires its previous public link and clears both privacy exceptions.'));
        if (result.preview && !item.image) content.push((await preview(result.preview)).image);
        if (item.image) content.push(item.image);
        if (result.kind === 'share' || result.kind === 'delay-on' || result.kind === 'area-on') content.push(facts(result.facts));
        if (confirm) content.push(confirm.label);
        const rules = result.restrictions;
        if (result.kind === 'delay-on') content.push(node('p', `Normal release is ${rules.releaseUtc} UTC. This will waive only the delay for this photo.`));
        if (result.kind === 'area-on') content.push(node('p',
            `Inside a Hidden Area: ${areaLabel(rules.areas)}. This will waive only the area restriction for this photo.`));
        const button = action(confirm ? 'Include this photo' : result.kind === 'move' ? 'Move here privately' : 'Confirm', () => void fail(async () => {
            if (!isCurrent() || blocked() || (confirm && !confirm.input.checked)) return;
            button.disabled = true;
            const receipt = await save([result.review], null, !!confirm);
            const ownsDialog = isCurrent();
            if (ownsDialog) close();
            const closedVersion = dialogVersion;
            await reload();
            if (ownsDialog && dialogVersion === closedVersion && receipt?.state === 'applied') onSaved(result.kind);
        }), 'primary');
        if (confirm) {
            button.disabled = true;
            confirm.input.addEventListener('change', () => { button.disabled = !confirm.input.checked; });
        }
        return [...content, button];
    });

    // An expired or superseded selection can be previewed again, but cannot apply a stale placement.
    const select = (visit, item, onSaved) => showReviewed(async isCurrent => {
        const selected = await preview(item.handle);
        return [node('h3', item.label, 'h5'), node('p', interval(visit)), selected.image,
            action('Review placement', () => {
                if (isCurrent()) void fail(() => decide(visit, { handle: selected.selection, image: selected.image }, 'choose', onSaved));
            }, 'primary')];
    });

    const areaLabel = areas => [areas.visitInside && 'saved Visit pin', areas.photoInside && 'photo point'].filter(Boolean).join(' and ');

    // Saved inclusion and last verified visibility are different. Offline removal/withdrawal stays available.
    const showStatus = async (use, target, buttons) => {
        const result = await read('status', { reference: use.handle });
        target.replaceChildren(node('p', result.state, 'mb-1'));
        const rules = result.restrictions;
        if (rules) {
            target.append(node('p', `Normal release ${rules.releaseUtc} UTC. ${rules.delayed ? 'Delay applies. ' : ''}${rules.areas.restricted ? `Inside a Hidden Area: ${areaLabel(rules.areas)}.` : ''}`, 'small mb-1'));
            if (rules.delayed && !result.delayApproved) buttons.append(choice('Show before the delay ends', use, 'delay-on'));
            if (rules.areas.restricted && !result.areaApproved) buttons.append(choice('Show despite a Hidden Area', use, 'area-on'));
        }
        buttons.append(...[
            use.delayChoice && choice('Withdraw delay exception', use, 'delay-off'),
            use.areaChoice && choice('Withdraw Hidden Area exception', use, 'area-off')
        ].filter(Boolean));
        if (result.url) {
            const link = node('a', 'Open visitor image', 'small');
            link.href = result.url;
            target.append(link);
        }
    };
    const choice = (label, item, kind) => action(label, () => void fail(() => decide(detail.visit, item, kind)));

    const renderAdded = use => {
        const entry = node('article', '', 'border rounded p-2 mb-2');
        const effective = node('div', '', 'small');
        const exceptions = node('div');
        const check = action('Check visitor visibility and exceptions', () => void fail(async () => {
            exceptions.replaceChildren();
            await showStatus(use, effective, exceptions);
        }));
        entry.append(node('h4', use.label, 'h6'), node('p',
            `${use.included ? 'Saved inclusion' : use.keepPrivate ? 'Keep private' : 'Private addition'} · Delay exception ${use.delayChoice ? 'saved' : 'off'} · Hidden Area exception ${use.areaChoice ? 'saved' : 'off'}`, 'small mb-2'));
        if (use.preview) entry.append(action('Preview', () => void fail(() => showReviewed(async () => [(await preview(use.preview)).image]))));
        entry.append(use.included ? choice('Unshare', use, 'unshare') : choice('Review inclusion', use, 'share'));
        if (!use.included && !use.keepPrivate) entry.append(choice('Keep private', use, 'keep-private'));
        entry.append(choice('Remove', use, 'remove'), choice('Undo add', use, 'undo-add'), check, effective, exceptions);
        return entry;
    };

    /** Reload only the saved photo panel. The separate rich Notes/Visit draft is untouched. */
    async function reload() {
        const version = ++detailRead;
        const current = await read(`visit/${at}`);
        if (version !== detailRead) return false;
        if (current?.visit?.id !== at) throw new Error('Current Visit unavailable');
        detail = current;
        get('[data-visit-interval]').textContent = interval(detail.visit);
        if (!matchingDirty) get('[data-matching]').checked = detail.settings.enabled;
        for (const [field, min, max] of [
            ['metres', 'minMetres', 'maxMetres'], ['minutes', 'minMinutes', 'maxMinutes']
        ]) {
            const input = get(`[data-${field}]`);
            Object.assign(input, { min: detail.limits[min], max: detail.limits[max] });
            if (!matchingDirty) input.value = detail.settings[field];
        }
        get('[data-find]').disabled = !detail.settings.enabled || !detail.connected;
        for (const button of root.querySelectorAll('[data-catalog]')) button.disabled = !detail.connected;
        get('[data-save-settings]').disabled = !detail.available;
        added.replaceChildren(...detail.added.map(renderAdded));
        if (!detail.added.length) added.append(node('p', 'No photos added.', 'text-muted small'));
        return true;
    }

    /** Catalog paging never changes matching or saved placements. */
    const catalog = async (mode, page = 1, reference) => {
        const result = await read(`catalog?mode=${mode}&page=${page}`, { reference });
        const title = node('h3', mode === 'albums' ? 'Albums' : 'Choose a photo', 'h6');
        manual.replaceChildren(title);
        if (!result.items.length) manual.append(node('p', 'No items on this page.'));
        for (const item of result.items) manual.append(action(item.label, () => void fail(() =>
            mode === 'albums' ? catalog('album', 1, item.handle) : select(detail.visit, item))));
        if (page > 1) manual.append(action('Previous page', () => void fail(() => catalog(mode, page - 1, reference))));
        if (result.more) manual.append(action('Next page', () => void fail(() => catalog(mode, page + 1, reference))));
    };

    const suggestion = item => {
        const entry = node('article', '', 'border rounded p-2 mb-2');
        const render = () => {
            entry.replaceChildren(node('h4', item.label, 'h6'),
                node('p', `Immich’s indexed time and position: ${item.facts.instant} (${item.facts.zone}), ${item.facts.latitude}, ${item.facts.longitude}`, 'small'));
            for (const match of item.matches) {
                const row = node('div', '', 'd-flex flex-wrap gap-2 align-items-center');
                const update = kind => {
                    match.dismissed = kind === 'dismiss';
                    if (kind === 'add' || kind === 'move') {
                        item.matches.forEach(other => { other.added = other === match; });
                    }
                    render();
                };
                row.append(node('span', `${interval(match.visit)} · ${Math.round(match.metres)} m`, 'small'));
                if (match.added) row.append(node('span', 'Added', 'badge text-bg-secondary'));
                else if (match.dismissed) row.append(action('Undo dismissal', () => void fail(() => decide(match.visit, match, 'undo-dismiss', update))));
                else row.append(action('Preview and choose', () => void fail(() => select(match.visit, { ...match, label: item.label }, update))),
                    action('Dismiss', () => void fail(() => decide(match.visit, match, 'dismiss', update))));
                entry.append(row);
            }
        };
        render();
        return entry;
    };

    const find = async reference => {
        const current = ++generation;
        const result = await read(`suggested/${at}`, { reference });
        if (generation !== current || !detail.settings.enabled) return;
        suggested.replaceChildren(node('p', `Search ${result.state}. ${result.checked} photos checked, ${result.requests} provider requests, ${result.elapsedMs} ms.`, 'small'));
        suggested.append(...result.photos.map(suggestion));
        if (result.nextCursor) suggested.append(action('Continue search', () => void fail(() => find(result.nextCursor))));
    };

    for (const button of root.querySelectorAll('[data-catalog]')) button.addEventListener('click', () => void fail(() => catalog(button.dataset.catalog)));
    for (const selector of ['[data-matching]', '[data-metres]', '[data-minutes]'])
        get(selector).addEventListener('input', () => { matchingDirty = true; });
    get('[data-find]').addEventListener('click', () => void fail(() => find()));
    get('[data-save-settings]').addEventListener('click', () => void fail(async () => {
        if (blocked()) return;
        const metres = get('[data-metres]');
        const minutes = get('[data-minutes]');
        if (!metres.reportValidity() || !minutes.reportValidity()) return;
        await request('settings', { body: JSON.stringify({ revision: detail.settings.revision, enabled: get('[data-matching]').checked,
            metres: Number(metres.value), minutes: Number(minutes.value) }) });
        generation++;
        matchingDirty = false;
        suggested.replaceChildren();
        await reload();
        status.textContent = 'Matching settings saved.';
    }));
    void fail(reload);
}
