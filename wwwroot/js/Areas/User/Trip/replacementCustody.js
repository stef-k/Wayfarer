import { revisions } from './selectionSettlement.js';
import { affected, selectionEffects } from './tripReplacement.js';

/** The account in a wire permit stays a string. Only the IndexedDB boundary uses a compound key. */
export function privateAccount(account) {
    const root = globalThis.document?.documentElement?.dataset?.applicationRoot ?? '/';
    const origin = globalThis.location?.origin;
    return ['replacement-1', origin ? new URL(root, origin).href : root, account];
}

export const emptyTrip = (account, tripId) => ({
    account, tripId, generation: 0, fields: {}, attempts: [], outcomes: {}, review: []
});

const structure = row => row.structure ??= { drafts: {}, attempts: [], outcomes: {}, dependents: [] };
const planning = row => row.planning ??= { drafts: {}, outcomes: {}, revisions: {}, revision: 0 };
const distinct = values => [...new Set(values)];
const operation = attempt => attempt.permit.operationId;
const local = () => 'hold-' + crypto.randomUUID();
const selection = entry => ['compose-apply', 'copy'].includes(entry.permit.kind);
const privateSlot = slot => slot.startsWith('compose/') || slot.startsWith('copy/');

/** Merge late old writes independently. A collision never replaces an existing authored generation. */
function mergeDrafts(row, family, current, incoming) {
    for (const [key, draft] of Object.entries(incoming)) {
        if (Object.hasOwn(current, key)) {
            row.generation++;
            (row.alternatives ??= []).push({ family, key, draft, id: crypto.randomUUID() });
            continue;
        }
        current[key] = draft;
    }
}

/** Ignore only our own projections. Genuine proofless reservations keep their original cleanup rules. */
function joinTrip(account, prior, legacy) {
    const row = prior ?? emptyTrip(account, legacy.tripId);
    row.account = account;
    if (!legacy) return row;
    const migrated = legacy.fields.notesHtml || Object.keys(legacy.planning?.drafts ?? {}).length ||
        Object.values(legacy.structure?.drafts ?? {}).some(d => affected(d.route.kind, d.payload));
    row.generation = Math.max(row.generation, legacy.generation) + (migrated ? 1 : 0);
    mergeDrafts(row, 'metadata', row.fields, legacy.fields);
    row.attempts.push(...legacy.attempts.filter(a => !a.localHold));
    Object.assign(row.outcomes, legacy.outcomes);
    row.review = distinct([...row.review, ...legacy.review]);
    if (legacy.structure) {
        const saved = structure(row);
        mergeDrafts(row, 'structure', saved.drafts, legacy.structure.drafts);
        saved.attempts.push(...legacy.structure.attempts);
        saved.dependents.push(...legacy.structure.dependents.filter(d => !d.localHold));
        Object.assign(saved.outcomes, legacy.structure.outcomes);
        if (legacy.structure.earlierUnconfirmed) saved.earlierUnconfirmed = legacy.structure.earlierUnconfirmed;
    }
    if (legacy.planning) {
        const saved = planning(row);
        mergeDrafts(row, 'planning', saved.drafts, legacy.planning.drafts);
        Object.assign(saved.outcomes, legacy.planning.outcomes);
        saved.revision = Math.max(saved.revision, legacy.planning.revision);
        for (const [key, value] of Object.entries(legacy.planning.revisions))
            saved.revisions[key] = Math.max(saved.revisions[key] ?? 0, value);
    }
    return row;
}

/** Never expose the actual operation ID, proof, digest, body or generation in an older tab. */
function metadataHold(id, keys) {
    return { localHold: true, permit: { operationId: id, kind: 'local-hold' },
        submitted: Object.fromEntries(keys.map(key => [key, 0])) };
}

function dependent(id, footprint) {
    return { localHold: true, version: 5, id, method: 'LOCAL', path: '', footprint };
}

/** A review belongs to one draft, independently of any older attempt or refresh barrier. */
export function syncReviews(row) {
    const previous = row.reviewOwners ?? {};
    const owners = {};
    const current = row.planning;
    if (!current) return;
    for (const [key, draft] of Object.entries(current.drafts)) {
        if (!draft.review) continue;
        const prior = previous[key];
        const owner = prior?.generation === draft.generation ? prior :
            { id: 'review-' + crypto.randomUUID(), generation: draft.generation };
        owners[key] = owner;
    }
    for (const item of row.alternatives ?? []) {
        if (item.family !== 'planning' || !item.draft.review) continue;
        const id = 'alternative/' + item.id;
        owners[id] = previous[id] ?? { id: 'review-' + crypto.randomUUID(), generation: item.draft.generation,
            key: item.key, target: item.draft.target };
    }
    for (const key of distinct([...Object.keys(previous), ...Object.keys(owners)])) {
        if (previous[key]?.id === owners[key]?.id) continue;
        const effect = owners[key]?.key ?? previous[key]?.key ?? key;
        current.revisions['planning-' + effect] = ++current.revision;
        row.generation++;
    }
    row.reviewOwners = owners;
}

