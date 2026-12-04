/** Retains only the proof and operation before sending. History and current placement never modify an open draft. */
export const createTimelinePhotoRecovery = (request, storage, key, report, settled) => {
    let busy = false;

    const pending = () => {
        const value = storage.getItem(key);
        return value ? JSON.parse(value) : null;
    };

    const finish = async (response, attempt, recovered, context) => {
        const outcome = response.status === 204 ? null : await response.json();
        if (pending()?.operation !== attempt.operation) return;
        if (outcome?.operation !== attempt.operation || !['applied', 'refused'].includes(outcome.state)) {
            report('Save unconfirmed. Check the original save.');
            return;
        }
        storage.removeItem(key);
        const original = outcome.state === 'applied'
            ? `Original save at record ${outcome.location} was applied.`
            : `Original save at record ${outcome.location} was refused. Reopen the photo to review current information.`;
        report(original);
        if (!recovered) { settled(outcome, context); return; }
        try {
            const placement = await (await request('placement', { reference: outcome.asset })).json();
            const now = placement.state === 'attached' ? `Now at record ${placement.location.id} · ${placement.location.instant}`
                : placement.state === 'not-attached' ? 'Not attached' : 'Current placement unavailable';
            report(`${original} ${now}.`);
        } catch { report(`${original} Current placement unavailable.`); }
    };

    return {
        async send(review, consent = false, context) {
            if (busy) return;
            busy = true;
            let retained = false;
            try {
                if (pending()) { report('Save unconfirmed. Check the original save first.'); return; }
                const operation = crypto.randomUUID();
                const body = JSON.stringify({ operation, review, confirmIndexed: consent, showPublic: consent });
                const { proof } = await (await request('prepare', { body })).json();
                if (!proof) throw new Error('Missing proof');
                const attempt = { proof, operation };
                storage.setItem(key, JSON.stringify(attempt));
                retained = true;
                await finish(await request('save', { body, reference: proof }), attempt, false, context);
            } catch {
                report(retained ? 'Save unconfirmed. Check the original save.' : 'Could not prepare or retain this save. Nothing was sent.');
            } finally { busy = false; }
        },
        async check() {
            if (busy) return;
            busy = true;
            try {
                const attempt = pending();
                if (!attempt) return;
                report('Save unconfirmed. Checking the original save…');
                await finish(await request('receipt', { reference: attempt.proof }), attempt, true);
            } catch { report('Save unconfirmed. The original save could not be checked.'); }
            finally { busy = false; }
        }
    };
};
