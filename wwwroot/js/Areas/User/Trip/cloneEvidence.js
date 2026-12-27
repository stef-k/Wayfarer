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
export function utc(value) {
    if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?Z$/.test(value)) return false;
    const date = new Date(value);
    return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 19) === value.slice(0, 19);
}

// These observations never establish a recorded refusal, even on a client-error response.
const unresolvedCodes = new Set(['trip-attempt-in-flight', 'trip-attempt-awaiting-retirement']);
const refusalStatus = new Map([
    ['clone-attribution-invalid', 400], ['mutation-contention', 409], ['mutation-scope-unavailable', 404]
]);

/** Clone, Copy and Apply share completion bounds and mutually exclusive lifecycle envelopes. */
export function coherentLifecycle(value, status, lookup, correlation) {
    const clone = value.kind === 'clone';
    const { state, historicalOutcome, futureEffects, code, result, scope } = value;
    const selection = value.kind === 'copy' || value.kind === 'compose-apply';
    if (value.contract !== contract || value.adapter !== 'web' || typeof value.subjectId !== 'string' || !value.subjectId
        || !isLifecycleId(value.operationId) || !Array.isArray(scope) || !utc(value.executeBeforeUtc)
        || (clone || selection) && (scope.length !== (value.kind === 'copy' ? 2 : 1) || !scope.every(isLifecycleId))
        || !digest(value.requestDigest)) return false;
    const only = (...fields) => Object.keys(value).every(key => correlation.includes(key) ||
        ['state', 'historicalOutcome', 'futureEffects', ...fields].includes(key));
    if (state === 'terminalUnapplied') {
        // Domain validation and deletion can produce different client-error statuses.
        const direct = clone ? status === refusalStatus.get(code) : [400, 403, 404, 409, 422].includes(status);
        return typeof code === 'string' && !!code.trim() && !unresolvedCodes.has(code) && (!clone || refusalStatus.has(code)) &&
            (lookup ? status === 200 : direct && (code !== 'mutation-base-stale' || status === 409)) &&
            historicalOutcome === 'unapplied' && futureEffects === false && completed(value) &&
            only('code', 'completedAtUtc', 'receiptRetainUntilUtc');
    }
    if (status !== 200) return false;
    if (state === 'applied' || state === 'checkedNoOp') {
        if (!completed(value) || !only('completedAtUtc', 'receiptRetainUntilUtc', 'result', 'manifest')) return false;
        if (!clone) return selectionResult(value);
        if (result?.continuation !== 'edit') return false;
        if (state === 'checkedNoOp') return result.outcome === 'alreadyOwned' && !('manifest' in value) &&
            onlyFields(result, resultFields);
        return foreignClone(value);
    }
    if (historicalOutcome !== 'unknown' || !utc(value.observedAtUtc) || !only('observedAtUtc', 'code')) return false;
    if (state === 'unresolved') return futureEffects === null && unresolvedCodes.has(code);
    if ('code' in value) return false;
    return state === 'retired' ? lookup && futureEffects === false : state === 'unobserved' && futureEffects === true;
}

// Compare validated UTC strings at the full seven-digit precision of the wire.
const instant = value => value.slice(0, 19) + value.slice(20, -1).padEnd(7, '0');

/** History must outlive the execution window. Compare wire instants without consulting the browser clock. */
function completed({ completedAtUtc, executeBeforeUtc, receiptRetainUntilUtc }) {
    if (!utc(completedAtUtc) || !utc(receiptRetainUntilUtc)) return false;
    const deadline = instant(executeBeforeUtc);
    if (instant(completedAtUtc) >= deadline) return false;
    // The ledger retains receipts for at least 30 days after the deadline. Date.parse
    // drops sub-millisecond digits, so compare those separately at the boundary.
    const elapsed = Date.parse(receiptRetainUntilUtc) - Date.parse(executeBeforeUtc);
    const minimum = 30 * 86400000;
    return elapsed > minimum || elapsed === minimum && instant(receiptRetainUntilUtc).slice(-4) >= deadline.slice(-4);
}

