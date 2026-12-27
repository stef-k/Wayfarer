import { affected, validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { access, CustodyRefusal, readCustody, requireGeneration, type Custody } from './custody';
import type { Evidence, TerminalState } from './receiptApi';
import { lookupStructure, type StructureDispatch } from './receiptStructure';
import { dependentFootprint, footprintsOverlap, structureFootprint, type Footprint } from './structureFootprint';
import { planningOverlap, planningReviewHeld, touchPlanning } from './planningOverlap';
import { planningContract, segmentContract, type StructureRoute } from './structureRoutes';
import { object } from './receiptStructureResults';
import type { EditorTripState } from '../types';

export type StructureDraft = {
  original?: { payload: object; replacementBase?: string };
  comparison?: string; replacementBase?: string; authoredRevision?: number; adopted?: boolean; destination?: string; route: StructureRoute; localId?: string; payload: object; generation: number; review?: boolean };
export type StructureDraftVersion = { key: string; generation: number };
export type StructureAttempt = StructureDispatch & { key: string; generation: number; footprint: Footprint };
export type DependentReservation = { version?: 3 | 4 | 5; id: string; path: string; method: string; footprint: Footprint };
export type StructureCustody = {
  drafts: Record<string, StructureDraft>;
  attempts: StructureAttempt[];
  outcomes: Record<string, Evidence & { state: TerminalState }>;
  dependents: DependentReservation[];
  earlierUnconfirmed?: DependentReservation[];
};

type Scope = { replacementBase?: string; account: string; tripId: string };
export const emptyStructure = (): StructureCustody => ({ drafts: {}, attempts: [], outcomes: {}, dependents: [] });
const state = (row: Custody): StructureCustody => row.structure ??= emptyStructure();
const possible = (row: StructureCustody): Footprint[] => [...row.attempts, ...row.dependents].map(value => value.footprint);
const terminal = (evidence: Evidence): evidence is Evidence & { state: TerminalState } =>
  ['applied', 'checkedNoOp', 'terminalUnapplied', 'retired'].includes(evidence.state);

/** Refuses a stale form before its protected mutation is sent. */
export class StaleStructureDraft extends CustodyRefusal {
  constructor() { super('stale'); }
}

/** Both existing-Place Save routes edit the same durable draft. */
export function structureDraftKey({ kind, target }: StructureRoute, localId?: string): string {
  const draftKind = kind === 'place-fields' ? 'place-save' : kind === 'segment-fields' || kind === 'segment-save' ? 'segment-edit' : kind;
  return JSON.stringify(localId === undefined ? [draftKind, target.type, target.id] : [draftKind, target.type, target.id, localId]);
}

/** Replaces only the expected draft generation, or starts a draft in an empty slot. */
export function persistStructure(scope: Scope, route: StructureRoute, payload: object, localId?: string,
  expectedGeneration?: number, reviewed = false): Promise<StructureDraftVersion & { row: Custody }> {
  // The wire snapshot also detaches any reactive owner vectors before IndexedDB clones the row.
  const frozen = JSON.stringify(payload);
  return access(scope.account, scope.tripId, row => {
    const drafts = state(row).drafts;
    const key = structureDraftKey(route, localId);
    // Old scalar drafts still occupy the form's slot. Keep their keys intact for recovery and settlement.
    if ((route.kind === 'place-fields' || route.kind === 'place-save') &&
        Object.hasOwn(drafts, JSON.stringify(['place-fields', route.target.type, route.target.id])))
      throw new StaleStructureDraft();
    const prior = drafts[key];
    const matches = expectedGeneration === undefined ? prior === undefined : prior?.generation === expectedGeneration;
    if (!matches || !!prior?.review !== reviewed) throw new StaleStructureDraft();
    if (reviewed || !prior || prior.route.kind !== route.kind || JSON.stringify(prior.payload) !== frozen)
      drafts[key] = { route, localId, ...(prior?.original && { original: prior.original }), payload: JSON.parse(frozen) as object,
        replacementBase: route.kind.endsWith('-fields') || ['place-save', 'segment-save'].includes(route.kind)
          ? prior && !reviewed ? prior.replacementBase : scope.replacementBase : undefined,
        authoredRevision: row.generation + 1, generation: ++row.generation };
    return { next: row, value: { row, key, generation: drafts[key].generation } };
  });
}

/** Reads the form's exact durable generation without writing to custody. */
export async function readStagedStructure(scope: Scope, route: StructureRoute, payload: object,
  { key, generation }: StructureDraftVersion): Promise<{ row: Custody; key: string }> {
  const row = await readCustody(scope.account, scope.tripId);
  const draft = row.structure?.drafts[key];
  if (!draft || draft.generation !== generation || draft.route.path !== route.path ||
      JSON.stringify(draft.payload) !== JSON.stringify(authoredIntent(route, payload)))
    throw new CustodyRefusal('stale');
  if (draft.review) throw new CustodyRefusal('review');
  return { row, key };
}

/** Makes the final scope, generation, overlap and exact frozen-attempt checks in one strict transaction. */
export function reserveStructure(view: Custody, key: string, frozen: StructureDispatch, scopeCurrent: () => boolean, reviewed?: object): Promise<StructureAttempt> {
  return access(view.account, view.tripId, row => {
    if (frozen.permit.contract !== segmentContract || affected(frozen.route.kind, JSON.parse(frozen.body))) requireGeneration(row, view.generation);
    const custody = state(row);
    const draft = custody.drafts[key];
    const { permit, route, body } = frozen;
    const expected = view.structure?.drafts[key];
    if (!scopeCurrent() || row.account !== view.account || row.tripId !== view.tripId || !draft || draft.generation !== expected?.generation ||
        permit.subjectId !== view.account || permit.tripId !== view.tripId || route.path !== draft.route.path ||
        affected(route.kind, draft.payload) && (!validBase(draft.replacementBase) ||
          draft.replacementBase !== JSON.parse(body).replacementBase) ||
        route.method !== draft.route.method || JSON.stringify(draft.payload) !== JSON.stringify(authoredIntent(route, reviewed ?? withoutMarker(body))))
      throw new CustodyRefusal('stale');
    if (draft.review) throw new CustodyRefusal('review');
    const footprint = structureFootprint(route, draft.payload);
    if (possible(custody).some(prior => footprintsOverlap(footprint, prior))) throw new CustodyRefusal('held');
    if (draft.adopted && planningOverlap(row, footprint, new Set()).signature !== planningOverlap(view, footprint, new Set()).signature)
      throw new CustodyRefusal('stale');
    const attempt = { ...frozen, key, generation: draft.generation, footprint };
    if (planningReviewHeld(row, footprint)) throw new CustodyRefusal('review');
    custody.attempts.push(attempt);
    touchPlanning(row, footprint);
    return { next: row, value: attempt };
  });
}

/** Releases only a matched reservation whose invocation never handed the request to fetch. */
export function releaseUnsentStructure(scope: Scope, invocation: StructureAttempt): Promise<void> {
  return access(scope.account, scope.tripId, row => {
    const custody = state(row);
    custody.attempts = custody.attempts.filter(attempt => {
      if (attempt.permit.operationId !== invocation.permit.operationId || attempt.generation !== invocation.generation ||
          attempt.key !== invocation.key || attempt.body !== invocation.body || attempt.permit.proof !== invocation.permit.proof)
        return true;
      touchPlanning(row, attempt.footprint);
      return false;
    });
    return { next: row, value: undefined };
  });
}

/** Moves proofless v3 holds to unknown history after a qualified owner drain signal. */
export function retireEarlierDispatch(scope: Scope): Promise<void> {
  return access(scope.account, scope.tripId, row => {
    const custody = state(row);
    const earlier = custody.dependents.filter(attempt => (attempt.version ?? 3) === 3 &&
      !attempt.footprint.effects.some(effect => effect.startsWith('planning-')));
    custody.dependents = custody.dependents.filter(attempt => !earlier.includes(attempt));
    if (earlier.length) {
      earlier.forEach(attempt => touchPlanning(row, attempt.footprint));
      custody.earlierUnconfirmed = [...(custody.earlierUnconfirmed ?? []),
        ...earlier.map(attempt => ({ ...attempt, version: 3 as const }))];
      for (const draft of Object.values(custody.drafts)) {
        const footprint = structureFootprint(draft.route, draft.payload);
        if (earlier.some(attempt => footprintsOverlap(footprint, attempt.footprint))) draft.review = true;
      }
    }
    return { next: row, value: undefined };
  });
}

/** Writes a dependent dispatch reservation with the same overlap decision within the same transaction. */
export function reserveDependent(scope: Scope, reservation: DependentReservation, scopeCurrent: () => boolean): Promise<void> {
  return access(scope.account, scope.tripId, row => {
    if (!scopeCurrent() || row.account !== scope.account || row.tripId !== scope.tripId) throw new CustodyRefusal('stale');
    const custody = state(row);
    if (possible(custody).some(prior => footprintsOverlap(reservation.footprint, prior))) throw new CustodyRefusal('held');
    if (planningReviewHeld(row, reservation.footprint)) throw new CustodyRefusal('review');
    custody.dependents.push(reservation);
    touchPlanning(row, reservation.footprint);
    return { next: row, value: undefined };
  });
}

/** Removes only this qualified terminal invocation's reservation. */
export function releaseDependent(scope: Scope, id: string): Promise<void> {
  return access(scope.account, scope.tripId, row => {
    const custody = state(row);
    custody.dependents = custody.dependents.filter(item => {
      if (item.id !== id) return true;
      touchPlanning(row, item.footprint);
      return false;
    });
    return { next: row, value: undefined };
  });
}

/** Retains receipt evidence even when the next owner read or this tab fails. */
export function rememberStructure(scope: Scope, attempt: StructureAttempt, evidence: Evidence): Promise<Custody> {
  return access(scope.account, scope.tripId, row => {
    const custody = state(row);
    const id = attempt.permit.operationId;
    if (attempt.permit.contract !== planningContract && !Object.hasOwn(custody.outcomes, id) && terminal(evidence) &&
        custody.attempts.some(candidate => candidate.permit.operationId === id)) {
      custody.outcomes[id] = evidence;
      const draft = custody.drafts[attempt.key];
      if (draft?.generation === attempt.generation && affected(draft.route.kind, draft.payload) &&
          ['applied', 'checkedNoOp'].includes(evidence.state)) {
        delete custody.drafts[attempt.key];
        row.generation++;
      }
      touchPlanning(row, attempt.footprint);
    }
    return { next: row, value: row };
  });
}

/** Reads only the version-bound historical attempt routes. */
export async function observeStructure(row: Custody, endpoint: string): Promise<Custody> {
  for (const attempt of row.structure?.attempts ?? []) {
    if (attempt.permit.contract === planningContract || row.structure?.outcomes[attempt.permit.operationId]) continue;
    const evidence = await lookupStructure(endpoint, attempt).catch(() => null);
    if (evidence) row = await rememberStructure(row, attempt, evidence);
  }
  return row;
}

/** Latch absence and changed replacement evidence independently of operation recovery. */
function requireStructureReview(row: Custody, graph: EditorTripState): void {
  for (const draft of Object.values(row.structure?.drafts ?? {})) {
    if (!draft.review && affected(draft.route.kind, draft.payload) &&
        (!validBase(graph.replacementBase) || draft.replacementBase !== graph.replacementBase ||
          !targetRow(graph, draft.route.target.type, draft.route.target.id))) {
      draft.review = true;
      row.generation++;
    }
  }
}

/** A qualified omission holds the original proposals without settling any historical attempt. */
export function observeMissingTargets(account: string, graph: EditorTripState, current: () => boolean): Promise<void> {
  return access(account, graph.tripId, row => {
    if (!current() || graph.ownerId !== account) throw new CustodyRefusal('stale');
    requireStructureReview(row, graph);
    for (const draft of Object.values(row.planning?.drafts ?? {})) {
      const { type, id } = draft.target;
      if (draft.review || type === 'trip' || targetRow(graph, type, id)) continue;
      draft.review = true;
      row.generation++;
      touchPlanning(row, dependentFootprint(draft.target, true));
    }
    return { next: row, value: undefined };
  });
}

/** Reconciles only known history and only clears submitted generations still current after the owner read. */
export function settleStructure(view: Custody, graph: EditorTripState, scopeCurrent: () => boolean): Promise<Custody> {
  return access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    if (!scopeCurrent() || graph.ownerId !== row.account || graph.tripId !== row.tripId) throw new CustodyRefusal('stale');
    const custody = state(row);
    requireStructureReview(row, graph);
    custody.attempts = custody.attempts.filter(attempt => {
      const id = attempt.permit.operationId;
      const result = view.structure?.outcomes[id];
      if (attempt.permit.contract === planningContract || !result) return true;
      const saved = result.state === 'applied' || result.state === 'checkedNoOp';
      const draft = custody.drafts[attempt.key];
      if (saved && createdTargetUnavailable(attempt, result, graph)) return true;
      if (draft?.generation === attempt.generation) {
        if (saved) delete custody.drafts[attempt.key];
        else draft.review = true;
        row.generation++;
      }
      touchPlanning(row, attempt.footprint);
      return false;
    });
    return { next: row, value: row };
  });
}

