import { message as tr } from '../../../localization/messages.js';
import { lifecycleMessage, lookupLifecycle, terminalLifecycle, writeLifecycle } from './lifecycleClient.js';
import { checkImportScope, prepareImport, retryImport } from './lifecycleImport.js';
import { importHoldKey, readImportHold } from './lifecycleRecovery.js';
/** Safe local messages; file/exception text never becomes HTML or retry authority. */
export const genericImportFailure = tr('Editor.TripsImportTheImportCouldNotBeApplied', 'The import could not be applied. Your file and choices are retained.');
export const uncertainImport = tr('Editor.LifecycleImportUnconfirmed', 'The import is unconfirmed and may have succeeded. Check its saved result in this tab. The selected file is needed only for a deliberate retry.');
export const abandonImportConfirmation = tr('Editor.TripsImportAbandonTheUnresolvedLocalAttemptThe', 'Abandon the unresolved local attempt? The earlier import may already have succeeded. This discards the retained file, review and choices without resending them. It does not cancel or roll back server work. The earlier outcome remains unknown. You must select a file again to begin a separate import; repeating the import may create another copy.');
const abandonedImport = tr('Editor.TripsImportTheEarlierImportOutcomeIsStill', 'The earlier import outcome is still unknown. Its local attempt was abandoned without cancelling or rolling back server work. Select a file to begin a separate import; repeating the import may create another copy.');
// Only these codes acknowledge a definite refusal at the transport boundary.
const failures = new Map([
    ['invalid_file', tr('Editor.TripsImportSelectANonEmptyKMLFile', 'Select a non-empty KML file to import.')],
    ['validation_failed', genericImportFailure],
    ['invalid_kml', tr('Editor.TripsImportTheSelectedFileIsNotA', 'Check the KML file and select a corrected copy. For an older Wayfarer export, download it again from the upgraded source Trip or ask its owner for a fresh copy.')],
    ['import_review_required', tr('Editor.TripsImportReviewTheCurrentTripBeforeApplying', 'Review the current Trip before applying this update.')],
    ['photo_loss_web_review_required', 'Review this action in Wayfarer Web. Refresh the import review to see the affected photos.'],
    ['import_review_stale', tr('Editor.TripsImportTheTripOrFileChangedRefresh', 'The Trip or file changed. Refresh the review, inspect the current content, then apply your choices.')],
    ['import_choices_invalid', tr('Editor.TripsImportTheSelectedImportChoicesAreInvalid', 'The selected import choices are invalid. Refresh and review the choices again.')],
    ['import_loss_consent_required', tr('Editor.TripsImportApproveRemovalOfEachListedItem', 'Approve removal of each listed item before applying the update.')],
    ['generic_kml_processing_limit', tr('Editor.TripsImportTheSelectedKMLExceedsTheRoute', 'The selected KML exceeds the route processing limit. Reduce its geometry before trying again.')],
    ['generic_route_geometry_unsupported', tr('Editor.TripsImportThisKMLContainsUnsupportedRouteGeometry', 'This KML contains unsupported route geometry. Correct the file before trying again.')]
]);
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
/** Contradictory or extended outcome fields are not a safe negative acknowledgement. */
const onlyKeys = (payload, keys) => Object.keys(payload).every(key => keys.includes(key));

/** Review remains an ordinary read-only multipart request, independent of execution custody. */
async function reviewImport(file, token, send) {
    const body = new FormData();
    body.append('file', file);
    body.append('mode', 'Upsert');
    try {
        const response = await send('/User/Trip/ReviewImport', { method: 'POST', credentials: 'same-origin', cache: 'no-store',
            redirect: 'error', headers: { RequestVerificationToken: token }, body });
        const payload = await response.json();
        if (!response.redirected && response.status === 200 && payload?.status === 'review' && typeof payload.review?.token === 'string'
            && uuid.test(payload.review.tripId) && Array.isArray(payload.review.planning)) return payload;
        if (payload?.status === 'error' && onlyKeys(payload, ['status', 'code', 'message'])
            && failures.has(payload.code) && response.status >= 400 && response.status < 500) return { status: 'error', code: payload.code };
    } catch { /* The selected file and reviewed choices remain available. */ }
    return { status: 'error' };
}