/** Inert exclusions are regenerated solely from matching protected draft owners. */
function projectReviews(row, legacy) {
    const current = row.planning;
    if (!current) return;
    for (const [key, owner] of Object.entries(row.reviewOwners)) {
        const target = owner.target ?? current.drafts[key].target;
        structure(legacy).dependents.push(dependent(owner.id, { target, effects: ['planning-' + (owner.key ?? key)] }));
    }
    legacy.planning = { drafts: {}, outcomes: {}, revisions: current.revisions, revision: current.revision };
}

/** Split a working row without changing the domain object returned to the caller. */
function splitTrip(row, ids) {
    syncReviews(row);
    const saved = structuredClone(row);
    const legacy = emptyTrip(row.account, row.tripId);
    const mixed = new Set();
    saved.attempts = row.attempts.filter(attempt => {
        if (!Object.hasOwn(attempt.submitted, 'notesHtml')) {
            legacy.attempts.push(attempt);
            return false;
        }
        const keys = Object.keys(attempt.submitted);
        keys.forEach(key => mixed.add(key));
        legacy.attempts.push(metadataHold(ids(operation(attempt)), keys));
        return true;
    });
    for (const key of Object.keys(saved.fields)) {
        if (key === 'notesHtml' || saved.fields[key].replacementBase || mixed.has(key) || saved.fields.notesHtml && key !== 'tags' && key !== 'shareProgressEnabled') continue;
        legacy.fields[key] = saved.fields[key];
        delete saved.fields[key];
    }
    for (const item of legacy.attempts.filter(a => !a.localHold)) {
        const key = operation(item);
        if (saved.outcomes[key]) legacy.outcomes[key] = saved.outcomes[key];
        delete saved.outcomes[key];
    }
    legacy.review = saved.review.filter(key => legacy.fields[key]);
    saved.review = saved.review.filter(key => saved.fields[key]);
    if (saved.structure) projectStructure(saved, legacy, ids);
    projectReviews(saved, legacy);
    legacy.generation = saved.generation;
    return { saved, legacy };
}

/** Keep unrelated structural drafts and older proofless dependents in their existing slots. */
function projectStructure(row, legacy, ids) {
    const source = row.structure;
    const old = structure(legacy);
    for (const [key, draft] of Object.entries(source.drafts)) {
        if (draft.replacementBase || affected(draft.route.kind, draft.payload)) continue;
        old.drafts[key] = draft;
        delete source.drafts[key];
    }
    source.attempts = source.attempts.filter(attempt => {
        const id = operation(attempt);
        if (affected(attempt.permit.kind, JSON.parse(attempt.body))) {
            old.dependents.push(dependent(ids(id), attempt.footprint));
            return true;
        }
        old.attempts.push(attempt);
        if (source.outcomes[id]) old.outcomes[id] = source.outcomes[id];
        delete source.outcomes[id];
        return false;
    });
    source.dependents = source.dependents.filter(hold => {
        if (!ids(hold.id, false)) {
            old.dependents.push(hold);
            return false;
        }
        const id = ids(hold.id);
        old.dependents.push(dependent(id, hold.footprint));
        const keys = hold.footprint.effects.filter(key => key.startsWith('metadata/')).map(key => key.slice(9));
        if (keys.length) legacy.attempts.push(metadataHold(id, keys));
        return true;
    });
    old.earlierUnconfirmed = source.earlierUnconfirmed;
    delete source.earlierUnconfirmed;
}

