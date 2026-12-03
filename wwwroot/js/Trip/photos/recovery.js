/** One per-tab attempt survives reload. Saving exact bytes locally is required before dispatch. */
export const photoRecovery = (request, key, report, onOutcome) => {
    let busy = false;

    /** Reads the exact pending attempt without guessing from current gallery state. */
    const current = () => {
        const stored = sessionStorage.getItem(key);
        return stored ? JSON.parse(stored) : null;
    };

    /** A matching terminal outcome settles history only. The caller separately refreshes the gallery. */
    const settle = async (response, attempt) => {
        const outcome = response.status === 204 ? null : await response.json();
        if (outcome?.operation === attempt.operation && outcome.state === 'unknown') {
            report('Save result is no longer retained. The current gallery cannot confirm that save.');
            return;
        }
        if (!outcome || outcome.operation !== attempt.operation ||
            !['applied', 'refused'].includes(outcome.state)) {
            report('Save unconfirmed. Check the original save before making another saved change.');
            return;
        }
        sessionStorage.removeItem(key);
        onOutcome(outcome, attempt);
    };

    /** Sends exactly once. Failure after persisting the attempt remains ambiguous. */
    const send = async (edit, draft = null) => {
        if (busy) return;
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
            await settle(await request('receipt', { proof: attempt.proof }), attempt);
        } catch {
            report('Save unconfirmed. The original save could not be checked.');
        } finally {
            busy = false;
        }
    };

    /** Only an explicit retry can dispatch the retained bytes and proof again. */
    const retry = async () => {
        if (busy) return;
        busy = true;
        try {
            const attempt = current();
            if (!attempt) return;
            report('Retrying the original save…');
            await settle(await request('save', { method: 'POST', body: attempt.body, proof: attempt.proof }), attempt);
        } catch {
            report('Save unconfirmed. The original save could not be confirmed.');
        } finally {
            busy = false;
        }
    };

    return { send, check, retry };
};
