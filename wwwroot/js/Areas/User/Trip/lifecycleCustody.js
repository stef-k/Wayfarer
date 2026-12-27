import { keepExcludedCopy, retireSelection, revisions, settleSelection, submittedSelection } from './selectionSettlement.js';
/** Older affected operations can be checked but never replayed to learn their outcome. */
export const affectedSelection = attempt => ['copy', 'compose-apply'].includes(attempt.permit.kind) &&
    !!attempt.input && affected(attempt.permit.kind, JSON.parse(attempt.input.body));
import { affected } from './tripReplacement.js';
import { custodyTransaction } from './tripCustodyDb.js';
import { planningEffectsOverlap } from './planningPreflight.js';

export class LifecycleCustodyError extends Error {}

/** Reads only the current origin and account's receipts and retained comparisons. */
export const listLifecycle = account => custodyTransaction(account, ({ attempts }) => [...attempts.values()]);
export const listLifecycleDrafts = account => custodyTransaction(account, ({ views }) =>
    [...views.values()].filter(view => !view.settled));

/** Captures the participating draft versions before asynchronous permit issuance. */
export const captureLifecycleScopes = (account, scopes) => custodyTransaction(account, ({ trips }) =>
    Object.fromEntries(scopes.map(([tripId, effects]) => {
        const row = trips.get(tripId);
        if (row) requireAvailable(row, effects);
        return [tripId, scopeRevision(row, effects)];
    })));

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
    row ??= { account: attempt.account, tripId, generation: 0, fields: {}, attempts: [], outcomes: {}, review: [] };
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

/** Fails closed if a retained same-scope attempt or an overlapping Planning invocation is unresolved. */
export const reserveLifecycle = (attempt, current) => custodyTransaction(attempt.account, ({ attempts, trips, views }) => {
    if (!current() || attempts.has(attempt.operationId) ||
        attempt.draftSlot && views.get(attempt.draftSlot)?.generation !== attempt.generation)
        throw new LifecycleCustodyError('stale');
    if ([...attempts.values()].some(entry => !entry.evidence && entry.slot === attempt.slot))
        throw new LifecycleCustodyError('attempt-held');
    for (const [tripId, effects] of attempt.scopes)
        trips.set(tripId, reserveTrip(trips.get(tripId), attempt, tripId, effects));
    const stored = structuredClone(attempt);
    if (['compose-apply', 'copy'].includes(attempt.permit.kind))
        stored.submission = submittedSelection(views.get(attempt.draftSlot), stored);
    attempts.set(attempt.operationId, stored);
});

/** A retry must still own its exact original reservations. Selection recovery is lookup-only. */
export const requireLifecycleRetry = (attempt, current) => custodyTransaction(attempt.account, ({ attempts, trips }) => {
    const stored = attempts.get(attempt.operationId);
    if (!current() || !stored || stored.evidence || stored.permit.proof !== attempt.permit.proof ||
        affectedSelection(stored)) throw new LifecycleCustodyError('stale');
    for (const [tripId, effects] of stored.scopes) {
        const row = trips.get(tripId);
        const holds = row?.structure?.dependents ?? [];
        if (!holds.some(hold => hold.id === stored.operationId) ||
            [...holds, ...(row?.structure?.attempts ?? [])].some(hold => hold.id !== stored.operationId &&
                planningEffectsOverlap(effects, hold.footprint.effects))) throw new LifecycleCustodyError('held');
    }
});

/** Releases only the exact frozen attempt. Lifecycle settlement never rewrites another owner's draft. */
export const settleLifecycle = (attempt, evidence = null) => custodyTransaction(attempt.account, ({ attempts, trips, views }) => {
    const stored = attempts.get(attempt.operationId);
    if (!stored || stored.evidence || stored.permit.proof !== attempt.permit.proof) return;
    if (stored.slot !== attempt.slot || JSON.stringify(stored.permit) !== JSON.stringify(attempt.permit) ||
        stored.input.body !== attempt.input.body) throw new LifecycleCustodyError('stale');
    if (evidence?.state === 'retired') {
        if (!affectedSelection(stored) || stored.scopes.some(([id]) =>
            !trips.get(id)?.structure?.dependents.some(item => item.id === stored.operationId)))
            throw new LifecycleCustodyError('stale');
    }
    const { account, operationId, permit, resultTripId } = stored;

    const draft = views.get(stored.draftSlot);
    if (evidence?.result) {
        settleSelection(draft, stored);
        if (!stored.submission) {
            for (const other of draft?.alternatives ?? []) settleSelection(other, stored);
        }
        if (draft && draft.settledFrom === stored.generation) delete draft.retired;
    }
    // Keep the original correlation and frozen evidence where membership may still be unresolved.
    if (!evidence) attempts.delete(operationId);
    else if (!stored.submission && ['compose-apply', 'copy'].includes(permit.kind))
        attempts.set(operationId, { ...stored, evidence });
    else attempts.set(operationId, { account, operationId, permit, resultTripId, evidence, submission: stored.submission });
    if (draft && evidence?.state === 'retired') {
        retireSelection(draft, stored);
        for (const other of draft.alternatives ?? []) retireSelection(other, stored);
    }
    if (draft && permit.kind !== 'compose-finish' && stored.retireDraft && evidence?.result && draft.generation === stored.generation)
        views.set(stored.draftSlot, { ...draft, settled: true, body: '' });
    for (const [tripId, effects] of stored.scopes) {
        const row = trips.get(tripId);
        if (!row?.structure) continue;
        row.structure.dependents = row.structure.dependents.filter(hold => hold.id !== operationId);
        touchTrip(row, effects);
    }
});

/** Returns only the selected account's retained generation. */
export const readLifecycleDraft = (account, slot) => custodyTransaction(account, ({ views }) => views.get(slot));

/** A stale tab cannot replace another tab's saved draft. */
export const persistLifecycleDraft = (account, slot, generation, body) => custodyTransaction(account, ({ views }) => {
    const previous = views.get(slot);
    if (previous?.generation !== generation) throw new LifecycleCustodyError('stale');
    if (previous && !previous.settled && previous.body === body) return previous.generation;
    const next = crypto.randomUUID();
    const authored = /^(compose|copy)\//.test(slot) ? revisions(previous, body) : undefined;
    keepExcludedCopy(previous, body);
    views.set(slot, { ...previous, account, slot, generation: next, body, revisions: authored, settled: false });
    return next;
});

/** After authorized retirement recheck, release only the pending public Clone slot, never a draft. */
export const acknowledgeRetiredClone = (attempt, current) => custodyTransaction(attempt.account, ({ attempts }) => {
    const { account, operationId, permit } = attempt;
    const slot = JSON.stringify(['clone', permit.scope]);
    const stored = attempts.get(operationId);
    if (!current() || !stored || stored.evidence || stored.account !== account || stored.operationId !== operationId ||
            stored.permit.subjectId !== account || stored.permit.operationId !== operationId || stored.permit.kind !== 'clone' ||
            !permit.proof || stored.permit.proof !== permit.proof || stored.slot !== slot || stored.scopes.length ||
            JSON.stringify([stored.input.kind, stored.input.scope]) !== slot ||
            JSON.stringify(stored.permit) !== JSON.stringify(permit)) throw new LifecycleCustodyError('stale');
    attempts.delete(operationId);
});
