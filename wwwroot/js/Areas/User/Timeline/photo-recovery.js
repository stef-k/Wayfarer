/** Only proofs without an asset can use a record read in place of exact asset placement. */
const readCurrent = async (request, outcome, location, retired) => {
    if (outcome.asset) {
        try {
            const response = await request('placement', { reference: outcome.asset });
            if (!response.ok) return null;
            const placement = await response.json();
            if (placement.state === 'attached' && Number.isInteger(placement.location?.id) && placement.location.instant)
                return `Now at record ${placement.location.id} · ${placement.location.instant}.`;
            if (placement.state === 'not-attached') return 'Not attached.';
        } catch { /* The historical receipt is still valid. */ }
        return null;
    }
    if (!retired) return null;
    const selected = location ?? outcome.location;
    if (selected == null) return null;
    try {
        const response = await request(`stop/${selected}`);
        if (!response.ok) return null;
        const current = await response.json();
        return current.stop?.id === selected ? 'Current placement unavailable. Current record checked.' : null;
    } catch { return null; }
};

/** Recovery messages describe historical facts, never infer them from placement. */
const describeOutcome = (outcome, retired) => {
    if (retired) return 'Original save outcome unknown. Its receipt was retired.';
    const subject = outcome.location == null ? 'Original save' : `Original save at record ${outcome.location}`;
    if (outcome.state === 'applied') return `${subject} was applied.`;
    if (outcome.reason === 'attempt-expired') return `${subject} was refused because the attempt expired.`;
    return `${subject} was refused. Reopen the photo to review current information.`;
};

/** Retains only the proof and operation before sending. History and current placement never modify an open draft. */
export const createTimelinePhotoRecovery = (request, storage, key, report, settled) => {
    let busy = false;
    let history;

    const pending = () => {
        const value = storage.getItem(key);
        return value ? JSON.parse(value) : null;
    };

    /** A late receipt or placement read cannot settle a different retained proof. */
    const matches = attempt => {
        const current = pending();
        return current?.operation === attempt.operation && current.proof === attempt.proof;
    };

    /** A later failed check cannot erase a known outcome for the same attempt. */
    const reportCheck = (attempt, text) => report(
        history && history.proof === attempt?.proof && history.operation === attempt?.operation
            ? `${history.text} ${text}` : text, true);

    /** Keep a retired attempt as a read gate until current information is available. */
    const finish = async (response, attempt, recovered, context, location) => {
        const outcome = response.ok && response.status !== 204 ? await response.json() : null;
        if (!matches(attempt)) return;
        const retired = outcome?.state === 'unknown' && outcome.reason === 'receipt-retired';
        if (outcome?.operation !== attempt.operation || (!retired && !['applied', 'refused'].includes(outcome?.state))) {
            reportCheck(attempt, 'Save unconfirmed. Check the original save.');
            return;
        }
        const original = describeOutcome(outcome, retired);
        const needsRead = recovered || retired;
        if (needsRead) {
            history = { ...attempt, text: original };
            reportCheck(attempt, 'Checking current placement…');
        }
        const current = needsRead ? await readCurrent(request, outcome, location, retired) : null;
        if (!matches(attempt)) return;
        const blocked = retired && !current;
        if (!blocked) {
            storage.removeItem(key);
            history = null;
        }
        report(needsRead ? `${original} ${current ?? 'Current placement unavailable.'}` +
            (blocked ? (outcome.asset ? ' Check again before editing.' : ' Open a record and check again before editing.') : '') : original, blocked);
        if (!needsRead) settled(outcome, context);
    };

    return {
        /** Check before requesting a review as well as before dispatching its save. */
        blocked: () => busy || !!pending(),
        async send(review, consent = false, context) {
            if (busy) return;
            busy = true;
            let attempt;
            try {
                if (pending()) return;
                const operation = crypto.randomUUID();
                const body = JSON.stringify({ operation, review, confirmIndexed: consent, showPublic: consent });
                const { proof } = await (await request('prepare', { body })).json();
                if (!proof) throw new Error('Missing proof');
                if (pending()) return;
                attempt = { proof, operation };
                storage.setItem(key, JSON.stringify(attempt));
                await finish(await request('save', { body, reference: proof }), attempt, false, context, context?.location);
            } catch {
                if (attempt && matches(attempt)) report('Save unconfirmed. Check the original save.', true);
                else if (!pending()) report('Could not prepare or retain this save. Nothing was sent.');
            } finally { busy = false; }
        },
        async check(location) {
            if (busy) return;
            busy = true;
            let attempt;
            try {
                attempt = pending();
                if (!attempt) return;
                reportCheck(attempt, 'Checking the original photo save…');
                await finish(await request('receipt', { reference: attempt.proof }), attempt, true, null, location);
            } catch {
                if (!attempt || matches(attempt)) reportCheck(attempt, 'Save unconfirmed. The original save could not be checked.');
            }
            finally { busy = false; }
        }
    };
};
