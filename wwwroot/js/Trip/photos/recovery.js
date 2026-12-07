import { refusalReason } from './refusal.js';

const unconfirmed = 'Save unconfirmed. Check the original save before making another saved change.';

/** Identifies an older attempt from its exact request, never from the newly read gallery. */
const attemptInstance = ({ body }) => {
    try { return JSON.parse(body)?.instance; }
    catch { return undefined; }
};

/** Each lifetime owns a slot. Keep existing Trip and planning keys readable without moving their exact bytes. */
const storedAttempts = (key, instance, tripGallery) => {
    const prefix = tripGallery ? `${key}/` : `${key}/attempt/`;
    const writeKey = instance === undefined ? key : prefix + instance;

    /** Captures the bytes as well as the key so a late reply can only clear the entry it read. */
    const read = name => {
        try {
            const raw = sessionStorage.getItem(name);
            const attempt = JSON.parse(raw ?? 'null');
            return attempt?.operation && attempt?.proof ? { name, raw, attempt } : null;
        } catch { return null; }
    };

    /** A legacy attempt is writable only when its saved request names the mounted lifetime. */
    const current = () => {
        const scoped = read(writeKey);
        if (scoped || writeKey === key || tripGallery) return scoped;
        const legacy = read(key);
        return legacy && attemptInstance(legacy.attempt) === instance ? legacy : null;
    };

    /** Old lifetimes stay discoverable on reopen, with or without a legacy entry. */
    const previous = () => {
        if (writeKey === key) return [];
        try {
            const names = Array.from({ length: sessionStorage.length }, (_, index) => sessionStorage.key(index));
            return names.filter(name => name !== writeKey && (tripGallery
                ? name?.startsWith(prefix) && /^[a-f0-9-]{36}$/i.test(name.slice(prefix.length))
                : name === key || name?.startsWith(prefix)))
                .map(read).filter(entry => entry && attemptInstance(entry.attempt) !== instance);
        } catch { return []; }
    };

    /** Keeping the request must succeed before the caller can dispatch it. */
    const keep = attempt => {
        const raw = JSON.stringify(attempt);
        sessionStorage.setItem(writeKey, raw);
        return { name: writeKey, raw, attempt };
    };

    /** Compares the exact entry so even another attempt in the same slot cannot be consumed. */
    const matches = entry => sessionStorage.getItem(entry.name) === entry.raw;

    return { current, previous, keep, matches };
};

/** A 204 or mismatched receipt says nothing about whether the original attempt completed. */
const terminalOutcome = async (response, operation) => {
    if (response.status === 204) return null;
    const outcome = await response.json();
    if (outcome?.operation !== operation) return null;
    // The current Trip photo endpoint serializes its outcome code as reason.
    const retired = outcome.state === 'unknown' && (outcome.code ?? outcome.reason) === 'receipt-retired';
    return retired || ['applied', 'refused'].includes(outcome.state) ? outcome : null;
};

/** Historical status never serves as a saved comparison or a current write hold. */
const previousStatus = outcome => {
    if (!outcome) return 'An earlier target’s photo save is still unconfirmed.';
    if (outcome.state === 'applied') return 'An earlier target’s photo change was saved.';
    if (outcome.state === 'refused')
        return ['An earlier target’s photo change was not saved.', refusalReason(outcome.reason)].filter(Boolean).join(' ');
    return 'An earlier target’s photo save is no longer retained. Its outcome is unknown.';
};

