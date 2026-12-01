import { issueLifecycle, LifecycleError, lookupLifecycle, terminalLifecycle, writeLifecycle } from './lifecycleClient.js';
import { contract, framedDigest } from './lifecycleWire.js';
import { allPlanning, requirePlanningPreflight } from './planningPreflight.js';

/** Retains decoded fields and a file fingerprint. The selected File itself stays in memory. */
export async function prepareImport(account, token, file, mode, approval, send) {
    const values = new URLSearchParams({ receiptContract: contract });
    if (mode != null) values.set('mode', mode);
    if (approval) {
        values.set('targetTripId', approval.tripId);
        values.set('reviewToken', approval.token);
        for (const choice of approval.choices) values.append('choices', choice);
    }
    const input = { kind: 'kml-import', scope: [approval?.tripId ?? null], shape: 'multipart', body: values.toString() };
    const bytes = new Uint8Array(await file.arrayBuffer());
    const fileDigest = await framedDigest([bytes]);
    const permit = await issueLifecycle(account, token, input, send, bytes);
    return { version: 1, account, input, permit, fileDigest };
}

/** Rechecks the frozen replacement target against live Planning holds at dispatch. */
export async function checkImportScope(account, attempt, current) {
    const [target] = attempt.input.scope;
    if (target) {
        try { await requirePlanningPreflight(account, [[target, allPlanning]], current); }
        catch { throw new LifecycleError('held'); }
    }
    if (!current()) throw new LifecycleError('stale');
}

/** Explicit retry requires current unobserved evidence and the exact original file bytes. */
export async function retryImport(attempt, file, token, send, current) {
    const fileDigest = await framedDigest([new Uint8Array(await file.arrayBuffer())]);
    if (fileDigest !== attempt.fileDigest) throw new LifecycleError('file-mismatch');
    const observation = await lookupLifecycle(attempt.permit, send);
    if (terminalLifecycle(observation)) return observation;
    if (observation.state !== 'unobserved' || observation.futureEffects !== true) throw new LifecycleError('unknown', true);
    await checkImportScope(attempt.account, attempt, current);
    return writeLifecycle(attempt.permit, attempt.input, token, send, file);
}
