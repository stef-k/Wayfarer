/** Parse only the two existing retained comparison shapes. Navigation is never submitted membership. */
export function readSelection(body) {
    const saved = JSON.parse(body);
    const view = saved.view ?? saved;
    const selection = view.selection;
    const key = view.blockMode || saved.view ? 'block' : selection &&
        [selection.side, selection.kind, selection.id].join('/');
    return { saved, view, key, choices: { ...view.drafts, block: view.block } };
}

/** A comparison-only change does not constitute a newly authored selection. */
function authored(review) {
    return JSON.stringify(review?.items?.map(item => ({ ...item, mappingId: undefined,
        children: item.withChildren && ['copy', 'reuse'].includes(item.decision) ? item.children : [],
        omittedNotes: undefined })));
}

/** Every persisted proposal change gets a new identity, including an edit back to an old value. */
export function revisions(previous, body) {
    const before = previous?.body ? readSelection(previous.body).choices : {};
    const after = readSelection(body).choices;
    /** @type {Record<string, string>} */
    const result = {};
    for (const [key, choice] of Object.entries(after)) {
        if (!choice) continue;
        const prior = previous?.revisions?.[key];
        result[key] = prior && authored(before[key]) === authored(choice) ? prior : crypto.randomUUID();
    }
    return result;
}

/** Carry only actually selected members. Dependency copies have no authority over cached input. */
export function submittedSelection(row, attempt) {
    if (!row?.revisions) return undefined;
    const { choices, key } = readSelection(row.body);
    const action = JSON.parse(attempt.input.body);
    const review = choices[key];
    if (!review || !row.revisions[key] || review.baseline.graph.id !== attempt.resultTripId ||
        action.replacementBase && action.replacementBase !== review.replacementBase) throw new Error('stale');
    const members = selectedMembers(action);
    return { key, revision: row.revisions[key], members };
}

/** Membership comes from immutable bytes, never the active selection after navigation. */
function selectedMembers(action) {
    return action.items.flatMap(item => [item, ...(item.children ?? [])])
        .map(item => ({ kind: item.kind, sourceId: item.sourceId, destinationId: item.destinationId,
            decision: item.decision, fields: Object.keys(item.fields ?? {}) }));
}

/** Detach omitted child edits as independent proposals before replacing their parent's originals. */
export function separateChildren(view, review, members = []) {
    const excluded = [];
    const nested = review.items.flatMap(item => item.children ?? []);
    for (const item of [...review.items, ...nested]) {
        const notes = item.omittedNotes;
        if (notes) {
            delete item.omittedNotes;
            excluded.push({ ...item, children: [], withChildren: false, fields: { notes } });
        }
        const included = members.some(member => member.kind === item.kind && member.sourceId === item.sourceId &&
            member.decision === item.decision && member.destinationId === item.destinationId && member.fields?.includes('notes'));
        if (!included && ['edit', 'clear'].includes(item.fields?.notes?.operation)) {
            if (nested.includes(item)) excluded.push(item);
            else {
                excluded.push({ ...item, children: [], withChildren: false, fields: { notes: item.fields.notes } });
                delete item.fields.notes;
            }
        }
    }
    if (!excluded.length) return;
    const retained = view.excluded ??= [];
    retained.push({ ...review, approval: undefined, items: excluded, revision: crypto.randomUUID() });
    for (const item of review.items) item.children = (item.children ?? []).filter(child => !excluded.includes(child));
}

/** Release exactly one choice. Neither the other inspector nor the other block is implied. */
function removeSelection(row, view, key) {
    if (key === 'block') {
        view.block = null;
        view.blockMode = false;
    } else delete view.drafts[key];
    if (row.revisions) delete row.revisions[key];
}

/** Earlier clients staged the complete view with an immutable generation but no selection identity.
 * Only that exact generation proves which inspector submitted. Later lookalikes require inspection.
 */
