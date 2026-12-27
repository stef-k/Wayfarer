import { capability, consumeCapability } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import type { Evidence } from './receiptApi';
import { keysAre, rejectDuplicateMembers } from './receiptV2';
import { digest, object, utc, validStructureResult } from './receiptStructureResults';
import { clearRouteHeader, contractOf, isId, segmentContract, structureRoute, type StructureRoute, type Target } from './structureRoutes';

const fields = ['contract', 'subjectId', 'adapter', 'kind', 'tripId', 'target', 'requestDigest', 'operationId', 'executeBeforeUtc'] as const;
const header = 'X-Wayfarer-Trip-Attempt';
export type StructurePermit = Omit<Record<typeof fields[number], string>, 'target'> & { target: Target; proof: string };
export type StructureDispatch = { permit: StructurePermit; route: StructureRoute; body: string; clearHeader?: string };

const refusals: Readonly<Record<string, number>> = {
  'planning-request-invalid': 400, 'planning-value-invalid': 400, 'mutation-request-invalid': 400, 'region-deletion-request-invalid': 400, 'place-deletion-request-invalid': 400,
  'mutation-region-protected': 403, 'mutation-operation-forbidden': 403, 'mutation-scope-unavailable': 404,
  'mutation-base-stale': 409, 'mutation-scope-stale': 409, 'mutation-dependency-stale': 409,
  'photo_loss_web_review_required': 409, 'mutation-contention': 409, 'mutation-review-required': 409, 'region-deletion-preview-stale': 409,
  'place-deletion-preview-stale': 409, 'area-deletion-preview-stale': 409, 'unassigned_region_conflict': 409, 'region-cover-action-required': 409,
  'segment-deletion-preview-stale': 409, 'segment-route-clear-confirmation-stale': 409,
  'route-proposal-stale': 409, 'route-proposal-invalid-or-expired': 409, 'segment-duration-unavailable': 409
};

const headers = (token: string): Record<string, string> => ({
  Accept: 'application/json', 'Content-Type': 'application/json', RequestVerificationToken: token
});

/** Frames the contract, typed target and the precise UTF-8 request. */
async function requestDigest(account: string, tripId: string, route: StructureRoute, body: string, clear?: string): Promise<string> {
  const encoder = new TextEncoder();
  const contract = contractOf(route);
  const values = [contract, route.kind, 'web', account, tripId, route.target.type, route.target.id, body];
  if (contract === segmentContract) values.push(clear ?? '');
  const frames = values.map(value => encoder.encode(value));
  const bytes = new Uint8Array(frames.reduce((length, frame) => length + 4 + frame.length, 0));
  const view = new DataView(bytes.buffer);
  let offset = 0;
  for (const frame of frames) {
    view.setUint32(offset, frame.length);
    bytes.set(frame, offset + 4);
    offset += 4 + frame.length;
  }
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  return 'sha256:' + Array.from(digest, value => value.toString(16).padStart(2, '0')).join('');
}

/** Parses the full nested wire object with exact decoded member names. */
async function read(response: Response, checked = false): Promise<Record<string, unknown>> {
  const raw = await response.text();
  rejectDuplicateMembers(raw, false);
  const parsed: unknown = JSON.parse(raw);
  if (!object(parsed)) throw new Error('Invalid typed Trip receipt');
  if (checked) consumeCapability(raw, parsed);
  return parsed;
}

const sameTarget = (value: unknown, target: Target): boolean =>
  object(value) && keysAre(value, ['type', 'id']) && value.type === target.type && value.id === target.id;

