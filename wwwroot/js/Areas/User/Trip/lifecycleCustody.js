import { keepExcludedCopy, retireSelection, revisions, settleSelection, submittedSelection } from './selectionSettlement.js';
import { emptyTrip } from './replacementCustody.js';
import { affected } from './tripReplacement.js';
import { custodyTransaction, listRows } from './tripCustodyDb.js';
import { planningEffectsOverlap } from './planningPreflight.js';

export class LifecycleCustodyError extends Error {}

const selection = attempt => ['copy', 'compose-apply'].includes(attempt.permit.kind);
const stores = ['lifecycle', 'drafts', 'lifecycleViews'];

/** Affected operations can be checked but never replayed to learn their outcome. */
export const affectedSelection = attempt => selection(attempt) &&
    !!attempt.input && affected(attempt.permit.kind, JSON.parse(attempt.input.body));

/** Recovery lists enumerate only the current deployment and account. */
export const listLifecycle = account => listRows(account, 'lifecycle');
export const listLifecycleDrafts = async account => (await listRows(account, 'lifecycleViews')).filter(view => !view.settled);

/** Captures the participating draft versions before asynchronous permit issuance. */
export const captureLifecycleScopes = (account, scopes) => custodyTransaction(account, 'drafts', 'readonly', ({ get, result }) => {
    const stamp = {};
    for (const [tripId, effects] of scopes) get('drafts', tripId, row => {
        if (row) requireAvailable(row, effects);
        stamp[tripId] = scopeRevision(row, effects);
    });
    result(stamp);
});

/** Existing typed revisions include holds acquired and released between two reads of a selection. */
function scopeRevision(row, effects) {
    const changed = Object.entries(row?.planning?.revisions ?? {})
        .filter(([key]) => planningEffectsOverlap(effects, [key])).sort();
    return JSON.stringify([row?.generation ?? 0, changed]);
}

/** Approval spans unrelated edits. Dispatch still compares the complete generation captured at staging. */
export function selectedRevisions(stamp) {
    return Object.entries(stamp).map(([id, revision]) => [id, JSON.parse(revision)[1]]);
}

/** Makes a transient reservation visible to comparisons that began before it was acquired. */
function touchTrip(row, effects) {
    row.generation = (row.generation ?? 0) + 1;
    if (!effects.length) return;
    const planning = row.planning ??= { drafts: {}, outcomes: {}, revisions: {}, revision: 0 };
    const revision = ++planning.revision;
    for (const effect of effects) planning.revisions[effect] = revision;
}

/** Installs a reservation recognized by existing Planning and structural dispatch owners. */
function reserveTrip(row, attempt, tripId, effects) {
    row ??= emptyTrip(attempt.account, tripId);
    if (scopeRevision(row, effects) !== attempt.scopeGenerations[tripId]) throw new LifecycleCustodyError('stale');
    const structure = row.structure ??= { drafts: {}, attempts: [], outcomes: {}, dependents: [] };
    requireAvailable(row, effects);
    structure.dependents.push({ version: 5, id: attempt.operationId, method: 'POST', path: `/api/trip-lifecycle/web/${attempt.input.kind}/write`,
        footprint: { effects, target: { type: 'trip', id: tripId } } });
    touchTrip(row, effects);
    return row;
}

/** Apply the same checks before issuance and inside the final reservation. */
function requireAvailable(row, effects) {
    const holds = [...(row.structure?.attempts ?? []), ...(row.structure?.dependents ?? [])];
    if (holds.some(hold => !Array.isArray(hold.footprint?.effects) || planningEffectsOverlap(effects, hold.footprint.effects)))
        throw new LifecycleCustodyError('held');
    if (row.attempts.some(entry => Object.keys(entry.submitted).some(key => effects.includes('metadata/' + key))))
        throw new LifecycleCustodyError('held');
}

/** Duplicate, revision and visit checks share the transaction with the frozen request and all holds. */
export const reserveLifecycle = (attempt, current) => custodyTransaction(attempt.account, stores, 'readwrite', ({ get, list, put }) => {
    const reserve = draft => {
        if (!current() || attempt.draftSlot && draft?.generation !== attempt.generation)
            throw new LifecycleCustodyError('stale');
        const submission = selection(attempt) ? submittedSelection(draft, attempt) : undefined;
        put('lifecycle', submission ? { ...attempt, submission } : attempt);
        for (const [tripId, effects] of attempt.scopes) get('drafts', tripId, row => {
            if (!current()) throw new LifecycleCustodyError('stale');
            put('drafts', reserveTrip(row, attempt, tripId, effects));
        });
    };
    list('lifecycle', entries => {
        if (entries.some(entry => entry.operationId === attempt.operationId)) throw new LifecycleCustodyError('stale');
        if (entries.some(entry => !entry.evidence && entry.slot === attempt.slot))
            throw new LifecycleCustodyError('attempt-held');
        if (attempt.draftSlot) get('lifecycleViews', attempt.draftSlot, reserve);
        else reserve();
    });
});