function settleEarlier(row, attempt, parsed) {
    const { view, key, choices, saved } = parsed;
    const action = JSON.parse(attempt.input.body);
    const members = selectedMembers(action);
    const destination = attempt.resultTripId ?? attempt.permit.scope[1];
    const matches = item => members.some(member => member.kind === item.kind && member.sourceId === item.sourceId);
    const applies = review => review?.baseline.graph.id === destination &&
        (!action.source || review.side === action.source) &&
        (!saved.reviewed || saved.reviewed.source === attempt.permit.scope[0]);
    const submitted = choices[key];
    if (row.generation === attempt.generation && attempt.generation && applies(submitted) &&
        submitted.items.length && submitted.items.every(matches)) {
        separateChildren(view, submitted, members);
        removeSelection(row, view, key);
        return true;
    }
    let changed = false;
    for (const [name, review] of Object.entries(choices)) {
        if (!applies(review) || !review.items.some(item => matches(item) || item.children?.some(matches))) continue;
        // The entire block may contain newer choices. Do not silently repeat or split it.
        (view.excluded ??= []).push({ ...review, approval: undefined, inspection: 'uncertain',
            operationId: attempt.operationId, revision: crypto.randomUUID() });
        removeSelection(row, view, name);
        changed = true;
    }
    return changed;
}

/** Retirement attaches to the affected inspector, even if another choice is now open. */
export function retireSelection(row, attempt) {
    if (!row?.body) return;
    const { choices, saved } = readSelection(row.body);
    const members = attempt.submission?.members ?? selectedMembers(JSON.parse(attempt.input.body));
    for (const [key, review] of Object.entries(choices)) {
        if (!review || attempt.submission && key !== attempt.submission.key) continue;
        const items = review.items.flatMap(item => [item, ...item.children ?? []]);
        if (items.some(item => members.some(member => member.kind === item.kind && member.sourceId === item.sourceId))) {
            review.inspection ??= 'retired';
            delete review.approval;
        }
    }
    row.body = JSON.stringify(saved);
    row.generation = crypto.randomUUID();
}

/** The live and historical success paths share this single compare-and-update in IndexedDB. */
export function settleSelection(row, attempt) {
    if (!row?.body || !['copy', 'compose-apply'].includes(attempt.permit.kind)) return;
    const parsed = readSelection(row.body);
    const { view, saved, choices } = parsed;
    const submission = attempt.submission;
    if (!submission) {
        if (!settleEarlier(row, attempt, parsed)) return;
    } else {
        const review = choices[submission.key];
        if (!review || row.revisions?.[submission.key] !== submission.revision) return;
        separateChildren(view, review, submission.members);
        removeSelection(row, view, submission.key);
    }
    row.body = JSON.stringify(saved);
    row.settledFrom = row.generation;
    row.generation = crypto.randomUUID();
}

/** Switching Copy windows cannot discard decisions that the replacement prompt did not display. */
export function keepExcludedCopy(previous, body) {
    if (!previous?.body || !previous.slot.startsWith('copy/')) return;
    const { saved, view } = readSelection(previous.body);
    const next = readSelection(body).saved.reviewed;
    if (!saved.reviewed || saved.reviewed.source === next?.source && saved.reviewed.destination === next?.destination) return;
    if (view.block) {
        preserveExcluded(view, view.block);
    }
    if (!view.excluded?.length) return;
    view.block = null;
    view.selection = null;
    (previous.alternatives ??= []).push({ account: previous.account, slot: previous.slot,
        generation: crypto.randomUUID(), body: JSON.stringify(saved), settled: false });
}

/** Only visible choices may use new originals or be discarded with their block. */
export function preserveExcluded(view, draft) {
    const members = draft.items.flatMap(parent => [parent,
        ...parent.withChildren && ['copy', 'reuse'].includes(parent.decision) ? parent.children : []])
        .filter(item => item.decision === 'reuse' || item.decision === 'copy')
        .map(item => ({ ...item, fields: Object.keys(item.fields ?? {}) }));
    separateChildren(view, draft, members);
}

/** Removing a parent never implicitly discards independently authored child Notes. */
export function removeChoice(view, draft, index) {
    const [item] = draft.items.splice(index, 1);
    if (!item) return;
    // A reselected child can also have a direct owner in the block.
    const children = item.children.filter(child => !draft.items.includes(child));
    preserveExcluded(view, { ...draft, items: [{ ...item, children, withChildren: false }] });
}
