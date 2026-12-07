/** A cover comparison carries the lifetime, gallery revision and authored source version together. */
export const coverComparison = (state) => ({
    instance: state.instance, revision: state.revision, coverVersion: state.coverVersion, coverBase: state.coverUrl ?? null
});

/** A gallery revision alone cannot detect an independent change to the authored cover. */
export const sameCoverComparison = (base, current) => Boolean(base && current &&
    base.instance === current.instance && base.revision === current.revision &&
    base.coverVersion === current.coverVersion && (base.coverBase ?? null) === (current.coverUrl ?? null));

/** Keeps each staged selection on its original target, including drafts saved before lifetime-keyed storage. */
export const storedCoverDraft = (storageKey, instance) => {
    const legacy = `${storageKey}/cover-draft`;
    const key = `${legacy}/${instance}`;
    let value = null;
    let legacyValue = null;
    try {
        const raw = sessionStorage.getItem(legacy);
        const draft = JSON.parse(sessionStorage.getItem(key) ?? raw ?? 'null');
        if (draft?.instance === instance) {
            value = draft;
            if (JSON.stringify(draft) === raw) legacyValue = raw;
        }
    } catch { /* Nothing recoverable from local draft storage. */ }

    /** Only replace or clear this lifetime's staged choice. A legacy draft may belong to another lifetime. */
    const set = next => {
        if (next) sessionStorage.setItem(key, JSON.stringify(next));
        else sessionStorage.removeItem(key);
        if (legacyValue && sessionStorage.getItem(legacy) === legacyValue) sessionStorage.removeItem(legacy);
        value = next;
    };
    return { get value() { return value; }, set };
};

/** Keeps the current saved source separate from the comparison used by a local cover draft. */
export const coverDraftState = (root, field, onReview) => {
    const current = root.querySelector('[data-cover-current]');
    const review = root.querySelector('[data-cover-review]');
    let saved;
    let base;
    let acknowledgement;

    /** A reachable review action does not write or change the form input. */
    const render = (held, stagedNeedsReview) => {
        review.hidden = !saved || (sameCoverComparison(base, saved) && !stagedNeedsReview);
        review.disabled = held;
    };
    review.addEventListener('click', () => {
        if (review.hidden || review.disabled) return;
        base = coverComparison(saved);
        onReview(base);
    });

    /** A read can initialize a clean field, but never silently rebase a draft or an attempt. */
    const observe = (value) => {
        saved = value;
        current.textContent = saved.photos.length ? 'Saved cover — Immich photo' :
            saved.coverUrl ? `Saved cover — Image URL: ${saved.coverUrl}` : 'Saved cover — No cover';
        current.hidden = false;
        if (acknowledgement?.revision === saved.revision && field?.read() === acknowledgement.input) {
            base = coverComparison(saved);
            field?.write(saved.coverUrl ?? '');
        }
        acknowledgement = null;
        if (!base && field?.read() === (saved.coverUrl ?? '')) base = coverComparison(saved);
    };

    /** A receipt has no current-state authority. Retain the submitted comparison when the input is newer. */
    const outcome = (result, attempt, historical) => {
        const { kind, instance, revision, coverBase, coverVersion } = JSON.parse(attempt.body);
        if (!attempt.draft || kind === 'share') return;
        if (historical && (!base || field?.read() !== attempt.draft.input))
            base = { instance, revision, coverBase, coverVersion };
        if (!historical && result.state === 'applied')
            acknowledgement = { revision: result.savedRevision, input: attempt.draft.input };
    };

    return { observe, render, outcome, get base() { return base; } };
};