/** Requests a permit for the already frozen typed payload. */
export async function issueStructure(route: StructureRoute, account: string, tripId: string, token: string,
  payload: object, clearHeader?: string): Promise<StructureDispatch> {
  const contract = contractOf(route);
  if (clearHeader !== undefined && (route.kind !== 'segment-save' || !/^[A-Za-z0-9_-]+$/u.test(clearHeader)))
    throw new Error('Invalid route clear confirmation.');
  const check = capability(route.kind, payload);
  const body = JSON.stringify({ receiptContract: contract, ...payload });
  const digest = await requestDigest(account, tripId, route, body, clearHeader);
  const response = await fetch(route.path + '/operations', { method: 'POST', credentials: 'same-origin', cache: 'no-store', redirect: 'error',
    headers: headers(token), body: JSON.stringify({ contract, requestDigest: digest, ...check }) });
  if (response.status !== 200 || response.redirected) throw new Error('Protected Trip save is unavailable. Keep your draft and reload.');
  const permit = await read(response, !!check.replacementCheck);
  if (!keysAre(permit, [...fields, 'proof']) || permit.contract !== contract || permit.subjectId !== account ||
      permit.tripId !== tripId || permit.adapter !== 'web' || permit.kind !== route.kind || !sameTarget(permit.target, route.target) ||
      permit.requestDigest !== digest || !isId(permit.operationId) || !utc(permit.executeBeforeUtc) ||
      typeof permit.proof !== 'string' || !/^[A-Za-z0-9_-]{1,4096}$/u.test(permit.proof))
    throw new Error('Invalid typed Trip permit');
  return { route, permit: permit as StructurePermit, body, ...(clearHeader !== undefined ? { clearHeader } : {}) };
}

/** Reconstructs the literal route from retained identity and refuses an edited stored path. */
function verifyRoute(endpoint: string, dispatch: StructureDispatch): StructureRoute {
  const { permit, route } = dispatch;
  const current = structureRoute(endpoint, permit.tripId, permit.kind, permit.target);
  if (permit.contract !== contractOf(current) || permit.adapter !== 'web' || current.path !== route.path ||
      current.method !== route.method || current.kind !== route.kind || !sameTarget(route.target, permit.target))
    throw new Error('Uncorrelated retained Trip attempt');
  return current;
}

/** Identifies an aborted local handoff before fetch was invoked. */
export class KnownUnsentStructure extends Error {}

/** Sends the reserved request, checking live form state synchronously immediately before fetch. */
export async function sendStructure(endpoint: string, token: string, dispatch: StructureDispatch,
  current: () => boolean = () => true): Promise<Evidence> {
  const { path, method } = verifyRoute(endpoint, dispatch);
  const requestHeaders: Record<string, string> = { ...headers(token), [header]: dispatch.permit.proof };
  if (dispatch.clearHeader !== undefined) requestHeaders[clearRouteHeader] = dispatch.clearHeader;
  const init: RequestInit = { method, credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: requestHeaders, body: dispatch.body };
  if (!current()) throw new KnownUnsentStructure();
  const response = await fetch(path, init);
  return readEvidence(response, dispatch, false);
}

/** Looks up history with the retained version and typed target even after the target disappears. */
export async function lookupStructure(endpoint: string, dispatch: StructureDispatch): Promise<Evidence> {
  const { path } = verifyRoute(endpoint, dispatch);
  const response = await fetch(`${path}/operations/${dispatch.permit.operationId}`, {
    credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: { [header]: dispatch.permit.proof }
  });
  return readEvidence(response, dispatch, true);
}

