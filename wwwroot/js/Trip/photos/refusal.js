const reasons = {
    'gallery-changed': 'The saved gallery or connection changed.',
    'selection-invalid': 'A selected preview no longer belongs to the current photo source.',
    'selection-changed': 'A selected preview changed.',
    'photo-unavailable': 'At least one selected photo is unavailable.',
    'media-unavailable': 'The media is unavailable.',
    'preview-changed': 'The preview changed.',
    'gallery-limit': 'This gallery can contain at most 30 photos.',
    'attempt-expired': 'The attempt expired without a retained save result.',
    'attempt-mismatch': 'The request did not match the prepared change.',
    'attachment-missing': 'The attachment no longer exists.'
};

/** Receipt history describes the refusal without telling an owner to edit a current draft. */
export const refusalReason = reason => Object.hasOwn(reasons, reason) ? reasons[reason] : '';

const problems = {
    'selection-invalid': 'Preview no longer valid.',
    'selection-changed': 'Preview changed.',
    'photo-unavailable': 'Preview unavailable.'
};

/** A legacy or batch-only refusal describes history without marking an arbitrary photo. */
export const refusalText = (reason, draft) => {
    const name = draft?.stage?.name ?? (draft?.items?.length === 1 ? draft.items[0]?.[1]?.name : null);
    return ['The earlier photo change was not saved.', refusalReason(reason),
        name && `The submitted photo was ${name}.`].filter(Boolean).join(' ');
};

/** Resolve receipt ordinals against the protected request, not the current tray or a label. */
const attributedFailures = (outcome, edit) => {
    if (!Array.isArray(outcome.selectionFailures)) return [];
    return outcome.selectionFailures.flatMap(failure => {
        const { index, reason } = failure ?? {};
        const token = Number.isInteger(index) && index >= 0 ? edit.selections?.[index] : null;
        return typeof token === 'string' && Object.hasOwn(problems, reason) ? [[token, reason]] : [];
    });
};

/** Guidance follows the exact preview even when its label, position or picker session is different. */
export const selectionProblem = (failures, token) => {
    const reason = failures?.get(token);
    return Object.hasOwn(problems, reason) ? problems[reason] : '';
};

/** Keep one marker per refused token in this tab and lifetime, not a log of submitted operations. */
export const storedSelectionRefusal = (storageKey, instance) => {
    const key = `${storageKey}/selection-refusal/${instance}`;
    let stored;
    try { stored = JSON.parse(sessionStorage.getItem(key)); }
    catch { /* Nothing recoverable from local draft storage. */ }
    let text = stored?.text;
    let failures = new Map(Array.isArray(stored?.failures)
        ? stored.failures.filter(marker => typeof marker?.token === 'string').map(({ token, reason }) => [token, reason])
        : []);

    /** A terminal result replaces history but only attributed refusals add or update guidance. */
    const record = (outcome, edit, draft) => {
        const refused = outcome.state === 'refused';
        const attributed = refused ? attributedFailures(outcome, edit) : [];
        if (attributed.length) failures = new Map([...failures, ...attributed]);
        text = refused ? refusalText(outcome.reason, draft) : null;
        try {
            const markers = Array.from(failures, ([token, reason]) => ({ token, reason }));
            if (text || markers.length) sessionStorage.setItem(key, JSON.stringify({ text, failures: markers }));
            else sessionStorage.removeItem(key);
        } catch { /* The current editor can still correct the selection. */ }
    };
    return { get text() { return text; }, get failures() { return failures; }, legacyDraft: stored?.draft, record };
};
