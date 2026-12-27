import { affected } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { captureMutationPublication } from '../api/tripEditorApi';
import type { EditorMutationResult, EditorSegmentSaveRequest, EditorTripState } from '../types';
import { keysAre, rejectDuplicateMembers } from './receiptV2';
import { object, utc } from './receiptStructureResults';
import { dispatchAuthority, dispatchVersion, segmentContract, structureRoute, type StructureRoute } from './structureRoutes';
import { cancelStructureReview, saveStructureIntent, sendStructureMutation } from './structureMutation';
import { validSegmentOrder, validSegmentRemovals } from './segmentReceiptResults';
import type { AnchorOriginal, DurationOriginal, SegmentReceiptOriginals } from './segmentOwner';

export type SegmentPlan = { route: StructureRoute; payload: object; localId?: string };

/** Captures an edit-start duration token and original Place comparisons without adopting incidental refreshes. */
export function segmentDraftOriginals(state: EditorTripState, id: string | null) {
  const original = state.segmentReceiptOriginals;
  const anchors = new Map<string, AnchorOriginal>();
  const saved = id ? state.segmentsById[id] : null;
  if (saved) capture([saved.fromPlaceId, saved.toPlaceId, ...saved.waypointPlaceIds], original);
  return { duration: id ? original?.durations[id] : undefined, order: original?.segmentOrder,
    anchors: (draft: EditorSegmentSaveRequest, latest?: SegmentReceiptOriginals) => {
      const ids = [...new Set([draft.fromPlaceId, draft.toPlaceId, ...draft.waypointPlaceIds,
        saved?.fromPlaceId, saved?.toPlaceId, ...(saved?.waypointPlaceIds ?? [])].filter((id): id is string => !!id))].sort();
      capture(ids, latest);
      return ids.map(id => {
        const anchor = anchors.get(id);
        if (!anchor) throw new Error('Original Segment anchors are unavailable. Reload and review.');
        return anchor;
      });
    }
  };

  function capture(ids: (string | null)[], snapshot?: SegmentReceiptOriginals): void {
    for (const id of ids) {
      if (!id || anchors.has(id)) continue;
      const row = snapshot?.anchors.find(item => item.placeId === id);
      if (row) anchors.set(id, row);
    }
  }
}

/** Adds the exact protected route and captured originals to a complete form request. */
export function aggregateSegmentPlan(endpoint: string, tripId: string, id: string | null,
  request: EditorSegmentSaveRequest, anchors: AnchorOriginal[], order: SegmentReceiptOriginals['segmentOrder'] | undefined,
  duration: DurationOriginal | undefined, localId: string): SegmentPlan {
  if (id && request.durationChange && !duration || !id && !order)
    throw new Error('Original Segment values are unavailable. Reload and review.');
  return id ? { route: structureRoute(endpoint, tripId, 'segment-save', { type: 'segment', id }),
    payload: { expected: { anchors, ...(request.durationChange ? { durationToken: duration!.durationToken } : {}) }, value: request } }
    : { route: structureRoute(endpoint, tripId, 'segment-create', { type: 'trip', id: tripId }), localId,
      payload: { expected: { anchors, segmentOrder: order }, value: request } };
}

/** Uses one durable generation across scalar and aggregate form revisions. */
export function stageSegment(endpoint: string, plan: SegmentPlan, session: symbol) {
  if (dispatchAuthority(endpoint).version !== dispatchVersion) throw new Error('Reload through verified Trip ingress before saving.');
  return saveStructureIntent(endpoint, plan.route.kind, plan.route.target, plan.payload, plan.localId, session);
}

/** Validates final route inputs and asks for consent before issuing the single Save permit. */
export async function sendSegment<T>(endpoint: string, token: string, plan: SegmentPlan, current: () => boolean,
  confirmClear: () => Promise<boolean>): Promise<EditorMutationResult<T> | null> {
  const publish = captureMutationPublication(plan.route.path);
  let clearHeader: string | undefined;
  if (!current()) return null;
  if (plan.route.kind === 'segment-save') {
    const confirmation = await confirmSegmentRoute(endpoint, token, plan, dispatchAuthority(endpoint), current, confirmClear);
    if (confirmation === null) return null;
    clearHeader = confirmation;
  }
  const result = await sendStructureMutation<T>(endpoint, token, plan.route, plan.payload, plan.localId, { current, clearHeader });
  publish(result);
  return result;
}

