import { capability, consumeCapability } from './tripReplacement.js';
import { coherentClone, readCloneJson, utc } from './cloneEvidence.js';
import { message } from '../../../localization/messages.js';
import { contract, framedDigest, isLifecycleId, lifecycleForm, proofHeader, requestDigest } from './lifecycleWire.js';
import { captureLifecycleScopes, LifecycleCustodyError, reserveLifecycle, settleLifecycle } from './lifecycleCustody.js';

const kinds = {
    'trip-create': ['created'], 'trip-delete': ['deleted'], clone: ['cloned', 'alreadyOwned'],
    version: ['versionCreated'], 'compose-start': ['compositionStarted'], 'compose-apply': ['compositionApplied'],
    'compose-finish': ['finished'], copy: ['copied'], 'kml-import': ['importCreated', 'importReplaced', 'duplicate']
};
const correlation = ['contract', 'adapter', 'subjectId', 'kind', 'scope', 'requestDigest', 'operationId', 'executeBeforeUtc'];
const root = kind => `/api/trip-lifecycle/web/${kind}`;
const same = (left, right) => JSON.stringify(left) === JSON.stringify(right);
const saved = evidence => evidence.state === 'applied' || evidence.state === 'checkedNoOp';
const time = value => typeof value === 'string' && Number.isFinite(Date.parse(value));
const fetchOptions = { credentials: 'same-origin', cache: 'no-store', redirect: 'error' };

/** A known-unsent failure can be corrected without first recovering a write. */
export class LifecycleError extends Error {
    constructor(code, sent = false) { super(code); this.code = code; this.sent = sent; }
}

/** Preserves actionable feedback without displaying request or proof data. */
export function lifecycleMessage(error) {
    switch (error?.code ?? error?.message) {
        case 'photo_loss_web_review_required': return 'Review this action in Wayfarer Web.';
        case 'photo_loss_review_stale': return 'The saved photos changed. Review the current deletion preview.';
        case 'clone-attribution-invalid': return message('Shell.CloneCreditsInvalid', 'No copy was created. Wayfarer can’t include all required credits for this Trip.');
        case 'stale': return message('Editor.LifecycleDraftChanged', 'Your choices changed before sending. Review them and submit again.');
        case 'attempt-held': return message('Editor.LifecycleUnconfirmed', 'The Trip save is unconfirmed. Use Save Recovery to check its outcome.');
        case 'held': return message('Editor.PlanningPreflightHeld', 'Check server for the earlier Planning save and verify your current Trip before trying again.');
        case 'authority': return message('Editor.LifecycleSessionUnavailable', 'Sign in again with access to this action. Your choices are retained.');
        case 'unavailable': return message('Editor.LifecycleTargetUnavailable', 'The Trip or comparison is unavailable. Check your access and review the current selection.');
        case 'unsupported': return message('Editor.LifecycleUpgradeRequired', 'Protected Trip saves are unavailable on this deployment. Reload after the upgrade completes.');
        case 'storage': return message('Editor.LifecycleStorageUnavailable', 'Trip save storage is unavailable. Check browser storage and try again.');
        case 'mutation-base-stale': case 'mutation-scope-stale': case 'composition-closed': case 'refused': return message('Editor.LifecycleRefused', 'The earlier action was refused. Review current values before submitting again.');
        default: return message('Editor.LifecycleUnconfirmed', 'The Trip save is unconfirmed. Use Save Recovery to check its outcome.');
    }
}

/** Makes a single credentialed request and classifies only its outer HTTP result. */
async function request(send, url, init, sending = false) {
    let reply;
    try { reply = await send(url, { ...fetchOptions, ...init }); }
    catch { throw new LifecycleError(sending ? 'unknown' : 'unavailable', sending); }
    if (reply.redirected) throw new LifecycleError('authority', sending);
    return reply;
}

/** Checks every issue correlation before allowing it to be retained or sent. */
export async function issueLifecycle(account, token, input, send = fetch, fileBytes) {
    if (!account || !token) throw new LifecycleError('authority');
    const check = input.shape === 'json' ? capability(input.kind, JSON.parse(input.body)) : {};
    const requestHash = await requestDigest(account, input, fileBytes);
    const reply = await request(send, root(input.kind) + '/operations', {
        method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({ contract, scope: input.scope, requestDigest: requestHash, ...check })
    });
    const raw = check.replacementCheck ? await reply.clone().text() : '';
    const permit = await (input.kind === 'clone' || check.replacementCheck ? readCloneJson(reply) : reply.json()).catch(() => null);
    if (!reply.ok) {
        if (permit?.code === 'trip-write-upgrade-required') throw new LifecycleError('unsupported');
        if (reply.status === 401 || reply.status === 403) throw new LifecycleError('authority');
        if (reply.status === 404) throw new LifecycleError('unavailable');
        throw new LifecycleError('refused');
    }
    if (check.replacementCheck) {
        if (!permit || reply.status !== 200 || Object.keys(permit).length !== correlation.length + 2 ||
            !utc(permit.executeBeforeUtc)) throw new LifecycleError('unsupported');
        consumeCapability(raw, permit);
    }
    const identity = { contract, subjectId: account, adapter: 'web', kind: input.kind, scope: input.scope, requestDigest: requestHash };
    if (!permit || !Object.keys(identity).every(key => same(permit[key], identity[key])) || !isLifecycleId(permit.operationId)
        || !time(permit.executeBeforeUtc) || typeof permit.proof !== 'string' || !permit.proof || permit.proof.length > 4096)
        throw new LifecycleError('unavailable');
    return Object.fromEntries([...correlation, 'proof'].map(key => [key, permit[key]]));
}

