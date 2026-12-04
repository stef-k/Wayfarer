import { button, element } from '../../../Trip/photos/http.js';

/** One scan for the civil selection. Map movements, record pages and filters do not restart it. */
export const createTimelinePhotoDay = (host, request, changed) => {
    let prefs, key, query, active, batch;
    if (!host) return { sync() {}, get photos() { return []; } };

    const controls = element('form', '', 'd-flex align-items-center gap-2 flex-wrap');
    const on = document.createElement('input');
    on.type = 'checkbox';
    const labelOn = element('label', '', 'd-flex align-items-center gap-1');
    labelOn.append(on, 'Match Immich photos');
    const field = (label, suffix) => {
        const container = element('label', label, 'd-flex align-items-center gap-1');
        const input = element('input', '', 'form-control form-control-sm w-auto');
        input.type = 'number';
        input.required = true;
        container.append(input, suffix);
        return [container, input];
    };
    const [range, metres] = field('Distance', 'm');
    const [windowLabel, minutes] = field('Time ±', 'min');
    const save = element('button', 'Save matching settings', 'btn btn-outline-primary btn-sm');
    const summary = element('p', '', 'small mb-1');
    summary.setAttribute('role', 'status');
    const more = button('Continue search', () => scan(batch?.nextCursor));
    controls.append(labelOn, range, windowLabel, save);
    host.append(controls, summary, more);
    host.hidden = true;
    more.hidden = true;

    const cancel = () => { active?.abort(); active = null; batch = null; changed(); };
    const scan = async cursor => {
        active?.abort();
        const controller = new AbortController();
        active = controller;
        more.hidden = true;
        summary.textContent = 'Searching this day…';
        try {
            const result = await (await request(`day?${query}`, { reference: cursor, signal: controller.signal })).json();
            if (active !== controller || !prefs?.settings.enabled) return;
            if (['busy', 'stale'].includes(result.state)) {
                if (result.state === 'stale') batch = null;
                summary.textContent = 'The day or photo settings changed, or a search is already running. Check this day again.';
                more.textContent = 'Check this day again';
                more.hidden = false;
                changed();
                return;
            }
            batch = result;
            const coverage = ` ${result.checked} provider rows checked.`;
            const status = {
                partial: 'Partial search. Continue to check more photos.',
                interrupted: 'Search interrupted. Retry from the last successful page.',
                empty: 'Search complete. No matching photos.',
                exhausted: 'Search complete.',
                off: 'Matching is off.',
                unavailable: 'Photo search unavailable.'
            }[result.state];
            summary.textContent = status + coverage;
            more.textContent = result.state === 'interrupted' ? 'Retry search' : 'Continue search';
            more.hidden = !result.nextCursor && result.state !== 'interrupted';
            changed();
        } catch {
            if (active !== controller) return;
            summary.textContent = 'Photo search unavailable. Retry this day.';
            more.textContent = 'Retry search';
            more.hidden = false;
        }
    };

    const settings = async (current, changedOnly = false) => {
        const result = await (await request('settings')).json();
        if (key !== current || changedOnly && prefs?.settings.revision === result.settings.revision &&
            prefs.connected === result.connected && prefs.available === result.available) return;
        cancel();
        prefs = result;
        host.hidden = !result.available;
        const { settings: saved, limits } = result;
        on.checked = saved.enabled; metres.value = saved.metres; minutes.value = saved.minutes;
        metres.min = limits.minMetres; metres.max = limits.maxMetres;
        minutes.min = limits.minMinutes; minutes.max = limits.maxMinutes;
        if (!saved.enabled || !result.connected) {
            summary.textContent = result.connected ? 'Matching is off. Added photos are unchanged.'
                : 'Connect an Immich account in Photo settings to match photos.';
            more.hidden = true;
        } else await scan();
    };

    const settingsChannel = typeof BroadcastChannel === 'function' ? new BroadcastChannel('wayfarer-timeline-photo-settings') : null;
    const reread = () => { if (key) settings(key, true).catch(() => {}); };
    if (settingsChannel) settingsChannel.onmessage = reread;
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') reread(); });

    controls.addEventListener('submit', async event => {
        event.preventDefault();
        if (!prefs) return;
        const current = key;
        cancel();
        more.hidden = true;
        save.disabled = true;
        try {
            await request('settings', { body: JSON.stringify({ revision: prefs.settings.revision, enabled: on.checked,
                metres: Number(metres.value), minutes: Number(minutes.value) }) });
            settingsChannel?.postMessage('changed');
            await settings(current);
        } catch { summary.textContent = 'Could not save matching settings. Reload to review the saved settings.'; }
        finally { save.disabled = false; }
    });

    return {
        sync(next) {
            if (next?.dateType !== 'day') {
                if (key) cancel();
                key = null;
                host.hidden = true;
                return;
            }
            const { dateType, year, month, day, timeBasis, viewerZone } = next;
            query = new URLSearchParams({ dateType, year, month, day, timeBasis, viewerZone }).toString();
            if (key === query) return;
            key = query;
            prefs = null;
            cancel();
            settings(key).catch(() => { if (!prefs) host.hidden = true; });
        },
        async refresh() { if (key && prefs?.settings.enabled) await scan(); },
        get photos() { return batch?.photos ?? []; }
    };
};