/** Captures and reviews the selected deletion and full sibling effect before obtaining its permit. */
export async function deleteProtectedSegment<T>(endpoint: string, token: string, graph: EditorTripState, id: string,
  current: () => boolean, confirmDelete: (hasPlanning: boolean, viaCount: number) => Promise<boolean>): Promise<EditorMutationResult<T> | null> {
  const original = graph.segmentReceiptOriginals;
  const materialToken = original?.materialTokens[id];
  const segment = graph.segmentsById[id];
  if (!original || !materialToken || !segment) throw new Error('Original Segment material is unavailable.');
  const payload = { expected: { materialToken, segmentOrder: original.segmentOrder } };
  const plan = { route: structureRoute(endpoint, graph.tripId, 'segment-delete', { type: 'segment', id }), payload };
  const publish = captureMutationPublication(plan.route.path);
  const scope = dispatchAuthority(endpoint);
  const session = Symbol();
  const staged = await stageSegment(endpoint, plan, session);
  const cancel = async () => {
    await cancelStructureReview(scope, plan.route, staged, session);
    return null;
  };
  if (!current()) return cancel();
  const reply = await preview(endpoint, token, id, 'deletion', payload);
  const survivors = original.segmentOrder.filter(row => row.id !== id);
  if (!keysAre(reply, ['contract', 'tripId', 'segmentId', 'title', 'hasPlanning', 'removedWaypoints', 'resultingSegmentOrder', 'confirmation']) ||
      reply.title !== (segment.title ?? null) || reply.hasPlanning !== (segment.planning != null) ||
      !validSegmentRemovals(reply.removedWaypoints, id, [], false) ||
      segment.waypointPlaceIds.length !== reply.removedWaypoints.length ||
      !reply.removedWaypoints.every((row, i) => row.placeId === segment.waypointPlaceIds[i]) ||
      !validSegmentOrder(reply.resultingSegmentOrder, true) || reply.resultingSegmentOrder.length !== survivors.length ||
      !reply.resultingSegmentOrder.every((row, i) => row.id === survivors[i].id))
    throw new Error('Segment deletion preview is incomplete.');
  const confirmationToken = consent(reply.confirmation);
  if (!current() || !await confirmDelete(reply.hasPlanning === true, reply.removedWaypoints.length) || !current()) return cancel();
  const result = await sendStructureMutation<T>(endpoint, token, plan.route, { confirmationToken }, undefined, { current, reviewed: payload });
  publish(result);
  return result;
}

/** Uses the edit-start complete sparse order and sends one normalized order receipt. */
export async function orderProtectedSegments<T>(endpoint: string, token: string, graph: EditorTripState,
  segmentIds: string[], current: () => boolean): Promise<EditorMutationResult<T>> {
  const original = graph.segmentReceiptOriginals;
  if (!original) throw new Error('Original Segment order is unavailable.');
  const route = structureRoute(endpoint, graph.tripId, 'segment-order', { type: 'trip', id: graph.tripId });
  const publish = captureMutationPublication(route.path);
  const result = await sendStructureMutation<T>(endpoint, token, route,
    { expected: { segmentOrder: original.segmentOrder }, segmentIds }, undefined, { current });
  publish(result);
  return result;
}

/** Resolves preview only from the expected literal same-origin endpoint and typed target. */
async function preview(endpoint: string, token: string, id: string, kind: 'route-clear' | 'deletion', payload: object,
  scope: { tripId: string; replacementBase?: string } = dispatchAuthority(endpoint)) {
  const response = await fetch(`${endpoint}/segments/${id}/${kind}-preview`, {
    method: 'POST', cache: 'no-store', credentials: 'same-origin',
    headers: { Accept: 'application/json', 'Content-Type': 'application/json', RequestVerificationToken: token },
    body: JSON.stringify({ receiptContract: segmentContract,
      ...(kind === 'route-clear' && affected('segment-save', payload) ? { replacementBase: scope.replacementBase } : {}), ...payload })
  });
  if (response.redirected || response.status !== 200) throw new Error('Segment preview unavailable. Review current saved values.');
  const body = await response.text();
  rejectDuplicateMembers(body, false);
  const reply: unknown = JSON.parse(body);
  if (!object(reply) || reply.contract !== segmentContract || reply.tripId !== scope.tripId || reply.segmentId !== id)
    throw new Error('Uncorrelated Segment preview.');
  return reply;
}

/** Checks the required opaque consent grammar before showing a confirmation. */
function consent(value: unknown): string {
  if (!object(value) || !keysAre(value, ['token', 'expiresAt']) || typeof value.token !== 'string' ||
      !/^[A-Za-z0-9_-]+$/u.test(value.token) || !utc(value.expiresAt) || Date.parse(value.expiresAt) <= Date.now())
    throw new Error('Segment consent is unavailable. Review current saved values.');
  return value.token;
}

/** Acquire fresh route-clear consent against the exact comparison frozen for this invocation. */
export async function confirmSegmentRoute(endpoint: string, token: string, plan: SegmentPlan,
  scope: { tripId: string; replacementBase?: string }, current: () => boolean, confirmClear: () => Promise<boolean>) {
  let clearHeader: string | undefined;
  const target = plan.route.target.id;
  const reply = await preview(endpoint, token, target, 'route-clear', plan.payload, scope);
  if (!keysAre(reply, ['contract', 'tripId', 'segmentId', 'requiresConfirmation', 'confirmation']) ||
      typeof reply.requiresConfirmation !== 'boolean' || (!reply.requiresConfirmation && reply.confirmation !== null))
    throw new Error('Segment route preview is incomplete.');
  if (!current()) return null;
  if (reply.requiresConfirmation) {
    clearHeader = consent(reply.confirmation);
    if (!await confirmClear() || !current()) return null;
  }
  return clearHeader;
}
