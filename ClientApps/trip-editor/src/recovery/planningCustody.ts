import { destinationLabel } from './destinationLabel';
import { validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { access, CustodyRefusal, readCustody, type Custody } from './custody';
import { emptyStructure, releaseUnsentStructure } from './structureCustody';
import { dependentFootprint, footprintsOverlap } from './structureFootprint';
import { isId, planningContract, structureRoute, type Target } from './structureRoutes';
import { issueStructure, KnownUnsentStructure, lookupStructure, sendStructure, type StructureDispatch } from './receiptStructure';
import type { Evidence } from './receiptApi';
import { detached, equalPlanning, planningKey, type PlanningAttempt, type PlanningBase, type PlanningDraftRecord,
  type PlanningHistory } from './planningDraft';
import { planningOverlap, planningState, touchPlanning } from './planningOverlap';
import { verifiedPlanningFloor, retireLegacyPlanning } from './planningFloor';
import { readStructureOwner } from './structureOwner';
import type { EditorTripState } from '../types';

export type PlanningScope = { account: string; tripId: string; endpoint: string; current: () => boolean };
export type PlanningSlot = { review?: boolean; replacementBase?: string; generation: number | undefined; emptyRevision: number };
export type PlanningComparison = { replacementBase?: string; destination: string; base: PlanningBase; slot: PlanningSlot; overlap: string };
export type PlanningRecovery = { unsupported?: boolean; row: Custody; comparison: PlanningComparison | null };

const saved = (history: PlanningHistory) => history.state === 'applied' || history.state === 'checkedNoOp';
export const planningAttempts = (row: Custody, key?: string): PlanningAttempt[] => (row.structure?.attempts ?? [])
  .filter(attempt => attempt.permit.contract === planningContract && (key === undefined || attempt.key === key));

/** An empty target depends on its own Planning history. An unrelated metadata edit cannot invalidate it. */
export function planningSlot(row: Custody, key: string): PlanningSlot {
  const draft = row.planning?.drafts[key];
  return { review: draft?.review, replacementBase: draft?.replacementBase, generation: draft?.generation, emptyRevision: row.planning?.revisions['planning-' + key] ?? 0 };
}

/** Checks the live mounted partition alongside the captured draft slot. */
function requireSlot(row: Custody, key: string, slot: PlanningSlot, scope: PlanningScope): void {
  if (!scope.current() || row.account !== scope.account || row.tripId !== scope.tripId ||
      row.planning?.drafts[key]?.generation !== slot.generation ||
      row.planning?.drafts[key]?.review !== slot.review ||
      row.planning?.drafts[key]?.replacementBase !== slot.replacementBase ||
      slot.generation === undefined && planningSlot(row, key).emptyRevision !== slot.emptyRevision)
    throw new CustodyRefusal('stale');
}

/** Writes the exact authored generation, preserving a review requirement across additional typing. */
export function persistPlanning(scope: PlanningScope, slot: PlanningSlot, input: Omit<PlanningDraftRecord, 'generation'>): Promise<Custody> {
  const intent = detached(input);
  const key = planningKey(intent.target);
  return access(scope.account, scope.tripId, row => {
    requireSlot(row, key, slot, scope);
    const drafts = planningState(row).drafts;
    const prior = drafts[key];
    if (prior && prior.replacementBase !== intent.replacementBase) throw new CustodyRefusal('stale');
    if (!prior || !equalPlanning(prior.request, intent.request) || !equalPlanning(prior.authored, intent.authored)) {
      // Only adoption records a destination. Its consent ends at the first new authored revision.
      const review = prior?.review || prior?.destination !== undefined;
      drafts[key] = { ...intent, review, destination: prior?.destination,
        generation: ++row.generation, authoredRevision: row.generation };
      if (review) touchPlanning(row, dependentFootprint(intent.target, true));
    }
    return { next: row, value: row };
  });
}

/** Deliberate discard leaves every frozen attempt and history intact. */
export function discardPlanning(scope: PlanningScope, target: Target, slot: PlanningSlot): Promise<Custody> {
  return access(scope.account, scope.tripId, row => {
    const key = planningKey(target);
    requireSlot(row, key, slot, scope);
    if (slot.generation !== undefined) {
      delete planningState(row).drafts[key];
      touchPlanning(row, dependentFootprint(target, true));
      row.generation++;
    }
    return { next: row, value: row };
  });
}

/** Freezes the marked bytes in the existing structure attempts list used by v4 overlap checks. */
function reservePlanning(scope: PlanningScope, key: string, slot: PlanningSlot, dispatch: StructureDispatch, signature: string): Promise<PlanningAttempt> {
  return access(scope.account, scope.tripId, row => {
    requireSlot(row, key, slot, scope);
    const draft = row.planning?.drafts[key];
    if (!draft || draft.review) throw new CustodyRefusal('review');
    const footprint = dependentFootprint(draft.target, true);
    if (JSON.parse(dispatch.body).replacementBase !== draft.replacementBase ||
        planningOverlap(row, footprint, new Set()).signature !== signature) throw new CustodyRefusal('stale');
    const structure = row.structure ??= emptyStructure();
    if ([...structure.attempts, ...structure.dependents].some(hold => footprintsOverlap(footprint, hold.footprint)))
      throw new CustodyRefusal('held');
    const attempt = { ...dispatch, key, generation: draft.generation, footprint, authored: draft.authored };
    structure.attempts.push(attempt);
    touchPlanning(row, footprint);
    return { next: row, value: attempt };
  });
}

/** Dispatches only on the completed capable floor and releases only a known-unsent reservation. */
export async function submitPlanning(scope: PlanningScope, captured: Custody, target: Target, token: string): Promise<void> {
  const key = planningKey(target);
  const draft = captured.planning?.drafts[key];
  if (!draft || draft.review) throw new CustodyRefusal('review');
  const floor = await verifiedPlanningFloor();
  if (!scope.current() || !floor) throw new CustodyRefusal('stale');
  await retireLegacyPlanning(scope);
  if (floor !== 'wayfarer-trip-dispatch-5-planning') throw new CustodyRefusal('review');

  const route = structureRoute(scope.endpoint, scope.tripId, 'planning-save', target);
  const before = await readCustody(scope.account, scope.tripId);
  const slot = planningSlot(captured, key);
  requireSlot(before, key, slot, scope);
  const overlap = planningOverlap(before, dependentFootprint(target, true), new Set());
  if (overlap.blocked) throw new CustodyRefusal('held');
  const current = await currentPlanning(scope, target);
  if (!current || draft.replacementBase !== current.replacementBase || !equalPlanning(current.base, draft.request.expected) ||
      draft.destination !== undefined && draft.destination !== current.destination) throw new CustodyRefusal('review');
  // Another editor can change the adopted revision during the current-owner read.
  if (draft.destination !== undefined) requireSlot(await readCustody(scope.account, scope.tripId), key, slot, scope);
  if (!scope.current()) throw new CustodyRefusal('stale');
  const dispatch = await issueStructure(route, scope.account, scope.tripId, token,
    { replacementBase: draft.replacementBase, ...draft.request });
  const attempt = await reservePlanning(scope, key, slot, dispatch, overlap.signature);
  try {
    const evidence = await sendStructure(scope.endpoint, token, attempt, scope.current);
    await rememberPlanning(scope, attempt, evidence);
  } catch (error) {
    if (error instanceof KnownUnsentStructure) {
      await releaseUnsentStructure(scope, attempt);
      throw new CustodyRefusal('stale');
    }
    throw new CustodyRefusal('held');
  }
}

function matches(a: PlanningAttempt, b: PlanningAttempt): boolean {
  return a.permit.operationId === b.permit.operationId && a.key === b.key &&
    a.generation === b.generation && a.body === b.body && a.permit.proof === b.permit.proof;
}

/** Saves bounded history regardless of whether the reviewed generation still exists. */
async function rememberPlanning(scope: PlanningScope, attempt: PlanningAttempt, evidence: Evidence): Promise<void> {
  const state = evidence.state;
  if (state !== 'applied' && state !== 'checkedNoOp' && state !== 'terminalUnapplied' && state !== 'retired') return;
  const time = state === 'retired' ? evidence.observedAtUtc : evidence.completedAtUtc;
  if (typeof time !== 'string') return;
  await access(scope.account, scope.tripId, row => {
    const id = attempt.permit.operationId;
    const outcomes = planningState(row).outcomes;
    if (!outcomes[id] && planningAttempts(row, attempt.key).some(candidate => matches(candidate, attempt))) {
      outcomes[id] = { key: attempt.key, generation: attempt.generation, state, time,
        ...(typeof evidence.code === 'string' ? { code: evidence.code } : {}) };
      touchPlanning(row, attempt.footprint);
    }
    return { next: row, value: undefined };
  });
}

/** Checks retained proofs using GET, then binds publication to the slot and overlap observed around the owner read. */
export async function recoverPlanning(scope: PlanningScope, target: Target, captured: Custody): Promise<PlanningRecovery> {
  const key = planningKey(target);
  const slot = planningSlot(captured, key);
  const initial = await readCustody(scope.account, scope.tripId);
  requireSlot(initial, key, slot, scope);
  for (const attempt of planningAttempts(initial, key)) {
    if (!scope.current()) break;
    if (initial.planning?.outcomes[attempt.permit.operationId]) continue;
    const evidence = await lookupStructure(scope.endpoint, attempt).catch(() => null);
    if (evidence) await rememberPlanning(scope, attempt, evidence);
  }

  const floor = scope.current() ? await verifiedPlanningFloor() : null;
  if (floor && scope.current()) await retireLegacyPlanning(scope);
  const footprint = dependentFootprint(target, true);
  const { selected, ids, overlap } = await access(scope.account, scope.tripId, before => {
    requireSlot(before, key, slot, scope);
    const selected = planningAttempts(initial, key).filter(attempt => before.planning?.outcomes[attempt.permit.operationId]);
    const ids = new Set(selected.map(attempt => attempt.permit.operationId));
    return { next: before, value: { selected, ids, overlap: planningOverlap(before, footprint, ids) } };
  });
  const observed = floor && !overlap.blocked ? await currentPlanning(scope, target) : null;
  const current = observed || null;
  return access<PlanningRecovery>(scope.account, scope.tripId, row => {
    requireSlot(row, key, slot, scope);
    const latest = planningOverlap(row, footprint, ids);
    if (latest.signature !== overlap.signature) return { next: row, value: { row, comparison: null } };
    const available = latest.blocked ? null : current;
    settlePlanning(row, key, selected, available);
    const comparison = available ? { ...available, slot: planningSlot(row, key),
      overlap: planningOverlap(row, footprint, new Set()).signature } : null;
    return { next: row, value: { row, comparison, unsupported: observed === false } };
  });
}

/** Releases only matched terminal holds and retains newer originals until explicitly adopted. */
function settlePlanning(row: Custody, key: string, selected: PlanningAttempt[], current: Awaited<ReturnType<typeof currentPlanning>>): void {
  const planning = planningState(row);
  const draft = planning.drafts[key];
  const revision = planning.revision;
  let requireReview = !!draft && (draft.review || !current || draft.replacementBase !== current.replacementBase ||
    !equalPlanning(draft.request.expected, current.base) || draft.destination !== undefined && draft.destination !== current.destination);
  if (row.structure) row.structure.attempts = row.structure.attempts.filter(attempt => {
    if (attempt.permit.contract !== planningContract || !selected.some(candidate => matches(candidate, attempt))) return true;
    const history = planning.outcomes[attempt.permit.operationId];
    if (!history) return true;
    if (saved(history) && draft?.generation === attempt.generation) {
      delete planning.drafts[key];
      row.generation++;
    } else requireReview = true;
    if (!current && saved(history)) return true;
    touchPlanning(row, attempt.footprint);
    return false;
  });
  if (requireReview && planning.drafts[key] && !draft.review) {
    draft.review = true;
    row.generation++;
    // A matched release already advanced this same target before the comparison is returned.
    if (planning.revision === revision) touchPlanning(row, dependentFootprint(draft.target, true));
  }
}

/** Adoption requires the same scope, draft and overlap as the explicitly reviewed owner comparison. */
export async function adoptPlanning(scope: PlanningScope, target: Target, comparison: PlanningComparison,
  authored?: PlanningDraftRecord['authored']): Promise<Custody> {
  const latest = await currentPlanning(scope, target);
  if (!latest || latest.replacementBase !== comparison.replacementBase || latest.destination !== comparison.destination ||
      !equalPlanning(latest.base, comparison.base)) throw new CustodyRefusal('stale');
  return access(scope.account, scope.tripId, row => {
    const key = planningKey(target);
    requireSlot(row, key, comparison.slot, scope);
    const overlap = planningOverlap(row, dependentFootprint(target, true), new Set());
    const draft = row.planning?.drafts[key];
    if (overlap.blocked || overlap.signature !== comparison.overlap || !draft)
      throw new CustodyRefusal('stale');
    draft.authoredRevision ??= draft.generation;
    draft.replacementBase = latest.replacementBase;
    draft.destination = latest.destination;
    draft.request.expected = detached(latest.base);
    if (authored !== undefined) draft.authored = detached(authored);
    draft.generation = ++row.generation;
    if (draft.review) touchPlanning(row, dependentFootprint(target, true));
    delete draft.review;
    return { next: row, value: row };
  });
}

/** Extracts the complete typed value and its parent from one qualified owner graph. */
export function ownerPlanningBase(graph: EditorTripState, target: Target): PlanningBase | null {
  const { type, id } = target;
  const entity = type === 'trip' ? graph.metadata : type === 'region' ? graph.regionsById[id]
    : type === 'place' ? graph.placesById[id] : type === 'area' ? graph.areasById[id] : graph.segmentsById[id];
  if (entity?.id !== id || !Object.hasOwn(entity, 'planning') || entity.planning === undefined) return null;
  const parentId = 'regionId' in entity ? entity.regionId : graph.tripId;
  return isId(parentId) ? { parentId, planning: detached(entity.planning) } : null;
}

/** A displayed comparison comes from one complete, supported, authorized graph. */
async function currentPlanning(scope: PlanningScope, target: Target) {
  const graph = await readStructureOwner(scope.endpoint, scope.account, scope.tripId, false, false).catch(() => null);
  const base = graph && ownerPlanningBase(graph, target);
  if (!base || !graph) return null;
  if (!validBase(graph.replacementBase)) return false as const;
  return { base, replacementBase: graph.replacementBase, destination: destinationLabel(graph, target) };
}
