import { openCustody } from './tripCustodyDb.js';
import { planningEffectsOverlap } from './planningPreflight.js';

export class LifecycleCustodyError extends Error {}

/** One strict transaction owns the attempt and every participating Planning reservation. */
async function transact(mode, run) {
    const db = await openCustody();
    try {
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(['lifecycle', 'drafts', 'lifecycleViews'], mode, { durability: 'strict' });
            let result;
            let failure;
            const { lifecycle, drafts } = { lifecycle: tx.objectStore('lifecycle'), drafts: tx.objectStore('drafts') };
            const read = (request, apply) => {
                request.onsuccess = () => {
                    try { apply(request.result); }
                    catch (error) { failure = error; tx.abort(); }
                };
            };
            tx.oncomplete = () => resolve(result);
            tx.onabort = () => reject(failure ?? tx.error ?? new LifecycleCustodyError('storage'));
            run(lifecycle, drafts, read, value => { result = value; }, tx.objectStore('lifecycleViews'));
        });
    } finally { db.close(); }
}

/** Reads only the current origin and account's receipts. */
export const listLifecycle = account => transact('readonly', (attempts, _, read, result) =>
    read(attempts.index('account').getAll(account), result));

/** Captures the participating draft versions before asynchronous permit issuance. */
export const captureLifecycleScopes = (account, scopes) => transact('readonly', (_, drafts, read, result) => {
    const generations = {};
    for (const [tripId] of scopes) read(drafts.get([account, tripId]), row => { generations[tripId] = row?.generation ?? 0; });
    result(generations);
});

/** Makes a transient reservation visible to comparisons that began before it was acquired. */
function touchTrip(row, effects) {
    row.generation = (row.generation ?? 0) + 1;
    const matching = effects.filter(effect => effect.startsWith('planning-'));
    if (!matching.length) return;
    const planning = row.planning ??= { drafts: {}, outcomes: {}, revisions: {}, revision: 0 };
    const revision = ++planning.revision;
    for (const effect of matching) planning.revisions[effect] = revision;
}

/** Installs a reservation recognized by existing Planning and structural dispatch owners. */
function reserveTrip(row, attempt, tripId, effects) {
    row ??= { account: attempt.account, tripId, generation: 0, fields: {}, attempts: [], outcomes: {}, review: [] };
    if ((row.generation ?? 0) !== attempt.scopeGenerations[tripId]) throw new LifecycleCustodyError('stale');
    const structure = row.structure ??= { drafts: {}, attempts: [], outcomes: {}, dependents: [] };
    const holds = [...structure.attempts, ...structure.dependents];
    if (holds.some(hold => !Array.isArray(hold.footprint?.effects) || planningEffectsOverlap(effects, hold.footprint.effects)))
        throw new LifecycleCustodyError('held');
    structure.dependents.push({ id: attempt.operationId, method: 'POST', path: `/api/trip-lifecycle/web/${attempt.input.kind}/write`,
        footprint: { effects, target: { type: 'trip', id: tripId } } });
    touchTrip(row, effects);
    return row;
}

/** Fails closed if a retained same-scope attempt or an overlapping Planning invocation is unresolved. */
export const reserveLifecycle = (attempt, current) => transact('readwrite', (attempts, drafts, read, _, views) => {
    if (attempt.draftSlot) read(views.get([attempt.account, attempt.draftSlot]), draft => {
        if (draft?.generation !== attempt.generation || !current()) throw new LifecycleCustodyError('stale');
    });
    read(attempts.index('account').getAll(attempt.account), entries => {
        if (!current()) throw new LifecycleCustodyError('stale');
        if (entries.some(entry => !entry.evidence && entry.slot === attempt.slot)) throw new LifecycleCustodyError('attempt-held');
        for (const [tripId, effects] of attempt.scopes) {
            read(drafts.get([attempt.account, tripId]), row => {
                if (!current()) throw new LifecycleCustodyError('stale');
                drafts.put(reserveTrip(row, attempt, tripId, effects));
            });
        }
        attempts.add(attempt);
    });
});