/** Owns the selected File, review and choices; a lost mutating reply holds every import action across reload. */
export const createTripImporter = (handlers, { storage, owner = '', scopeCurrent = () => true } = {}) => {
    const holdKey = importHoldKey(owner);
    const state = { file: null, review: null, choices: new Map(), busy: false, reviewing: false, uncertain: false,
        cancelled: false, reviewStale: false, message: '', recoverable: false, retryable: false, recoveredTripId: '' };
    let held = null;
    let retryFile = null;
    let fileOperationId = null;
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const send = (url, init) => handlers.fetchImpl.call(globalThis, url, init);
    const publish = () => handlers.onState?.(state);
    const readHold = () => storage?.getItem(holdKey) || null;
    /** Matches storage as well as the mounted reference, so a late reply cannot settle a replaced hold. */
    const currentHold = raw => scopeCurrent() && held === raw && readHold() === raw;
    const store = raw => {
        if (!storage) throw new Error('Trip import storage is unavailable');
        if (raw) storage.setItem(holdKey, raw);
        else storage.removeItem(holdKey);
        held = raw;
    };
    /** A historical result can clear mounted input only if that operation submitted it. */
    const showRecovered = (attempt, tripId) => {
        state.recoveredTripId = tripId;
        retryFile = null;
        if (fileOperationId === attempt.permit.operationId) {
            state.file = null; state.review = null; state.choices.clear(); fileOperationId = null;
        }
        if (!state.file) state.message = tr('Editor.LifecycleRecovered', 'Recovered result for Trip {0}.', tripId);
    };
    const refreshHold = () => {
        try {
            held = readHold();
            const attempt = readImportHold(held);
            state.uncertain = !!held && !attempt?.evidence;
            state.recoverable = state.uncertain && !!attempt;
            state.retryable = false;
            const tripId = attempt?.evidence?.result?.tripId;
            if (tripId) showRecovered(attempt, tripId);
            else state.recoveredTripId = '';
        } catch { state.uncertain = true; }
    };
    refreshHold();
    /** Relays known refusals without dropping the authored file or choices. */
    function refuse(code, changedReview = false) {
        if (changedReview) state.reviewStale = true;
        state.message = failures.get(code) ?? genericImportFailure;
        handlers.showError(state.message);
    }
    /** Ends only the live marker and never runs a continuation from historical recovery. */
    function finish(raw, attempt, evidence, foreground) {
        if (!currentHold(raw)) return;
        if (!terminalLifecycle(evidence)) { state.uncertain = true; return; }
        store(foreground ? null : JSON.stringify({ ...attempt, evidence }));
        state.uncertain = false; state.recoverable = false; state.retryable = false;
        const result = evidence.result;
        if (!result) { refuse(evidence.code, attempt.input.scope[0] !== null); return; }
        if (!foreground) showRecovered(attempt, result.tripId);
        else if (result.outcome === 'duplicate') handlers.onDuplicate();
        else {
            handlers.showNotices?.(Array.isArray(result.notices) ? result.notices.slice(0, 20) : []);
            handlers.onRedirect(`/User/Trip/Edit/${result.tripId}`);
        }
    }
    async function runReview() {
        const result = await reviewImport(state.file, token(), send);
        if (!scopeCurrent()) return;
        if (result.status !== 'review') { refuse(result.code); return; }
        state.review = result.review;
        state.reviewStale = false;
        for (const row of result.review.planning) {
            const previous = state.choices.get(row.key);
            if (row.field === 'photo loss' || !row.choices.some(choice => choice.action === previous)) state.choices.set(row.key, row.state === 'removed' ? '' : 'keep');
        }
    }
    async function runWrite(mode, approval) {
        let raw;
        try {
            const file = state.file;
            if (!file?.size) { refuse('invalid_file'); return; }
            const current = () => scopeCurrent() && state.file === file && currentHold(held);
            const attempt = await prepareImport(owner, token(), file, mode, approval, send);
            await checkImportScope(owner, attempt, current);
            const marker = JSON.stringify(attempt);
            store(marker);
            fileOperationId = attempt.permit.operationId;
            raw = marker;
            state.recoverable = true;
            finish(raw, attempt, await writeLifecycle(attempt.permit, attempt.input, token(), send, file), true);
        } catch (error) {
            if (raw && held === raw) state.uncertain = true;
            state.message = lifecycleMessage({ code: raw ? 'unknown' : error.code ?? 'storage' });
            handlers.showError(state.message);
        }
    }
    async function run(act, reviewOnly = false) {
        if (!state.file || state.busy || state.uncertain || state.cancelled) return;
        state.busy = true; state.reviewing = reviewOnly; state.message = ''; publish();
        try { await act(); }
        finally { state.busy = false; state.reviewing = false; publish(); }
    }
    async function recover(retry) {
        const raw = held;
        const attempt = readImportHold(raw);
        const file = retryFile ?? state.file;
        if (state.busy || !state.uncertain || !attempt || retry && (!file || !state.retryable)) return;
        state.busy = true; publish();
        try {
            const evidence = retry ? await retryImport(attempt, file, token(), send, () => currentHold(raw))
                : await lookupLifecycle(attempt.permit, send);
            if (!currentHold(raw)) return;
            state.retryable = evidence.state === 'unobserved' && evidence.futureEffects === true;
            finish(raw, attempt, evidence, false);
        } catch (error) {
            state.message = error.code === 'file-mismatch'
                ? tr('Editor.LifecycleImportFileMismatch', 'Select the original byte-identical KML file to retry.') : lifecycleMessage(error);
        } finally { state.busy = false; publish(); }
    }
    return {
        state,
        upload: async (file, mode = 'Auto') => {
            if (state.busy || state.uncertain) return;
            state.file = file; state.review = null; state.choices.clear(); state.cancelled = false; state.reviewStale = false;
            state.recoveredTripId = ''; retryFile = null; fileOperationId = null;
            await run(() => runWrite(mode));
        },
        update: () => run(runReview, true),
        apply: () => {
            if (!state.review || state.reviewStale) return;
            const choices = state.review.planning.flatMap(row => {
                const permit = row.choices.find(choice => choice.action === state.choices.get(row.key));
                return permit ? [permit.token] : [];
            });
            return run(() => runWrite('Upsert', { tripId: state.review.tripId, token: state.review.token, choices }));
        },
        choose: (key, action) => { if (!state.busy && !state.uncertain) { state.choices.set(key, action); publish(); } },
        createCopy: () => run(() => runWrite('CreateNew')),
        cancel: () => { if (!state.busy) { state.cancelled = true; publish(); } },
        recover: () => recover(false),
        retry: () => recover(true),
        selectRetryFile: file => { if (!state.busy && state.uncertain) retryFile = file; },
        refresh: () => { if (scopeCurrent()) { refreshHold(); publish(); } },
        /** Explicit confirmation retires local intent only; no server outcome or cancellation is inferred. */
        abandon: confirmed => {
            if (confirmed !== true || !state.uncertain || state.busy) return false;
            try { if (!currentHold(held)) return false; store(null); }
            catch { return false; }
            state.file = null; state.review = null; state.choices.clear(); retryFile = null; fileOperationId = null;
            state.uncertain = false; state.cancelled = false; state.reviewStale = false; state.recoverable = false; state.retryable = false;
            state.message = abandonedImport; publish();
            return true;
        }
    };
};