/** Accepts historical identity and effect-bearing result only for the exact submitted attempt. */
async function evidenceFor(reply, permit, lookup = false) {
    if (reply.status >= 500) throw new LifecycleError('unknown', true);
    const clone = permit.kind === 'clone';
    const selection = ['copy', 'compose-apply'].includes(permit.kind);
    const value = await (clone || selection ? readCloneJson(reply) : reply.json()).catch(() => null);
    if (!value || !correlation.every(key => same(value[key], permit[key]))) throw new LifecycleError('unknown', true);
    if (clone && !coherentClone(value, reply.status, lookup, correlation)) throw new LifecycleError('unknown', true);
    if (selection && value.state === 'retired' && (!lookup || reply.status !== 200 ||
        Object.keys(value).length !== correlation.length + 4 || value.historicalOutcome !== 'unknown' ||
        value.futureEffects !== false || !utc(value.observedAtUtc))) throw new LifecycleError('unknown', true);
    if (saved(value)) {
        const result = value.result;
        if (value.futureEffects !== false || value.historicalOutcome !== value.state || !time(value.completedAtUtc)
            || result?.format !== 1 || !kinds[permit.kind]?.includes(result.outcome) || !isLifecycleId(result.tripId)
            || !matchesResultScope(result, permit)) throw new LifecycleError('unknown', true);
    } else if (!['terminalUnapplied', 'retired', 'unresolved', 'unobserved'].includes(value.state)) {
        throw new LifecycleError('unknown', true);
    }
    return value;
}

/** Checks result scope where the wire identifies an existing root or workspace. */
function matchesResultScope(result, { kind, scope }) {
    switch (kind) {
        case 'trip-delete': return result.tripId === scope[0] && result.tripInstanceId === scope[1];
        case 'compose-start': return isLifecycleId(result.compositionId);
        case 'compose-apply': case 'compose-finish': return result.compositionId === scope[0];
        case 'copy': return result.sourceTripId === scope[0] && result.tripId === scope[1];
        case 'clone': return result.outcome !== 'alreadyOwned' || result.tripId === scope[0];
        case 'kml-import': return scope[0] === null || result.tripId === scope[0];
        default: return true;
    }
}

/** Dispatches the original bytes with a fresh current antiforgery header. */
export async function writeLifecycle(permit, input, token, send = fetch, file = null) {
    const headers = { RequestVerificationToken: token, [proofHeader]: permit.proof };
    let body = input.body;
    if (input.shape === 'multipart') {
        body = new FormData();
        for (const [field, value] of new URLSearchParams(input.body)) body.append(field, value);
        body.append('file', file);
    } else headers['Content-Type'] = input.shape === 'json' ? 'application/json' : 'application/x-www-form-urlencoded';
    const reply = await request(send, root(input.kind) + '/write', { method: 'POST', headers, body }, true);
    const evidence = await evidenceFor(reply, permit);
    if (saved(evidence) && !reply.ok) throw new LifecycleError('unknown', true);
    return evidence;
}

/** Looks up only historical evidence and supports reads after role or destination changes. */
export async function lookupLifecycle(permit, send = fetch) {
    const reply = await request(send, lookupUrl(permit), { headers: { [proofHeader]: permit.proof } });
    if (!reply.ok) throw new LifecycleError(reply.status === 401 || reply.status === 403 ? 'authority' : 'unknown', true);
    return evidenceFor(reply, permit, true);
}

const lookupUrl = permit => `${root(permit.kind)}/operations/${permit.operationId}`;