/** Keeps a saved create's generated identity and overlap hold when its current row cannot be loaded. */
function createdTargetUnavailable(attempt: StructureAttempt, result: Evidence, graph: EditorTripState): boolean {
  if (!attempt.route.kind.endsWith('-create')) return false;
  if (!object(result.result)) return true;
  const id = attempt.route.kind === 'segment-create' && object(result.result.segment) ? result.result.segment.id : result.result.id;
  return typeof id !== 'string' || !targetRow(graph, attempt.route.kind.slice(0, -7), id);
}

/** Reads current entities only from their exact typed identities. */
export function targetRow(graph: EditorTripState, type: string, id: string) {
  if (type === 'region') return graph.regionsById[id];
  if (type === 'place') return graph.placesById[id];
  if (type === 'area') return graph.areasById[id];
  if (type === 'segment') return graph.segmentsById[id];
  return undefined;
}

/** Allows explicitly discarding only local intent and never clears outstanding evidence or dependent reservations. */
export function discardStructure(view: Custody, key: string): Promise<Custody> {
  return access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    if (Object.hasOwn(state(row).drafts, key)) {
      delete state(row).drafts[key];
      row.generation++;
    }
    return { next: row, value: row };
  });
}

/** Discards an abandoned review only while its own draft is current and has no attempt. */
export function discardUnsentReview(scope: Scope, { key, generation }: StructureDraftVersion): Promise<void> {
  return access(scope.account, scope.tripId, row => {
    const custody = state(row);
    if (custody.drafts[key]?.generation !== generation || custody.attempts.some(attempt => attempt.key === key && attempt.generation === generation))
      return { next: row, value: undefined };
    delete custody.drafts[key];
    row.generation++;
    return { next: row, value: undefined };
  });
}

export const readStructureCustody = (scope: Scope): Promise<Custody> => readCustody(scope.account, scope.tripId);

/** Preparation adds fresh consent to the submission while the stored authored intent keeps its originals. */
function authoredIntent(route: StructureRoute, payload: object): object {
  if (route.kind !== 'place-save' && route.kind !== 'region-order') return payload;
  const { conditionToken: _token, reviewed: _reviewed, ...intent } = payload as Record<string, unknown>;
  return intent;
}

/** Removes the transport marker before comparing the frozen body to the durable intent. */
function withoutMarker(body: string): object {
  const { receiptContract: _marker, replacementBase: _base, ...payload } = JSON.parse(body) as Record<string, unknown>;
  return payload;
}
