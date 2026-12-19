import { contract, isLifecycleId } from './lifecycleWire.js';

/** Scan quoted tokens and object boundaries before JSON.parse loses duplicate (even escaped) names. */
export async function readCloneJson(reply) {
    const raw = new TextDecoder('utf-8', { fatal: true }).decode(await reply.arrayBuffer());
    const objects = [];
    for (const [token] of raw.matchAll(/"(?:[^"\\]|\\.)*"\s*:?|[{}]/g)) {
        if (token === '{') objects.push(new Set());
        else if (token === '}') objects.pop();
        else if (token.endsWith(':')) {
            const key = JSON.parse(token.slice(0, -1));
            const keys = objects.at(-1);
            if (!keys || keys.has(key)) return null;
            keys.add(key);
        }
    }
    return JSON.parse(raw);
}

/** Require the server UTC shape and reject dates JavaScript would normalize into another day. */
function utc(value) {
    if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?Z$/.test(value)) return false;
    const date = new Date(value);
    return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 19) === value.slice(0, 19);
}

const refusalStatus = new Map([
    ['clone-attribution-invalid', 400], ['mutation-contention', 409], ['mutation-scope-unavailable', 404]
]);

/** Validate the Web Clone variants after exact echo comparison and before any custody change. */
export function coherentClone(value, status, lookup, correlation) {
    const { state, historicalOutcome, futureEffects, code, result, scope } = value;
    if (value.contract !== contract || value.adapter !== 'web' || !value.subjectId || !isLifecycleId(value.operationId)
        || !Array.isArray(scope) || scope.length !== 1 || !isLifecycleId(scope[0]) || !utc(value.executeBeforeUtc)
        || !/^sha256:[0-9a-f]{64}$/.test(value.requestDigest)) return false;
    const only = (...fields) => Object.keys(value).every(key => correlation.includes(key) ||
        ['state', 'historicalOutcome', 'futureEffects', ...fields].includes(key));
    if (state === 'terminalUnapplied') {
        return refusalStatus.has(code) && status === (lookup ? 200 : refusalStatus.get(code)) &&
            historicalOutcome === 'unapplied' && futureEffects === false && completed(value) &&
            only('code', 'completedAtUtc', 'receiptRetainUntilUtc');
    }
    if (status !== 200) return false;
    if (state === 'applied' || state === 'checkedNoOp') {
        if (!completed(value) || !only('completedAtUtc', 'receiptRetainUntilUtc', 'result', 'manifest')) return false;
        if (state === 'checkedNoOp') return result?.outcome === 'alreadyOwned' && result.continuation === 'edit' && !('manifest' in value || 'effects' in result);
        return result?.outcome === 'cloned' && result.tripId !== scope[0] && result.continuation === 'edit' &&
            typeof result.mediaOmitted === 'boolean' && /^sha256:[0-9a-f]{64}$/.test(result.creditsDigest) &&
            ('effects' in result ? Array.isArray(result.effects) && result.effects.length > 0 && !('manifest' in value)
                : value.manifest?.format === 1 && Number.isSafeInteger(value.manifest.rowCount) && value.manifest.rowCount > 128 &&
                    value.manifest.pageCount === Math.ceil(value.manifest.rowCount / 128) && /^sha256:[0-9a-f]{64}$/.test(value.manifest.digest));
    }
    if (historicalOutcome !== 'unknown' || !utc(value.observedAtUtc) || !only('observedAtUtc', 'code')) return false;
    if (state === 'unresolved') return futureEffects === null && ['trip-attempt-in-flight', 'trip-attempt-awaiting-retirement'].includes(code);
    if ('code' in value) return false;
    return state === 'retired' ? lookup && futureEffects === false : state === 'unobserved' && futureEffects === true;
}

/** Completion and retention are paired terminal facts, never observation timestamps. */
function completed(value) {
    return !('observedAtUtc' in value) && utc(value.completedAtUtc) && utc(value.receiptRetainUntilUtc) &&
        Date.parse(value.receiptRetainUntilUtc) > Date.parse(value.completedAtUtc);
}