/** Only a matching stored request can release or retry its own scopes. */
function requireIdentity(stored, attempt) {
    if (stored.slot !== attempt.slot || JSON.stringify(stored.permit) !== JSON.stringify(attempt.permit) ||
        stored.input.body !== attempt.input.body || stored.resultTripId !== attempt.resultTripId ||
        selection(stored) && !stored.submission?.members?.length) throw new LifecycleCustodyError('stale');
}

/** A retry must still own its exact original reservations. Affected selection recovery is lookup-only. */
export const requireLifecycleRetry = (attempt, current) => custodyTransaction(attempt.account, ['lifecycle', 'drafts'], 'readonly', ({ get }) => {
    get('lifecycle', attempt.operationId, stored => {
        if (!current() || !stored || stored.evidence || affectedSelection(stored)) throw new LifecycleCustodyError('stale');
        requireIdentity(stored, attempt);
        for (const [tripId, effects] of stored.scopes) get('drafts', tripId, row => {
            const holds = row?.structure?.dependents ?? [];
            if (!current() || !holds.some(hold => hold.id === stored.operationId) ||
                [...holds, ...(row?.structure?.attempts ?? [])].some(hold => hold.id !== stored.operationId &&
                    planningEffectsOverlap(effects, hold.footprint.effects))) throw new LifecycleCustodyError('held');
        });
    });
});

/** A successful selection consumes only its submitted revision. Finish leaves private work intact. */
function settleView(draft, stored, evidence) {
    if (evidence.state === 'retired') {
        retireSelection(draft, stored);
        for (const other of draft.alternatives ?? []) retireSelection(other, stored);
    } else if (selection(stored)) return settleSelection(draft, stored);
    else if (stored.retireDraft && draft.generation === stored.generation) {
        draft.settled = true;
        draft.body = '';
    }
}

/** Resolve the immutable operation first. History, view changes and exact releases commit together. */
export const settleLifecycle = (attempt, evidence = null) => custodyTransaction(attempt.account, stores, 'readwrite', ({ get, put, remove, result }) => {
    get('lifecycle', attempt.operationId, stored => {
        if (!stored || stored.permit.proof !== attempt.permit.proof) return;
        // A second tab may already have checked this exact operation.
        if (stored.evidence) return result(stored.transition);
        requireIdentity(stored, attempt);
        const { operationId, permit, resultTripId, submission, draftSlot } = stored;
        const retired = evidence?.state === 'retired';
        if (retired && !affectedSelection(stored)) throw new LifecycleCustodyError('stale');
        const history = { operationId, permit, resultTripId, evidence, submission };
        const saved = evidence?.state === 'applied' || evidence?.state === 'checkedNoOp';
        if (!evidence) remove('lifecycle', operationId);
        else if (draftSlot && permit.kind !== 'compose-finish' && (retired || saved)) {
            get('lifecycleViews', draftSlot, draft => {
                const transition = draft && settleView(draft, stored, evidence);
                if (draft) put('lifecycleViews', draft);
                put('lifecycle', { ...history, transition });
                result(transition);
            });
        } else put('lifecycle', history);
        for (const [tripId, effects] of stored.scopes) get('drafts', tripId, row => {
            if (!row?.structure?.dependents.some(item => item.id === operationId)) throw new LifecycleCustodyError('stale');
            row.structure.dependents = row.structure.dependents.filter(hold => hold.id !== operationId);
            touchTrip(row, effects);
            put('drafts', row);
        });
    });
});

/** Returns only the selected account's retained generation. */
export const readLifecycleDraft = (account, slot) => custodyTransaction(account, 'lifecycleViews', 'readonly',
    ({ get, result }) => get('lifecycleViews', slot, result));

/** A stale tab cannot replace another tab's saved draft. */
export const persistLifecycleDraft = (account, slot, generation, body) => custodyTransaction(account, 'lifecycleViews', 'readwrite', ({ get, put, result }) => {
    get('lifecycleViews', slot, previous => {
        if (previous?.generation !== generation) throw new LifecycleCustodyError('stale');
        if (previous && !previous.settled && previous.body === body) return result(previous.generation);
        const next = crypto.randomUUID();
        const authored = /^(compose|copy)\//.test(slot) ? revisions(previous, body) : undefined;
        keepExcludedCopy(previous, body);
        put('lifecycleViews', { ...previous, slot, generation: next, body, revisions: authored, settled: false });
        result(next);
    });
});

/** After authorized retirement recheck, release only the pending public Clone slot, never a draft. */
export const acknowledgeRetiredClone = (attempt, current) => custodyTransaction(attempt.account, 'lifecycle', 'readwrite', ({ get, remove }) => {
    const { account, operationId, permit } = attempt;
    const slot = JSON.stringify(['clone', permit.scope]);
    get('lifecycle', operationId, stored => {
        if (!current() || !stored || stored.evidence || stored.account !== account || stored.operationId !== operationId ||
            stored.permit.subjectId !== account || stored.permit.operationId !== operationId || stored.permit.kind !== 'clone' ||
            !permit.proof || stored.permit.proof !== permit.proof || stored.slot !== slot || stored.scopes.length ||
            JSON.stringify([stored.input.kind, stored.input.scope]) !== slot ||
            JSON.stringify(stored.permit) !== JSON.stringify(permit)) throw new LifecycleCustodyError('stale');
        remove('lifecycle', operationId);
    });
});
