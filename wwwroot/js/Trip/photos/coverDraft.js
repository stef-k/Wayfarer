/** A cover comparison carries the lifetime, gallery revision and authored source version together. */
const comparison = (state) => ({
    instance: state.instance, revision: state.revision, coverVersion: state.coverVersion, coverBase: state.coverUrl ?? null
});

/** Keeps the current saved source separate from the comparison used by a local cover draft. */
export const coverDraftState = (root, field) => {
    const current = root.querySelector('[data-cover-current]');
    const review = root.querySelector('[data-cover-review]');
    let saved;
    let base;
    let acknowledgement;

    /** A reachable review action does not write or change the form input. */
    const render = (held) => {
        review.hidden = !saved || (base?.instance === saved.instance && base?.revision === saved.revision &&
            base?.coverVersion === saved.coverVersion && base?.coverBase === (saved.coverUrl ?? null));
        review.disabled = held;
    };
    review.addEventListener('click', () => {
        if (!saved) return;
        base = comparison(saved);
        render(false);
    });

    /** A read can initialize a clean field, but never silently rebase a draft or an attempt. */
    const observe = (value) => {
        saved = value;
        current.textContent = saved.photos.length ? 'Saved cover — Immich photo' :
            saved.coverUrl ? `Saved cover — Image URL: ${saved.coverUrl}` : 'Saved cover — No cover';
        current.hidden = false;
        if (acknowledgement?.revision === saved.revision && field?.read() === acknowledgement.input) {
            base = comparison(saved);
            field?.write(saved.coverUrl ?? '');
        }
        acknowledgement = null;
        if (!base && field?.read() === (saved.coverUrl ?? '')) base = comparison(saved);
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