/** Confirms an exact retry still owns the original durable reservations after historical lookup. */
export const requireLifecycleRetry = (attempt, current) => transact('readonly', (attempts, drafts, read) => {
    read(attempts.get([attempt.account, attempt.operationId]), stored => {
        if (!current() || !stored || stored.evidence || stored.permit.proof !== attempt.permit.proof)
            throw new LifecycleCustodyError('stale');
        for (const [tripId, effects] of stored.scopes) {
            read(drafts.get([attempt.account, tripId]), row => {
                const holds = row?.structure?.dependents ?? [];
                if (!current() || !holds.some(hold => hold.id === stored.operationId) ||
                    [...holds, ...(row?.structure?.attempts ?? [])].some(hold => hold.id !== stored.operationId &&
                        planningEffectsOverlap(effects, hold.footprint.effects))) throw new LifecycleCustodyError('held');
            });
        }
    });
});

/** Releases only the exact frozen attempt. Lifecycle settlement never rewrites another owner's draft. */
export const settleLifecycle = (attempt, evidence = null) => transact('readwrite', (attempts, drafts, read, _, views) => {
    const key = [attempt.account, attempt.operationId];
    read(attempts.get(key), stored => {
        if (!stored || stored.evidence || stored.permit.proof !== attempt.permit.proof) return;
        if (evidence) {
            const { account, operationId, permit, resultTripId } = stored;
            attempts.put({ account, operationId, permit, resultTripId, evidence });
        }
        else attempts.delete(key);
        if (stored.draftSlot && stored.retireDraft && evidence?.result) {
            const draftKey = [stored.account, stored.draftSlot];
            read(views.get(draftKey), draft => {
                if (draft?.generation === stored.generation) views.put({ ...draft, settled: true, body: '' });
            });
        }
        for (const [tripId, effects] of stored.scopes) {
            read(drafts.get([attempt.account, tripId]), row => {
                if (!row?.structure) return;
                row.structure.dependents = row.structure.dependents.filter(hold => hold.id !== attempt.operationId);
                touchTrip(row, effects);
                drafts.put(row);
            });
        }
    });
});

/** Reads a single editable generation without loading attempts or other accounts. */
export const readLifecycleDraft = (account, slot) => transact('readonly', (_, __, read, result, views) =>
    read(views.get([account, slot]), result));

/** A stale tab may keep authored values on screen but cannot replace another tab's saved draft. */
export const persistLifecycleDraft = (account, slot, generation, body) => transact('readwrite', (_, __, read, result, views) => {
    read(views.get([account, slot]), previous => {
        if (previous?.generation !== generation) throw new LifecycleCustodyError('stale');
        if (previous && !previous.settled && previous.body === body) { result(previous.generation); return; }
        const next = crypto.randomUUID();
        views.put({ account, slot, generation: next, body });
        result(next);
    });
});

/** After authorized retirement recheck, release only the pending public Clone slot, never a draft. */
export const acknowledgeRetiredClone = (attempt, current) => transact('readwrite', (attempts, _, read) => {
    const { account, operationId, permit } = attempt;
    const slot = JSON.stringify(['clone', permit.scope]);
    const key = [account, operationId];
    read(attempts.get(key), stored => {
        if (!current() || !stored || stored.evidence || stored.account !== account || stored.operationId !== operationId ||
            stored.permit.subjectId !== account || stored.permit.operationId !== operationId || stored.permit.kind !== 'clone' ||
            !permit.proof || stored.permit.proof !== permit.proof || stored.slot !== slot || stored.scopes.length ||
            JSON.stringify([stored.input.kind, stored.input.scope]) !== slot ||
            JSON.stringify(stored.permit) !== JSON.stringify(permit)) throw new LifecycleCustodyError('stale');
        attempts.delete(key);
    });
});
