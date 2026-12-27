/** Parse only the two existing retained comparison shapes. Navigation is never submitted membership. */
function read(body) {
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
        children: item.withChildren ? item.children : [] })));
}

/** Every persisted proposal change gets a new identity, including an edit back to an old value. */
export function revisions(previous, body) {
    const before = previous?.body ? read(previous.body).choices : {};
    const after = read(body).choices;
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
    const { choices, key } = read(row.body);
    const action = JSON.parse(attempt.input.body);
    const review = choices[key];
    if (!review || !row.revisions[key] || review.baseline.graph.id !== attempt.resultTripId ||
        action.replacementBase && action.replacementBase !== review.replacementBase) throw new Error('stale');
    const members = action.items.flatMap(item => [item, ...(item.children ?? [])])
        .map(item => ({ kind: item.kind, sourceId: item.sourceId, destinationId: item.destinationId,
            decision: item.decision, fields: Object.keys(item.fields ?? {}) }));
    return { key, revision: row.revisions[key], members };
}

/** Detach omitted child edits as independent proposals before replacing their parent's originals. */
export function separateChildren(view, review, members = []) {
    const children = review.items.flatMap(item => item.children ?? []);
    const excluded = children.filter(child => !members.some(member => member.kind === child.kind &&
        member.sourceId === child.sourceId && member.decision === child.decision &&
        member.destinationId === child.destinationId && member.fields?.includes('notes')) &&
        ['edit', 'clear'].includes(child.fields?.notes?.operation));
    if (!excluded.length) return;
    const retained = view.excluded ??= [];
    retained.push({ ...review, items: excluded, revision: crypto.randomUUID() });
    for (const item of review.items) item.children = item.children.filter(child => !excluded.includes(child));
}

/** The live and historical success paths share this single compare-and-update in IndexedDB. */
export function settleSelection(row, attempt) {
    const submission = attempt.submission;
    if (!submission || !row || row.revisions?.[submission.key] !== submission.revision) return;
    const { view, saved, choices } = read(row.body);
    const review = choices[submission.key];
    if (!review) return;
    separateChildren(view, review, submission.members);
    if (submission.key === 'block') {
        view.block = null;
        view.blockMode = false;
    } else delete view.drafts[submission.key];
    delete row.revisions[submission.key];
    row.body = JSON.stringify(saved);
    row.settledFrom = row.generation;
    row.generation = crypto.randomUUID();
}
