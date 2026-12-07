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
export const refusedSelection = (outcome, edit, draft) => {
    const failures = [];
    if (Array.isArray(outcome.selectionFailures)) {
        for (const failure of outcome.selectionFailures) {
            const { index, reason } = failure ?? {};
            const token = Number.isInteger(index) && index >= 0 ? edit.selections?.[index] : null;
            if (typeof token === 'string' && Object.hasOwn(problems, reason)) failures.push({ token, reason });
        }
    }
    return { text: refusalText(outcome.reason, draft), failures };
};

/** Guidance follows the exact preview even when its label, position or picker session is different. */
export const selectionProblem = (failures, token) => {
    const match = failures?.find(failure => failure.token === token);
    return match ? problems[match.reason] : '';
};

/** A settled refusal and its correction tray can survive a reload without retaining write authority. */
export const storedSelectionRefusal = (storageKey, instance) => {
    const key = `${storageKey}/selection-refusal/${instance}`;
    let value;
    try { value = JSON.parse(sessionStorage.getItem(key)); }
    catch { /* Nothing recoverable from local draft storage. */ }

    /** Keep the live decision even if browser storage is temporarily unavailable. */
    const set = next => {
        value = next;
        try {
            if (value) sessionStorage.setItem(key, JSON.stringify(value));
            else sessionStorage.removeItem(key);
        } catch { /* The current editor can still correct the selection. */ }
    };
    return { get value() { return value; }, set, keepDraft: draft => { if (value) set({ ...value, draft }); } };
};
