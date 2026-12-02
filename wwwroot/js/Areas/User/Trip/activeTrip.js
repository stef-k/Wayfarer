import { framedDigest, isLifecycleId, proofHeader } from './lifecycleWire.js';
import { message } from '../../../localization/messages.js';

const route = '/api/web/trips/active';
const tr = (key, fallback, ...args) => message('Editor.ActiveTrip' + key, fallback, ...args);
const validTrip = trip => trip === null || (trip && isLifecycleId(trip.id) &&
    isLifecycleId(trip.tripInstanceId) && typeof trip.name === 'string');
const snapshot = value => value && typeof value.revision === 'string' && value.revision && validTrip(value.trip);

/** Mounts account-scoped recovery alongside the existing paginated owner rows. */
export function mountActiveTrip(panel) {
    const account = panel.dataset.account;
    const prefix = 'wayfarer:active-trip:' + encodeURIComponent(account) + ':';
    const attemptsPrefix = prefix + 'operation:';
    const token = document.querySelector('[name="__RequestVerificationToken"]').value;
    const status = panel.querySelector('[data-current]');
    const pending = panel.querySelector('[data-pending]');
    const feedback = panel.querySelector('[data-feedback]');
    let last = null;
    let confirmed = false;
    let read = 0;
    let active = true;
    const retryable = new Set();

    const attempts = () => Object.keys(localStorage).filter(key => key.startsWith(attemptsPrefix))
        .map(key => JSON.parse(localStorage.getItem(key)));
    const request = async (path, method, body, proof) => {
        const headers = {};
        if (body !== undefined) Object.assign(headers, { 'Content-Type': 'application/json', RequestVerificationToken: token });
        if (proof) headers[proofHeader] = proof;
        const response = await fetch(path, { method, headers, body, credentials: 'same-origin',
            cache: 'no-store', signal: AbortSignal.timeout(15000) });
        return { response, value: await response.json() };
    };
    const button = (label, action) => {
        const node = document.createElement('button');
        node.type = 'button';
        node.className = 'btn btn-sm btn-outline-secondary ms-2';
        node.textContent = label;
        node.addEventListener('click', action);
        return node;
    };
    const render = () => {
        const retained = attempts();
        const title = last?.trip?.name ?? tr('None', 'No active Trip');
        status.textContent = !last ? tr('Unknown', 'Active Trip unknown') : confirmed && !retained.length
            ? title : tr('Last', 'Last checked: {0}', title);
        panel.querySelector('[data-backfill]').hidden = !last || last.trip !== null;
        pending.replaceChildren(...retained.map(attempt => {
            const row = document.createElement('div');
            row.textContent = tr('Pending', 'Change pending: {0}', attempt.name ?? tr('Clear', 'Clear Active Trip'));
            if (retryable.has(attempt.operationId)) row.append(button(tr('Retry', 'Retry this change'), () => recover(attempt, true)));
            return row;
        }));
    };
    /** Only the latest successful current GET in this page lifetime can confirm the choice. */
    const refresh = async () => {
        const generation = ++read;
        try {
            const { response, value } = await request(route, 'GET');
            if (!active || generation !== read) return null;
            if (!response.ok || response.headers.get('X-Wayfarer-Account') !== account || !snapshot(value)) throw Error();
            last = value;
            localStorage.setItem(prefix + 'last', JSON.stringify(value));
            confirmed = true;
            render();
            return value;
        } catch {
            if (generation === read) { confirmed = false; render(); }
            return null;
        }
    };
    /** Both correlation fields and the operation grammar must agree before releasing durable custody. */
    const recover = async (attempt, send = false) => {
        if (!active || !localStorage.getItem(attemptsPrefix + attempt.operationId)) return;
        retryable.delete(attempt.operationId);
        try {
            const { response, value } = send
                ? await request(route, 'PUT', attempt.body, attempt.proof)
                : await request(route + '/operations/' + attempt.operationId, 'GET', undefined, attempt.proof);
            if (!active || value.operationId !== attempt.operationId || value.requestDigest !== attempt.requestDigest) return;
            const applied = response.ok && ['applied', 'checkedNoOp'].includes(value.state) && value.code === null && snapshot(value.selectionAtCommit);
            const refused = value.state === 'terminalUnapplied' && value.selectionAtCommit === null &&
                ((value.code === 'active-trip-selection-stale' && response.status === (send ? 409 : 200)) ||
                (value.code === 'active-trip-unavailable' && response.status === (send ? 404 : 200)));
            const retired = response.ok && value.state === 'retired' && value.code === null && value.selectionAtCommit === null;
            if (applied || refused || retired) {
                localStorage.removeItem(attemptsPrefix + attempt.operationId);
                if (retired) feedback.textContent = tr('Retired', 'The past result is unknown.');
                if (refused) feedback.textContent = tr('Refused', 'The change was declined. Check the current selection.');
            } else if (response.ok && value.state === 'unobserved' && value.code === null && value.selectionAtCommit === null)
                retryable.add(attempt.operationId);
        } catch { /* Transport loss leaves the original bytes and proof in custody. */ }
        finally { if (active) { confirmed = false; render(); await refresh(); } }
    };
    const change = async trip => {
        feedback.textContent = '';
        try {
            const current = await refresh();
            if (!current) throw Error();
            const body = JSON.stringify({ expectedRevision: current.revision, trip: trip && { id: trip.id, tripInstanceId: trip.tripInstanceId } });
            const requestDigest = await framedDigest(['active-trip-1', 'active-trip-selection', 'web', account, body]);
            const { response, value } = await request(route + '/operations', 'POST', body);
            if (!active) return;
            if (!response.ok || value.requestDigest !== requestDigest || !isLifecycleId(value.operationId) ||
                typeof value.proof !== 'string' || !value.proof || !Number.isFinite(Date.parse(value.executeBeforeUtc))) throw Error();
            const attempt = { ...value, body, name: trip?.name ?? null };
            localStorage.setItem(attemptsPrefix + attempt.operationId, JSON.stringify(attempt));
            confirmed = false;
            render();
            await recover(attempt, true);
        } catch { feedback.textContent = tr('Failed', 'Could not start the change. Refresh and try again.'); }
    };
    const resume = async () => {
        active = true;
        await Promise.all([refresh(), ...attempts().map(attempt => recover(attempt))]);
    };
    try {
        const stored = JSON.parse(localStorage.getItem(prefix + 'last'));
        if (snapshot(stored)) last = stored;
        render();
        void resume();
    } catch { feedback.textContent = tr('Storage', 'Recovery storage is unavailable.'); return; }
    document.addEventListener('click', event => {
        const target = event.target.closest('[data-select-active-trip]');
        if (target) void change({ id: target.dataset.id, tripInstanceId: target.dataset.instance, name: target.dataset.name });
    });
    panel.querySelector('[data-clear]').addEventListener('click', () => change(null));
    panel.querySelector('[data-refresh]').addEventListener('click', resume);
    window.addEventListener('pagehide', () => { active = false; confirmed = false; ++read; });
    window.addEventListener('pageshow', event => { if (event.persisted) void resume(); });
    window.addEventListener('online', resume);
    window.addEventListener('offline', () => { ++read; confirmed = false; render(); });
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') void resume(); });
    window.addEventListener('storage', event => {
        if (!active || event.storageArea !== localStorage || (event.key && !event.key.startsWith(attemptsPrefix))) return;
        // Another tab's durable attempt already changes the display, even if recovery requests stall.
        confirmed = false;
        render();
        void resume();
    });
}
