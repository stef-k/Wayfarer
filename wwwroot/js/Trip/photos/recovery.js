/** One per-tab attempt survives reload. Saving exact bytes locally is required before dispatch. */
export const photoRecovery = (request, key, report, onOutcome) => {
    let busy = false;
    let awaitingGallery = false;

    /** Reads the exact pending attempt without guessing from current gallery state. */
    const current = () => {
        const stored = sessionStorage.getItem(key);
        return stored ? JSON.parse(stored) : null;
    };

    /** A matching terminal outcome settles history only. The caller separately refreshes the gallery. */
    const settle = async (response, attempt, historical = false) => {
        const outcome = response.status === 204 ? null : await response.json();
        if (current()?.operation !== attempt.operation) return;
        // The current Trip photo endpoint serializes its outcome code as reason.
        const retired = outcome?.state === 'unknown' && (outcome.code ?? outcome.reason) === 'receipt-retired';
        if (outcome?.operation !== attempt.operation ||
            (!retired && !['applied', 'refused'].includes(outcome.state))) {
            report('Save unconfirmed. Check the original save before making another saved change.');
            return;
        }
        sessionStorage.removeItem(key);
        awaitingGallery = retired;
        onOutcome(outcome, attempt, historical);
    };

    /** Sends exactly once. Failure after persisting the attempt remains ambiguous. */
    const send = async (edit, draft = null) => {
        if (busy || awaitingGallery) return;
        busy = true;
        let dispatched = false;
        try {
            if (current()) {
                report('Save unconfirmed. Check the original save before making another saved change.');
                return;
            }
            report('Pending change…');
            const body = JSON.stringify(edit);
            const { proof } = await (await request('prepare', { method: 'POST', body })).json();
            if (typeof proof !== 'string' || !proof) throw new Error('Missing photo save permit');
            const attempt = { operation: edit.operation, body, proof, draft };
            sessionStorage.setItem(key, JSON.stringify(attempt));
            dispatched = true;
            await settle(await request('save', { method: 'POST', body, proof }), attempt);
        } catch {
            report(dispatched ? 'Save unconfirmed. Check the original save or reload this tab.' :
                'Could not prepare or keep this save. Nothing was sent.');
        } finally {
            busy = false;
        }
    };

    /** Lookup never retries the write and never synthesizes an outcome from a gallery refresh. */
    const check = async () => {
        if (busy) return;
        busy = true;
        try {
            const attempt = current();
            if (!attempt) return;
            report('Checking the original save…');
            await settle(await request('receipt', { proof: attempt.proof }), attempt, true);
        } catch {
            report('Save unconfirmed. The original save could not be checked.');
        } finally {
            busy = false;
        }
    };

    /** An explicit retry may dispatch only the retained bytes and proof for the visible lifetime. */
    const retry = async (instance) => {
        if (busy) return;
        busy = true;
        try {
            const attempt = current();
            if (!attempt) return;
            if (JSON.parse(attempt.body).instance !== instance) {
                report('Save unconfirmed. This attempt belongs to a previous target. Check the original save instead.');
                return;
            }
            report('Retrying the original save…');
            await settle(await request('save', { method: 'POST', body: attempt.body, proof: attempt.proof }), attempt, true);
        } catch {
            report('Save unconfirmed. The original save could not be confirmed.');
        } finally {
            busy = false;
        }
    };

    /** Only an accepted owner read started after retirement can release the new-write hold. */
    const galleryRefreshed = () => { awaitingGallery = false; };

    return { send, check, retry, galleryRefreshed, get awaitingGallery() { return awaitingGallery; } };
};