/** Requires the exact correlated state, status, evidence lifetime and operation result before settlement. */
async function readEvidence(response: Response, dispatch: StructureDispatch, lookup: boolean): Promise<Evidence> {
  if (response.redirected || lookup && response.status !== 200) throw new Error('Typed Trip lookup unavailable');
  const value = await read(response);
  const { permit, route, body } = dispatch;
  if (!fields.every(key => key === 'target' ? sameTarget(value[key], permit.target) : value[key] === permit[key]))
    throw new Error('Uncorrelated typed Trip receipt');
  const { state, historicalOutcome, futureEffects, code } = value;
  const common = [...fields, 'state', 'historicalOutcome', 'futureEffects'];
  const terminal = [...common, 'completedAtUtc', 'receiptRetainUntilUtc'];
  const retention = utc(value.completedAtUtc) && utc(value.receiptRetainUntilUtc) &&
    Date.parse(value.receiptRetainUntilUtc) - Math.max(Date.parse(value.completedAtUtc), Date.parse(permit.executeBeforeUtc)) >= 30 * 86400000;
  if ((state === 'applied' || state === 'checkedNoOp') && response.status === 200 && historicalOutcome === state &&
      futureEffects === false && retention && qualifiedResult(value, terminal, route, JSON.parse(body), dispatch.clearHeader)) return { ...value, state };
  if (state === 'terminalUnapplied' && historicalOutcome === 'unapplied' && futureEffects === false && retention &&
      typeof code === 'string' && allowedRefusal(route, code) && Object.hasOwn(refusals, code) && (lookup || response.status === refusals[code]) &&
      keysAre(value, [...terminal, 'code'])) return { ...value, state };
  if (historyObservation(response.status, lookup, value, common)) return value as Evidence;
  throw new Error('Trip save evidence is unavailable. Use Check server.');
}

/** Planning success carries only the locked parent and a nullable digest. */
function qualifiedResult(value: Record<string, unknown>, terminal: string[], route: StructureRoute,
  request: unknown, clearHeader?: string): boolean {
  if (route.kind !== 'planning-save')
    return keysAre(value, [...terminal, 'updatedAtUtc', 'result']) && utc(value.updatedAtUtc) &&
      object(request) && validStructureResult(value.result, route, request, clearHeader);
  const result = value.result;
  return keysAre(value, [...terminal, 'result']) && object(result) && keysAre(result, ['parentId', 'planningDigest']) &&
    object(request) && object(request.expected) && isId(result.parentId) && result.parentId === request.expected.parentId &&
    (request.operation === 'set' ? digest(result.planningDigest) : request.operation === 'clear' && result.planningDigest === null);
}

/** Restricts typed history to the refusal grammar supported by each operation. */
function allowedRefusal(route: StructureRoute, code: string): boolean {
  if (code === 'region-cover-action-required') return route.kind === 'region-fields';
  if (route.kind === 'planning-save') return ['planning-request-invalid', 'planning-value-invalid', 'mutation-request-invalid',
    'mutation-scope-unavailable', 'mutation-scope-stale', 'mutation-base-stale', 'mutation-contention'].includes(code);
  if (contractOf(route) !== segmentContract)
    return !/^(segment-|route-proposal-|planning-)/u.test(code);
  if (['mutation-request-invalid', 'mutation-scope-unavailable', 'mutation-base-stale',
    'mutation-dependency-stale', 'mutation-contention'].includes(code)) return true;
  if (route.kind === 'segment-delete') return code === 'segment-deletion-preview-stale';
  if (route.kind === 'segment-create') return code === 'segment-duration-unavailable';
  return route.kind === 'segment-save' && ['mutation-review-required', 'segment-route-clear-confirmation-stale',
    'route-proposal-stale', 'route-proposal-invalid-or-expired', 'segment-duration-unavailable'].includes(code);
}

/** Permits only qualified observations with the appropriate uncertainty and effect axis. */
function historyObservation(status: number, lookup: boolean, value: Record<string, unknown>, common: string[]): boolean {
  if (value.historicalOutcome !== 'unknown' || !utc(value.observedAtUtc)) return false;
  if (value.state === 'unresolved')
    return (lookup || status === 503) && value.futureEffects === null && keysAre(value, [...common, 'observedAtUtc', 'code']) &&
      ['trip-attempt-in-flight', 'trip-attempt-awaiting-retirement'].includes(value.code as string);
  return (lookup || status === 409) && keysAre(value, [...common, 'observedAtUtc']) &&
    (value.state === 'unobserved' && value.futureEffects === true || value.state === 'retired' && value.futureEffects === false);
}