/** A manifest is displayable only after hashing the original ordered page bytes. */
export async function lifecycleEffects(permit, evidence, send = fetch) {
    if (!evidence.manifest) return evidence.result?.effects ?? [];
    const { format, pageCount, rowCount, digest } = evidence.manifest;
    if (format !== 1 || !Number.isSafeInteger(rowCount) || rowCount <= 128 || pageCount !== Math.ceil(rowCount / 128))
        throw new LifecycleError('unknown', true);
    const pages = [];
    for (let page = 0; page < pageCount; page++) {
        const response = await request(send, `${lookupUrl(permit)}?page=${page}`, { headers: { [proofHeader]: permit.proof } });
        if (!response.ok) throw new LifecycleError('unknown', true);
        pages.push(new Uint8Array(await response.arrayBuffer()));
    }
    if (await framedDigest(['trip-lifecycle-effects-1', ...pages]) !== digest) throw new LifecycleError('unknown', true);
    const rows = pages.flatMap(page => {
        const parsed = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(page));
        if (!Array.isArray(parsed)) throw new LifecycleError('unknown', true);
        return parsed;
    });
    if (rows.length !== rowCount) throw new LifecycleError('unknown', true);
    return rows;
}

/** Settles only evidence that proves there can be no future effects from the exact invocation. */
export const terminalLifecycle = evidence => evidence.futureEffects === false &&
    (saved(evidence) || evidence.state === 'terminalUnapplied' && evidence.historicalOutcome === 'unapplied');

/** Saves the immutable request and reserves every participating scope before first dispatch.
 * @param {{ account: string, token: string, input: {kind: string, scope: (string|null)[], shape: string, body: string},
 * current: () => boolean, reviewed?: Record<string, string>, generation?: string, draftSlot?: string, retireDraft?: boolean, resultTripId?: string, scopes?: [string, string[]][], send?: typeof fetch }} submission
 */
export async function submitLifecycle({ account, token, input, current, generation = '', draftSlot, retireDraft = true, resultTripId, scopes = [], reviewed, send = fetch }) {
    if (!current()) throw new LifecycleError('stale');
    const scopeGenerations = scopes.length ? await captureLifecycleScopes(account, scopes)
        .catch(error => { throw new LifecycleError(error instanceof LifecycleCustodyError ? error.message : 'storage'); }) : {};
    if (!current() || reviewed && Object.entries(reviewed).some(([trip, revision]) => scopeGenerations[trip] !== revision))
        throw new LifecycleError('stale');
    const permit = await issueLifecycle(account, token, input, send);
    const attempt = { account, operationId: permit.operationId, input, generation, draftSlot, retireDraft, permit, scopes, scopeGenerations, resultTripId,
        slot: JSON.stringify([input.kind, input.scope]) };
    try { await reserveLifecycle(attempt, current); }
    catch (error) { throw new LifecycleError(error instanceof LifecycleCustodyError ? error.message : 'storage'); }
    if (!current()) {
        await settleLifecycle(attempt);
        throw new LifecycleError('stale');
    }
    return sendRetainedLifecycle(attempt, token, send);
}

/** Binds captured workspace C independently of the signed workspace scope. */
export function requireResultTrip(attempt, evidence) {
    if (attempt.resultTripId && evidence.result && evidence.result.tripId !== attempt.resultTripId)
        throw new LifecycleError('unknown', true);
}

/** Publication of a terminal result never changes any newer form or comparison draft. */
export async function sendRetainedLifecycle(attempt, token, send = fetch) {
    const evidence = await writeLifecycle(attempt.permit, attempt.input, token, send);
    requireResultTrip(attempt, evidence);
    if (terminalLifecycle(evidence)) {
        if (evidence.manifest && ['compose-apply', 'copy'].includes(attempt.permit.kind))
            await lifecycleEffects(attempt.permit, evidence, send);
        const transition = await settleLifecycle(attempt, evidence).catch(() => { throw new LifecycleError('storage', true); });
        window.dispatchEvent(new Event('trip-lifecycle-change'));
        if (saved(evidence)) return transition ? { ...evidence.result, transition } : evidence.result;
        throw new LifecycleError(evidence.code ?? 'refused');
    }
    throw new LifecycleError('unknown', true);
}

/** Fetches the root instance before showing the user's deletion confirmation. */
export async function confirmTripInstance(id, send = fetch) {
    if (!isLifecycleId(id)) throw new LifecycleError('unavailable');
    const reply = await request(send, `/User/Trip/DeleteConfirmation/${id}`);
    if (reply.status === 401 || reply.status === 403) throw new LifecycleError('authority');
    const value = reply.ok ? await reply.json().catch(() => null) : null;
    if (value?.id !== id || !isLifecycleId(value.tripInstanceId)) throw new LifecycleError('unavailable');
    return value;
}

/** Freezes the confirmed root identity and the caller's intended continuation. */
export function deleteInput(id, tripInstanceId, returnMode, photoLossToken = '') {
    const fields = new URLSearchParams({ id, tripInstanceId, returnMode });
    if (photoLossToken) fields.set('photoLossToken', photoLossToken);
    return lifecycleForm('trip-delete', fields, [id, tripInstanceId]);
}

/** Text only. The caller renders this with the existing confirmation's escaping rules. */
export function photoLossMessage(loss) {
    return Array.isArray(loss) && loss.length ? ` This removes saved media: ${loss.join('; ')}.` : '';
}