// Format 1 shares the common lifecycle identity checks in evidenceFor.
const resultFields = ['format', 'outcome', 'tripId', 'continuation'];
const mappingFields = ['kind', 'source', 'sourceId', 'destinationId', 'decision', 'parentId', 'order', 'planning', 'route'];
const onlyFields = (value, fields) => Object.keys(value).every(key => fields.includes(key));
const digest = value => typeof value === 'string' && /^sha256:[0-9a-f]{64}$/.test(value);
// Display orders and manifest counts are Int32 in the server projection.
const int32 = value => Number.isInteger(value) && value >= -2147483648 && value <= 2147483647;
const rowsPerPage = 128;

/** A selection has exactly one effect projection. Paged effects are verified before settlement. */
function selectionResult({ kind, result, manifest }) {
    const identity = kind === 'copy' ? 'sourceTripId' : 'compositionId';
    if (result?.continuation !== 'none' || typeof result.mediaOmitted !== 'boolean' || !utc(result.updatedAtUtc) ||
        !onlyFields(result, [...resultFields, identity, 'mediaOmitted', 'updatedAtUtc', 'fallbackRegionId', 'effects']) ||
        ('fallbackRegionId' in result && !isLifecycleId(result.fallbackRegionId))) return false;
    if (manifest !== undefined) return !('effects' in result) && validManifest(manifest);
    // Historical effect families have different payloads but every row has a kind.
    return Array.isArray(result.effects) && result.effects.length <= rowsPerPage &&
        result.effects.every(row => typeof row?.kind === 'string' && row.kind.trim().length > 0);
}

/** Foreign Clone has no origin, workspace or owned Planning projection. */
function foreignClone(envelope) {
    const { result, scope } = envelope;
    if (result.outcome !== 'cloned' || result.tripId === scope[0] || !utc(result.updatedAtUtc) ||
        typeof result.mediaOmitted !== 'boolean' || result.keepOwnBasePlanning !== false || !digest(result.creditsDigest) ||
        ('fallbackRegionId' in result && !isLifecycleId(result.fallbackRegionId)) ||
        !onlyFields(result, [...resultFields, 'updatedAtUtc', 'mediaOmitted', 'keepOwnBasePlanning',
            'creditsDigest', 'fallbackRegionId', 'effects'])) return false;
    if ('manifest' in envelope) return !('effects' in result) && validManifest(envelope.manifest);
    const rows = result.effects;
    if (!Array.isArray(rows) || !rows.length || rows.length > rowsPerPage) return false;
    if (result.fallbackRegionId && !rows.some(row => row?.kind === 'region' && row.destinationId === result.fallbackRegionId))
        return false;
    const roots = rows.filter(row => row?.kind === 'trip');
    return roots.length === 1 && roots[0].sourceId === scope[0] && roots[0].destinationId === result.tripId &&
        rows.every(row => validEffect(row, result.tripId));
}

/** Page bytes and their aggregate digest are checked separately when retrieved. */
function validManifest(manifest) {
    return manifest?.format === 1 && onlyFields(manifest, ['format', 'rowCount', 'pageCount', 'digest']) &&
        int32(manifest.rowCount) && manifest.rowCount > rowsPerPage &&
        manifest.pageCount === Math.ceil(manifest.rowCount / rowsPerPage) && digest(manifest.digest);
}

/** Check the saved mapping shape without reconstructing the Trip graph or route geometry. */
function validEffect(row, destination) {
    if (row?.kind === 'tag') return row.effect === 'joined' && isLifecycleId(row.id) && onlyFields(row, ['kind', 'id', 'effect']);
    if (row?.source !== 'a' || row.decision !== 'included' || row.planning !== null ||
        !isLifecycleId(row.sourceId) || !isLifecycleId(row.destinationId) || !onlyFields(row, mappingFields)) return false;
    if (row.kind === 'trip') return row.parentId === null && row.order === null && row.route === null;
    if (row.kind === 'place' || row.kind === 'area') return isLifecycleId(row.parentId) &&
        (row.order === null || int32(row.order)) && row.route === null;
    if (row.parentId !== destination || !int32(row.order)) return false;
    if (row.kind === 'region') return row.route === null;
    const route = row.route;
    return row.kind === 'segment' && route?.id === row.destinationId && route.displayOrder === row.order &&
        Array.isArray(route.anchors) && Array.isArray(route.waypoints) &&
        (route.route?.storedDigest === null || digest(route.route?.storedDigest)) &&
        (route.route.effectiveDigest === null || digest(route.route.effectiveDigest));
}