/** Keeps one exact write per mounted lifetime, with independent read-only checks for prior lifetimes. */
export const photoRecovery = (request, key, report, onOutcome,
    { instance, tripGallery, reportHistory, refreshGallery, ownsView = () => true, canDispatch = () => true } = {}) => {
    const attempts = storedAttempts(key, instance, tripGallery);
    let busy = false;
    let checkingHistory = false;
    let awaitingGallery = false;

    /** Settles only the current entry. The caller separately refreshes its gallery. */
    const settle = async (response, entry, historical = false) => {
        const outcome = await terminalOutcome(response, entry.attempt.operation);
        // A detached editor must leave the exact entry for the next mount to check.
        if (!ownsView() || !attempts.matches(entry)) return;
        if (!outcome) {
            report(unconfirmed);
            return;
        }
        sessionStorage.removeItem(entry.name);
        // Even a retained applied or refused receipt describes history, not the current gallery.
        awaitingGallery = true;
        onOutcome(outcome, entry.attempt, historical);
    };

    /** Sends exactly once. Failure after persisting the attempt remains ambiguous. */
    const send = async (edit, draft = null) => {
        if (busy || awaitingGallery || (instance !== undefined && edit.instance !== instance)) return;
        busy = true;
        let dispatched = false;
        try {
            if (attempts.current()) {
                report(unconfirmed);
                return;
            }
            report('Preparing the original change…');
            const body = JSON.stringify(edit);
            const { proof } = await (await request('prepare', { method: 'POST', body })).json();
            if (typeof proof !== 'string' || !proof) throw new Error('Missing photo save permit');
            // A remount may have kept another attempt during the prepare request.
            if (attempts.current()) {
                report(unconfirmed);
                return;
            }
            if (!ownsView() || !canDispatch(edit, draft)) throw new Error('Photo comparison is no longer current');
            const entry = attempts.keep({ operation: edit.operation, body, proof, draft });
            const response = request('save', { method: 'POST', body, proof });
            dispatched = true;
            report('Saving the original change…');
            await settle(await response, entry);
        } catch {
            if (dispatched) {
                report('Save unconfirmed. Check the original save or reload this tab.');
            } else {
                // No save or retained proof exists. Any future write needs an owner read started after this failure.
                awaitingGallery = true;
                report('Could not prepare or keep this save. Nothing was sent.');
                refreshGallery?.();
            }
        } finally {
            busy = false;
            report();
        }
    };

    /** A current lookup never retries the write or infers the outcome from a gallery refresh. */
    const checkCurrent = async () => {
        if (busy) return;
        const entry = attempts.current();
        if (!entry) return;
        busy = true;
        try {
            report('Checking the original save…');
            await settle(await request('receipt', { proof: entry.attempt.proof }), entry, true);
        } catch {
            report('Save unconfirmed. The original save could not be checked.');
        } finally {
            busy = false;
            report();
        }
    };

    /** A late old receipt can only clear its captured storage entry and report its history. */
    const checkPrevious = async () => {
        if (!reportHistory || checkingHistory) return;
        checkingHistory = true;
        const messages = new Set();
        try {
            for (const entry of attempts.previous()) {
                try {
                    const response = await request('receipt', { proof: entry.attempt.proof });
                    const outcome = await terminalOutcome(response, entry.attempt.operation);
                    if (!ownsView() || !attempts.matches(entry)) continue;
                    if (outcome) sessionStorage.removeItem(entry.name);
                    messages.add(previousStatus(outcome));
                } catch {
                    messages.add('An earlier target’s photo save could not be checked.');
                }
            }
            if (messages.size) reportHistory([...messages].join(' '));
        } finally { checkingHistory = false; }
    };

    /** Historical reads and the current write lifecycle do not block one another. */
    const check = () => Promise.all([checkCurrent(), checkPrevious()]);

    /** An explicit retry may dispatch only the retained bytes and proof for the visible lifetime. */
    const retry = async visibleInstance => {
        if (busy || awaitingGallery) return;
        const entry = attempts.current();
        if (!entry || attemptInstance(entry.attempt) !== visibleInstance) return;
        busy = true;
        try {
            report('Retrying the original save…');
            const { body, proof } = entry.attempt;
            await settle(await request('save', { method: 'POST', body, proof }), entry, true);
        } catch {
            report('Save unconfirmed. The original save could not be confirmed.');
        } finally {
            busy = false;
            report();
        }
    };

    /** Only an accepted owner read started after preparation failed or the save settled releases this hold. */
    const galleryRefreshed = () => { awaitingGallery = false; };

    return { send, check, retry, galleryRefreshed,
        get held() { return busy || awaitingGallery || Boolean(attempts.current()); },
        get busy() { return busy; },
        get pending() { return Boolean(attempts.current()); },
        get retained() { return attempts.current()?.attempt; },
        get hasPrevious() { return attempts.previous().length > 0; },
        get awaitingGallery() { return awaitingGallery; } };
};
