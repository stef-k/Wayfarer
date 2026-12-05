/** Reads the current asset, or verifies a current Location when a retired or legacy proof cannot locate it. */
const readCurrent = async (request, outcome, location, retired) => {
    if (outcome.asset) {
        try {
            const placement = await (await request('placement', { reference: outcome.asset })).json();
            if (placement.state === 'attached') return `Now at record ${placement.location.id} · ${placement.location.instant}.`;
            if (placement.state === 'not-attached') return 'Not attached.';
        } catch { /* The historical receipt is still valid. */ }
        if (!retired) return null;
    }
    const selected = location ?? outcome.location;
    if (selected == null) return null;
    try {
        const current = await (await request(`stop/${selected}`)).json();
        return current.stop?.id === selected ? 'Current placement unavailable. Current record checked.' : null;
    } catch { return null; }
};

/** Retains only the proof and operation before sending. History and current placement never modify an open draft. */
export const createTimelinePhotoRecovery = (request, storage, key, report, settled) => {
    let busy = false;

    const pending = () => {
        const value = storage.getItem(key);
        return value ? JSON.parse(value) : null;
    };

    /** A late receipt or placement read cannot settle a different retained proof. */
    const matches = attempt => {
        const current = pending();
        return current?.operation === attempt.operation && current.proof === attempt.proof;
    };

    /** Keep a retired attempt as a read gate until current information is available. */
    const finish = async (response, attempt, recovered, context, location) => {
        const outcome = response.status === 204 ? null : await response.json();
        if (!matches(attempt)) return;
        const retired = outcome?.state === 'unknown' && outcome.reason === 'receipt-retired';
        if (outcome?.operation !== attempt.operation || (!retired && !['applied', 'refused'].includes(outcome?.state))) {
            report('Save unconfirmed. Check the original save.', true);
            return;
        }
        const subject = outcome.location == null ? 'Original save' : `Original save at record ${outcome.location}`;
        const original = retired ? 'Original save outcome unknown. Its receipt was retired.'
            : outcome.state === 'applied' ? `${subject} was applied.`
            : outcome.reason === 'attempt-expired' ? `${subject} was refused because the attempt expired.`
            : `${subject} was refused. Reopen the photo to review current information.`;
        const needsRead = recovered || retired;
        const current = needsRead ? await readCurrent(request, outcome, location, retired) : null;
        if (!matches(attempt)) return;
        const blocked = retired && !current;
        if (!blocked) storage.removeItem(key);
        report(needsRead ? `${original} ${current ?? 'Current placement unavailable.'}` +
            (blocked ? ' Open a record and check again before editing.' : '') : original, blocked);
        if (!needsRead) settled(outcome, context);
    };

    return {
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
                report('Checking the original photo save…', true);
                await finish(await request('receipt', { reference: attempt.proof }), attempt, true, null, location);
            } catch {
                if (!attempt || matches(attempt)) report('Save unconfirmed. The original save could not be checked.', true);
            }
            finally { busy = false; }
        }
    };
};
