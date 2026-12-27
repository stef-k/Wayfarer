import { affected } from './tripReplacement.js';
import { emptyTrip } from './replacementCustody.js';

/** The preceding Web writers issued through absolute /api paths. An unsent string-account
 * draft has no such proof. Never use the visiting application path as its provenance.
 */
export const originApplication = () => globalThis.location?.origin
    ? new URL('/', location.origin).href : '/';

/** Unattributed records are unreachable through either UI's account queries. Each move and
 * its old-key invalidation commit together. Separate late edits receive independent keys.
 */
function quarantine(store, account, entry) {
    store.add({ account: ['unassigned-1', account], tripId: crypto.randomUUID(), entry });
}

/** Detach unbound inputs before the origin writer or any path-mounted application reads them. */
export function withholdUnknown(tx, account, old) {
    const keep = entry => quarantine(tx.objectStore('drafts'), account, entry);
    for (const row of old.drafts) {
        const note = row.fields.notesHtml;
        if (note && !row.attempts.some(a => !a.localHold && a.permit.proof && a.permit.adapter === 'web' &&
            a.permit.subjectId === account && a.permit.tripId === row.tripId && a.submitted.notesHtml === note.generation)) {
            const fields = Object.fromEntries(Object.entries(row.fields)
                .filter(([key]) => !['tags', 'shareProgressEnabled'].includes(key)));
            keep({ tripId: row.tripId, fields, review: row.review, generation: row.generation });
            for (const key of Object.keys(fields)) delete row.fields[key];
            row.review = row.review.filter(key => row.fields[key]);
            row.generation++;
        }
        for (const [key, draft] of Object.entries(row.structure?.drafts ?? {})) {
            if (!affected(draft.route.kind, draft.payload) || row.structure.attempts.some(a =>
                a.key === key && a.generation === draft.generation && a.permit?.proof)) continue;
            keep({ tripId: row.tripId, structure: { key, draft } });
            delete row.structure.drafts[key];
            row.generation++;
        }
        for (const [key, draft] of Object.entries(row.planning?.drafts ?? {})) {
            if (row.structure?.attempts.some(a => a.key === key && a.generation === draft.generation &&
                a.route?.kind === 'planning-save')) continue;
            const id = 'review-' + crypto.randomUUID();
            keep({ tripId: row.tripId, planning: { key, draft, id } });
            if (draft.review) {
                const state = row.structure ??= { drafts: {}, attempts: [], dependents: [], outcomes: {} };
                state.dependents.push({ version: 5, method: 'LOCAL', path: '', id,
                    footprint: { target: draft.target, effects: ['planning-' + key] } });
                row.planning.revisions['planning-' + key] = ++row.planning.revision;
            }
            delete row.planning.drafts[key];
            row.generation++;
        }
    }
    for (const view of old.lifecycleViews) {
        if (view.settled || !/^(compose|copy)\//.test(view.slot)) continue;
        if (old.lifecycle.some(a => a.draftSlot === view.slot && a.permit.proof && !a.localHold)) continue;
        keep({ ...view });
        Object.assign(view, { settled: true, localHold: true, body: '', generation: crypto.randomUUID() });
    }
}

/** Only an ID previously bound inside this deployment's private key can be released here. */
function ownedIds(previous) {
    const ids = new Set(previous.lifecycle.map(entry => entry.holdId).filter(Boolean));
    for (const row of previous.drafts) {
        for (const id of Object.values(row.holdIds ?? {})) ids.add(id);
        for (const owner of Object.values(row.reviewOwners ?? {})) ids.add(owner.id);
    }
    return ids;
}

/** Preserve foreign holds, including older untagged deployments. Export only inert
 * exclusions from a path-mounted installation into the shared compatibility space.
 */
export function mergeProjections(account, previous, old, projected, origin) {
    const owned = ownedIds(previous);
    const keep = (entry, id) => entry.localHold ? !owned.has(id) : !origin;
    for (const item of old.lifecycle) {
        if (keep(item, item.operationId)) projected.lifecycle.push(item);
    }
    for (const row of old.drafts) {
        const attempts = row.attempts.filter(a => keep(a, a.permit.operationId));
        const dependents = row.structure?.dependents.filter(d => keep(d, d.id)) ?? [];
        let target = projected.drafts.find(value => value.tripId === row.tripId);
        if (!target) {
            target = emptyTrip(account, row.tripId);
            projected.drafts.push(target);
        }
        target.attempts.push(...attempts);
        if (dependents.length) {
            const state = target.structure ??= { drafts: {}, attempts: [], dependents: [], outcomes: {} };
            state.dependents.push(...dependents);
        }
        if (origin) continue;
        // The origin's independent work and revision counters remain under its existing owner.
        row.attempts = target.attempts;
        if (target.structure) {
            row.structure ??= { drafts: {}, attempts: [], dependents: [], outcomes: {} };
            row.structure.dependents = target.structure.dependents;
        }
        Object.assign(target, row);
    }
    if (!origin) {
        for (const view of old.lifecycleViews) {
            if (!projected.lifecycleViews.some(item => item.slot === view.slot)) projected.lifecycleViews.push(view);
        }
    }
}
