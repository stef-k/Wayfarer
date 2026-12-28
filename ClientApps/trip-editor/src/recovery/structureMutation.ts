import { footprintsOverlap, structureFootprint } from './structureFootprint';
import { affected, validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import type { EditorMutationResult, EditorTripState } from '../types';
import { CustodyRefusal, readCustody } from './custody';
import { issueStructure, KnownUnsentStructure, sendStructure } from './receiptStructure';
import { object } from './receiptStructureResults';
import { receiptStatus } from './recoverMetadata';
import { discardUnsentReview, persistStructure, readStagedStructure, rememberStructure, releaseUnsentStructure, reserveStructure, settleStructure, StaleStructureDraft,
  structureDraftKey, targetRow, type StructureDraftVersion } from './structureCustody';
import { readStructureOwner, StructureOwnerUnavailable } from './structureOwner';
import { dispatchAuthority, dispatchVersion, structureContract, structureRoute, type StructureRoute } from './structureRoutes';

export const structureCustodyChanged = 'trip-structure-custody-changed';
export const structureOwnerLost = 'trip-structure-owner-unavailable';
export const structureCustodyChannel = 'wayfarer-trip-structure-custody';
/** Same-page notice identifying a durably settled, refused Region order. */
export const regionOrderRefused = 'trip-region-order-refused';
type StagedIntent = { formSession?: symbol; generation?: number; latest?: Promise<StructureDraftVersion> };
const stagedIntents = new Map<string, StagedIntent>();

/** Drops no scope data into the channel. Other tabs read their own account/Trip rows. */
function notifyStructureCustody(): void {
  window.dispatchEvent(new Event(structureCustodyChanged));
  if (typeof BroadcastChannel === 'undefined') return;
  const channel = new BroadcastChannel(structureCustodyChannel);
  try { channel.postMessage(null); }
  finally { channel.close(); }
}

/** Serializes all edits to the same durable slot through one in-memory staging queue. */
const revisionKey = (scope: { account: string; tripId: string }, route: StructureRoute, localId?: string): string =>
  JSON.stringify([scope.account, scope.tripId, structureDraftKey(route, localId)]);

/** Durable correlated evidence that the submitted attempt cannot execute again. */
export class StructureRefused extends Error {
  constructor(readonly code: string, readonly state: 'terminalUnapplied' | 'retired') { super(receiptStatus(state)); }
}

/** Verifies the staged intent and reports its operation identity after reserving the final dispatch. */
export async function sendStructureMutation<T>(endpoint: string, token: string, route: StructureRoute, payload: object,
  localId?: string, options?: { current?: () => boolean; clearHeader?: string; reviewed?: object;
    onReserved?: (operationId: string) => void }): Promise<EditorMutationResult<T>> {
  const scope = dispatchAuthority(endpoint);
  if (route.kind.startsWith('segment-') && scope.version !== dispatchVersion)
    throw new Error('Reload the editor through verified Trip ingress before saving.');
  const current = (): boolean => {
    try { return dispatchAuthority(endpoint) === scope; } catch { return false; }
  };
  if (legacyRegionHold(scope.account, scope.tripId) !== null) throw new CustodyRefusal('held');
  const revision = revisionKey(scope, route, localId);
  const staged = stagedIntents.get(revision)?.latest;
  const canDispatch = (): boolean => current() && stagedIntents.get(revision)?.latest === staged && (options?.current?.() ?? true);
  let attempt: Awaited<ReturnType<typeof reserveStructure>>;
  try {
    const intent = options?.reviewed ?? payload;
    const { row, key } = staged
      ? await readStagedStructure(scope, route, intent, await staged)
      : await stageNewSubmission(scope, route, intent, localId);
    if (!canDispatch()) throw new CustodyRefusal('stale');
    const draft = row.structure?.drafts[key];
    let request = payload;
    if (affected(route.kind, payload)) {
      const footprint = structureFootprint(route, payload);
      if ([...(row.structure?.attempts ?? []), ...(row.structure?.dependents ?? [])]
          .some(hold => footprintsOverlap(footprint, hold.footprint))) throw new CustodyRefusal('held');
      const owner = await readStructureOwner(endpoint, scope.account, scope.tripId, route.kind.startsWith('segment-'));
      if (!canDispatch() || !draft || !validBase(owner.replacementBase) || draft.replacementBase !== owner.replacementBase ||
          !targetRow(owner, route.target.type, route.target.id)) {
        await settleStructure(row, owner, canDispatch);
        notifyStructureCustody();
        throw new CustodyRefusal('review');
      }
      request = { replacementBase: draft.replacementBase, ...payload };
    }
    const frozen = await issueStructure(route, scope.account, scope.tripId, token, request, options?.clearHeader);
    attempt = await reserveStructure(row, key, frozen, canDispatch, options?.reviewed);
  } catch (error) {
    if (!(error instanceof CustodyRefusal) || error.reason !== 'stale') throw error;
    notifyStructureCustody();
    throw new StaleStructureDraft();
  }
  options?.onReserved?.(attempt.permit.operationId);
  notifyStructureCustody();
  const evidence = await sendStructure(endpoint, token, attempt, canDispatch).catch(async error => {
    if (!(error instanceof KnownUnsentStructure)) throw error;
    await releaseUnsentStructure(scope, attempt);
    notifyStructureCustody();
    throw new StaleStructureDraft();
  });
  const before = await rememberStructure(scope, attempt, evidence);
  if (!before.structure?.outcomes[attempt.permit.operationId]) throw new CustodyRefusal('held');

  const refusal = evidence.state === 'terminalUnapplied' || evidence.state === 'retired'
    ? new StructureRefused(String(evidence.code ?? evidence.state), evidence.state) : null;
  let graph: EditorTripState;
  try { graph = await readStructureOwner(endpoint, scope.account, scope.tripId, route.kind.startsWith('segment-')); }
  catch (error) {
    if (error instanceof StructureOwnerUnavailable && current()) window.dispatchEvent(new Event(structureOwnerLost));
    throw refusal ?? new Error('Saved, current details unavailable. Use Check server.');
  }
  try {
    await settleStructure(before, graph, current);
  } catch (error) {
    throw refusal ?? error;
  } finally {
    notifyStructureCustody();
  }
  if (refusal) throw refusal;
  const updated = await readCustody(scope.account, scope.tripId);
  if (!current() || updated.structure?.drafts[attempt.key] && updated.structure.drafts[attempt.key].generation > attempt.generation)
    throw new CustodyRefusal('stale');
  const result = projectReceipt<T>(route, graph, evidence.result);
  // Only a qualified settlement can retire this form's generation and let its next edit start fresh.
  if (staged && canDispatch() && !updated.structure?.drafts[attempt.key]) stagedIntents.delete(revision);
  return result;
}

/** An untouched create may start its own local draft. Delete and direct reorder controls stage at submission. */
function stageNewSubmission(scope: ReturnType<typeof dispatchAuthority>, route: StructureRoute, payload: object, localId?: string) {
  const { kind } = route;
  if (kind.endsWith('-fields') || kind === 'place-save' || kind === 'region-order' || kind === 'area-geometry')
    throw new CustodyRefusal('stale');
  return persistStructure(scope, route, payload, localId);
}

/** Supplies existing Editor controls with a qualified current snapshot and exact historical deletion IDs. */
function projectReceipt<T>(route: StructureRoute, graph: EditorTripState, receipt: unknown): EditorMutationResult<T> {
  if (!object(receipt)) throw new Error('Invalid stored Trip receipt.');
  const { kind, target } = route;
  const deletedIds = { regions: [] as string[], places: [] as string[], areas: [] as string[], segments: [] as string[], tags: [] };
  const affected: EditorMutationResult<T>['affected'] = { metadata: graph.metadata, regions: [], regionOrder: null,
    places: [], placeOrdersByRegionId: {}, areas: [], areaOrdersByRegionId: {}, segments: [], segmentOrder: null,
    tags: [], tagOrder: null, visitProgress: null, options: null };

  const orderedRegions = () => {
    affected.regionOrder = graph.regionOrder;
    affected.regions = graph.regionOrder.map(id => graph.regionsById[id]);
  };
  const orderedPlaces = (id: string) => {
    const order = graph.placeOrderByRegionId[id] ?? [];
    affected.placeOrdersByRegionId[id] = order;
    const seen = new Set(affected.places.map(row => row.id));
    affected.places.push(...order.filter(id => !seen.has(id)).map(id => graph.placesById[id]));
  };
  const orderedAreas = (id: string) => {
    const order = graph.areaOrderByRegionId[id] ?? [];
    affected.areaOrdersByRegionId[id] = order;
    affected.areas.push(...order.map(id => graph.areasById[id]));
  };
  const id = object(receipt.segment) ? receipt.segment.id as string : receipt.id as string;
  if (kind.startsWith('segment-')) {
    affected.metadata = null;
    if (kind === 'segment-order' || kind === 'segment-delete' || kind === 'segment-create') affected.segmentOrder = graph.segmentOrder;
    const segment = graph.segmentsById[id];
    if (kind === 'segment-delete' && !segment) deletedIds.segments = [id];
    if (kind === 'segment-order' || kind === 'segment-delete')
      affected.segments = graph.segmentOrder.map(segmentId => graph.segmentsById[segmentId]);
    else if (segment) affected.segments = [segment];
    const data = kind === 'segment-order' ? { tripId: graph.tripId, segmentOrder: graph.segmentOrder }
      : kind === 'segment-delete' ? { tripId: graph.tripId, segmentId: id } : segment;
    if (!data) throw new Error('Saved, current details unavailable. Use Check server.');
    return { success: true, data: data as T, deletedIds, affected, warnings: [], segmentReceiptOriginals: graph.segmentReceiptOriginals };
  }
  let data: unknown = null;
  if (kind.endsWith('-fields') || kind.endsWith('-create') || kind === 'place-save' || kind === 'area-geometry') {
    const type = kind.split('-')[0];
    data = targetRow(graph, type, id);
    if (!data) throw new Error('Saved, current details unavailable. Use Check server.');
    if (type === 'region') {
      if (kind === 'region-create') orderedRegions();
      else affected.regions = [graph.regionsById[id]];
    } else if (type === 'place') {
      affected.places = [graph.placesById[id]];
      if (kind === 'place-create' || receipt.regionId !== receipt.fromRegionId && kind === 'place-save') {
        if (kind === 'place-save') orderedPlaces(receipt.fromRegionId as string);
        orderedPlaces(graph.placesById[id].regionId);
      }
    } else if (kind === 'area-create') orderedAreas(graph.areasById[id].regionId);
    else affected.areas = [graph.areasById[id]];
  } else if (kind === 'region-order') {
    orderedRegions();
    data = { tripId: graph.tripId, regionOrder: affected.regionOrder };
  } else if (kind === 'place-order' || kind === 'area-order') {
    if (kind === 'place-order') orderedPlaces(target.id);
    else orderedAreas(target.id);
    data = { regionId: target.id, placeOrder: graph.placeOrderByRegionId[target.id], areaOrder: graph.areaOrderByRegionId[target.id] };
  } else {
    affected.visitProgress = graph.visitProgress;
    if (kind === 'region-delete') {
      orderedRegions();
      if (!graph.regionsById[id]) deletedIds.regions = [id];
      deletedIds.places = (receipt.deletedPlaceIds as string[]).filter(id => !graph.placesById[id]);
      deletedIds.areas = (receipt.deletedAreaIds as string[]).filter(id => !graph.areasById[id]);
      for (const order of receipt.placeOrders as { regionId: string }[]) orderedPlaces(order.regionId);
      for (const order of receipt.areaOrders as { regionId: string }[]) orderedAreas(order.regionId);
      data = { tripId: graph.tripId, sourceRegionId: id, places: receipt.places, areas: receipt.areas };
    } else if (kind === 'place-delete') {
      if (!graph.placesById[id]) deletedIds.places = [id];
      orderedPlaces(receipt.regionId as string);
      data = { tripId: graph.tripId, placeId: id, regionId: receipt.regionId };
    } else {
      if (!graph.areasById[id]) deletedIds.areas = [id];
      orderedAreas(receipt.regionId as string);
      data = { areaId: id, regionId: receipt.regionId };
    }
  }

  if (object(receipt.segmentEffects)) {
    const effects = receipt.segmentEffects;
    deletedIds.segments = (effects.deletedSegmentIds as string[]).filter(id => !graph.segmentsById[id]);
    affected.segments = (effects.updatedSegments as { id: string }[]).filter(row => graph.segmentsById[row.id])
      .map(row => graph.segmentsById[row.id]);
    if (effects.segmentOrder !== null) affected.segmentOrder = graph.segmentOrder;
  }
  const warnings = object(receipt.addressEffect) ? (receipt.addressEffect.warningCodes as string[]).map(code =>
    ({ code, message: '', entityType: 'place', entityId: id })) : [];
  return { contract: structureContract, success: true, segmentReceiptOriginals: graph.segmentReceiptOriginals, data: data as T, affected, deletedIds, warnings };
}

/** Sends one explicitly confirmed Region disposition through its typed receipt route. */
export function submitRegionDeletion<T>(endpoint: string, tripId: string, sourceId: string, token: string,
  payload: object): Promise<EditorMutationResult<T>> {
  const route = structureRoute(endpoint, tripId, 'region-delete', { type: 'region', id: sourceId });
  return sendStructureMutation(endpoint, token, route, payload);
}

/** Pins the retained Region order generation before a deliberate fresh reorder review. */
export async function regionOrderReview(endpoint: string): Promise<number | undefined> {
  const scope = dispatchAuthority(endpoint);
  const route = structureRoute(endpoint, scope.tripId, 'region-order', { type: 'trip', id: scope.tripId });
  const row = await readCustody(scope.account, scope.tripId);
  const draft = row.structure?.drafts[structureDraftKey(route)];
  return draft?.review ? draft.generation : undefined;
}

/** Queues authored edits for this form, advancing only from a committed stage. */
export async function saveStructureIntent(endpoint: string, kind: string, target: StructureRoute['target'],
  payload: object, draftId?: string, formSession?: symbol, reviewedGeneration?: number): Promise<StructureDraftVersion> {
  const scope = dispatchAuthority(endpoint);
  const route = structureRoute(endpoint, scope.tripId, kind, target);
  const revision = revisionKey(scope, route, draftId);
  const prior = stagedIntents.get(revision);
  const intent: StagedIntent = prior && prior.formSession === formSession ? prior : { formSession };
  const ready = prior?.latest?.catch(error => {
    // A storage error can be retried from the last committed generation. A stale form must be reviewed.
    if (reviewedGeneration === undefined && prior === intent && error instanceof StaleStructureDraft) throw error;
  });
  const staged = Promise.resolve(ready).then(async () => {
    const { key, generation } = await persistStructure(scope, route, payload, draftId, reviewedGeneration ?? intent.generation, reviewedGeneration !== undefined);
    intent.generation = generation;
    return { key, generation };
  });
  intent.latest = staged;
  stagedIntents.set(revision, intent);
  try { return await staged; }
  finally { notifyStructureCustody(); }
}

/** Releases a cancelled review's own generation without discarding any possible dispatch. */
export async function cancelStructureReview(scope: ReturnType<typeof dispatchAuthority>, route: StructureRoute,
  staged: StructureDraftVersion, formSession: symbol): Promise<void> {
  await discardUnsentReview(scope, staged);
  const revision = revisionKey(scope, route);
  if (stagedIntents.get(revision)?.formSession === formSession) stagedIntents.delete(revision);
  notifyStructureCustody();
}

/** An old hold has no proof and may only be acknowledged locally after inspecting the current Trip. */
export const legacyRegionHoldKey = (account: string, trip: string): string =>
  `wayfarer:region-deletion:v1:${location.origin}:${account}:${trip}`;
export const legacyRegionHold = (account: string, trip: string): string | null => localStorage.getItem(legacyRegionHoldKey(account, trip));
