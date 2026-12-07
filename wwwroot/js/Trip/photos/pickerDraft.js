/** Old attempts with an actual tray can seed intent once, but never supply a fresh comparison. */
const retainedTray = (attempt, instance) => {
    if (!Array.isArray(attempt?.draft?.items)) return;
    try {
        const { kind, instance: submittedInstance, revision } = JSON.parse(attempt.body);
        if (kind === 'add' && submittedInstance === instance)
            return { ...attempt.draft, base: attempt.draft.base ?? { instance, revision } };
    } catch { /* No trustworthy submitted comparison. */ }
};

/** Current intent is independent of both an exact attempt and its receipt history. */
export const storedPickerDraft = (storageKey, instance, legacyDraft, pendingAttempt) => {
    const key = `${storageKey}/picker-draft/${instance}`;
    let value;
    try {
        const raw = sessionStorage.getItem(key);
        if (raw !== null) value = JSON.parse(raw);
    } catch { /* No readable picker draft. */ }

    /** Keep null for deliberate discard, distinct from an older tab with no independent draft. */
    const set = next => {
        value = next;
        try { sessionStorage.setItem(key, JSON.stringify(next)); }
        catch { /* The current picker still preserves the editable selection. */ }
    };

    if (value === undefined) {
        const previous = legacyDraft ?? retainedTray(pendingAttempt, instance);
        if (previous) set(previous);
    }
    return { get value() { return value; }, set };
};