/** Recover effective destination scope from old frozen input even when the previous client saved no scopes. */
function restoreSelection(entry, trips) {
    if (!selection(entry) || entry.evidence || !entry.input) return;
    const destination = entry.resultTripId ?? entry.permit.scope[1];
    if (!destination) return;
    const effects = selectionEffects(JSON.parse(entry.input.body));
    if (!effects.length) return;
    const scopes = new Map(entry.scopes);
    const all = distinct([...(scopes.get(destination) ?? []), ...effects]);
    scopes.set(destination, all);
    entry.scopes = [...scopes];
    const row = trips.get(destination) ?? emptyTrip(entry.account, destination);
    const holds = structure(row).dependents;
    const prior = holds.find(hold => hold.id === entry.operationId);
    // Lifecycle holds have their own proof. The earlier proofless dispatch drain cannot settle them.
    if (prior) prior.version = 5;
    if (!prior || all.some(effect => !prior.footprint.effects.includes(effect))) {
        if (prior) prior.footprint.effects = all;
        else holds.push({ version: 5, id: entry.operationId, method: 'POST', path: '/api/trip-lifecycle/web/' + entry.permit.kind + '/write',
            footprint: { target: { type: 'trip', id: destination }, effects: all } });
        row.generation++;
    }
    trips.set(destination, row);
}

/** Merge both partitions once while holding the same strict IndexedDB transaction. */
export function workingSet(account, previous, old) {
    const trips = new Map(previous.drafts.map(row => [row.tripId, joinTrip(account, row)]));
    for (const row of old.drafts) trips.set(row.tripId, joinTrip(account, trips.get(row.tripId), row));
    const attempts = new Map();
    for (const item of [...previous.lifecycle, ...old.lifecycle]) {
        if (item.localHold) continue;
        item.account = account;
        if (attempts.has(item.operationId)) throw new Error('Conflicting operation ownership');
        attempts.set(item.operationId, item);
        restoreSelection(item, trips);
    }
    const views = new Map(previous.lifecycleViews.map(view => [view.slot, { ...view, account }]));
    for (const view of old.lifecycleViews) {
        if (view.localHold && view.settled) continue;
        const prior = views.get(view.slot);
        if (prior && !view.settled) {
            (prior.alternatives ??= []).push(view);
            prior.generation = crypto.randomUUID();
        } else if (!prior) views.set(view.slot, view);
    }
    // Assign an identity to surviving earlier choices without changing the historical view generation.
    for (const view of views.values()) {
        if (privateSlot(view.slot) && view.body) view.revisions ??= revisions(undefined, view.body);
    }
    trips.forEach(syncReviews);
    return { trips, attempts, views };
}

/** Rebuild only the exclusions of surviving owners. Their opaque IDs live inside protected custody. */
export function partitions(account, work, tombstones, privateKey, origin) {
    const saved = { drafts: [], lifecycle: [], lifecycleViews: [] };
    const legacy = { drafts: [], lifecycle: [], lifecycleViews: [] };
    const slots = new Map();
    for (const entry of work.attempts.values()) {
        if (!selection(entry)) {
            if (origin) legacy.lifecycle.push(entry);
            else saved.lifecycle.push({ ...entry, account: privateKey });
            continue;
        }
        if (!entry.evidence) {
            const id = entry.holdId ??= local();
            slots.set(entry.operationId, id);
            const { kind, scope } = entry.permit;
            legacy.lifecycle.push({ account, localHold: true, operationId: id, slot: JSON.stringify([kind, scope]),
                permit: { operationId: id, kind, scope } });
        }
        saved.lifecycle.push({ ...entry, account: privateKey });
    }
    for (const row of work.trips.values()) {
        const links = {};
        const ids = (key, create = true) => slots.get(key) ?? (create ? links[key] ??= row.holdIds?.[key] ?? local() : undefined);
        const pair = splitTrip(row, ids);
        if (!origin) {
            pair.saved = row;
            pair.legacy.fields = {};
            pair.legacy.review = [];
            pair.legacy.attempts = pair.legacy.attempts.filter(item => item.localHold);
            pair.legacy.outcomes = {};
            const holds = pair.legacy.structure?.dependents.filter(item => item.localHold) ?? [];
            delete pair.legacy.structure;
            if (holds.length) structure(pair.legacy).dependents = holds;
        }
        pair.saved.holdIds = links;
        saved.drafts.push({ ...pair.saved, account: privateKey });
        legacy.drafts.push(pair.legacy);
    }
    for (const view of work.views.values()) {
        if (origin && !privateSlot(view.slot)) { legacy.lifecycleViews.push(view); continue; }
        saved.lifecycleViews.push({ ...view, account: privateKey });
        // A path-mounted window cannot tombstone the origin client's live view at the same slot.
        if (!origin) continue;
        const prior = tombstones.find(value => value.slot === view.slot && value.localHold && value.settled);
        legacy.lifecycleViews.push(prior ?? { account, slot: view.slot, generation: crypto.randomUUID(),
            settled: true, body: '', localHold: true });
    }
    return [saved, legacy];
}
