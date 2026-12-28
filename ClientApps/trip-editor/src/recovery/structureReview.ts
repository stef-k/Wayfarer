import { validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { preparePlaceStructure } from '../api/tripEditorApi';
import { placeMaterialOriginal, placeOrderOriginals, placeStructureRequest,
  validatePlaceStructurePreview, type PlaceStructureRequest } from '../components/placeStructuralEditing';
import type { EditorSegmentSaveRequest, EditorTripState } from '../types';
import { access, CustodyRefusal, requireGeneration, type Custody } from './custody';
import { destinationLabel } from './destinationLabel';
import { planningOverlap, planningReviewHeld } from './planningOverlap';
import { issueStructure, KnownUnsentStructure, sendStructure } from './receiptStructure';
import { aggregateSegmentPlan, confirmSegmentRoute, segmentDraftOriginals } from './segmentDispatch';
import { rememberStructure, releaseUnsentStructure, reserveStructure, targetRow, type StructureDraft } from './structureCustody';
import { footprintsOverlap, structureFootprint } from './structureFootprint';
import { readStructureOwner } from './structureOwner';
import { structureRoute } from './structureRoutes';

type Fields = Record<string, unknown>;
type Intent = { changes?: Fields; expected?: Fields; value?: EditorSegmentSaveRequest };

/** Read the authored portion only. Never present tokens or opaque originals as proposed values. */
export function proposedFields(draft: StructureDraft): Fields {
  const { changes, value } = draft.payload as Intent;
  if (changes) return changes;
  if (!value) return {};
  return { ...(value.changes ?? { notesHtml: value.notesHtml, ...(Object.hasOwn(value, 'title') ? { title: value.title } : {}) }), mode: value.mode,
    fromPlaceId: value.fromPlaceId, waypointPlaceIds: value.waypointPlaceIds, toPlaceId: value.toPlaceId,
    route: value.route?.coordinates, estimatedDistanceKm: value.estimatedDistanceKm,
    duration: value.durationChange?.kind === 'resetAutomatic' ? 'resetAutomatic' :
      value.durationChange?.kind === 'setManual' ? value.durationChange.minutes : value.estimatedDurationMinutes };
}

/** Refresh only explicitly submitted originals, preserving clear versus omitted. */
function scalarExpected(original: Fields, expected: Fields = {}): Fields {
  return Object.fromEntries(Object.keys(expected).map(key => {
    if (!Object.hasOwn(original, key)) throw new CustodyRefusal('review');
    return [key, original[key]];
  }));
}

/** Rebuild the dependency vector, never an old provider approval or an invented route. */
function segmentIntent(graph: EditorTripState, id: string, endpoint: string, value: EditorSegmentSaveRequest) {
  const saved = graph.segmentsById[id];
  if (!saved.originalValues || value.proposal) throw new CustodyRefusal('review');
  const originals = segmentDraftOriginals(graph, id);
  const updated = value.contract ? { ...value, originalRouteToken: saved.originalRouteToken,
    expected: scalarExpected(saved.originalValues, value.expected) } :
    { ...value, aggregateConcurrencyToken: saved.aggregateConcurrencyToken };
  return aggregateSegmentPlan(endpoint, graph.tripId, id, updated, originals.anchors(updated, graph.segmentReceiptOriginals), undefined,
    originals.duration, '').payload;
}

/** Rebuild selected evidence only from the same authorized target, rejecting a missing destination. */
function compare(graph: EditorTripState, endpoint: string, draft: StructureDraft) {
  const { kind, target } = draft.route;
  const entity = targetRow(graph, target.type, target.id);
  if (!validBase(graph.replacementBase) || !entity?.originalValues) throw new CustodyRefusal('review');
  const intent = draft.payload as Intent;
  let payload: object;
  if (kind === 'place-save') {
    const place = placeMaterialOriginal(graph.placesById[target.id]);
    const changes = (draft.payload as PlaceStructureRequest).changes;
    if (changes.regionId && changes.regionId === place.regionId) throw new CustodyRefusal('review');
    payload = placeStructureRequest(changes, {}, place, placeOrderOriginals(graph));
  } else if (kind === 'segment-save' && intent.value) {
    payload = segmentIntent(graph, target.id, endpoint, intent.value);
  } else {
    payload = { expected: scalarExpected(entity.originalValues as Fields, intent.expected), changes: intent.changes };
  }
  const destination = destinationLabel(graph, target);
  // Protected route and duration tokens are randomized per read. Compare the actual facts,
  // then submit the exact adopted tokens so the server still checks hidden dependencies.
  const comparison = JSON.stringify({ payload, destination, base: graph.replacementBase,
    segments: relatedSegments(graph, draft), duration: graph.segmentReceiptOriginals?.durations[target.id] },
    (key, value) => ['aggregateConcurrencyToken', 'originalRouteToken', 'durationToken', 'externalRouting'].includes(key) ? undefined : value);
  return { payload, replacementBase: graph.replacementBase, destination, comparison };
}

/** Bind saved routes that can be affected by changing this Place or Segment. */
export function relatedSegments(graph: EditorTripState, draft: StructureDraft) {
  const { kind, target } = draft.route;
  if (kind === 'segment-save') return [graph.segmentsById[target.id]];
  if (kind !== 'place-save') return [];
  return Object.values(graph.segmentsById).filter(segment =>
    [segment.fromPlaceId, segment.toPlaceId, ...segment.waypointPlaceIds].includes(target.id));
}

/** Hide obsolete approval immediately when the displayed owner facts have changed. */
export function approved(graph: EditorTripState, draft: StructureDraft): boolean {
  if (!draft.adopted || draft.review) return false;
  try { return compare(graph, '', draft).comparison === draft.comparison; }
  catch { return false; }
}

/** An accepted provider preview must be renewed using the ordinary route editor. */
export function requiresProposal(draft: StructureDraft): boolean {
  return !!(draft.payload as Intent).value?.proposal;
}

/** No comparison is actionable while another invocation can still affect it. */
export function available(row: Custody, draft: StructureDraft): boolean {
  const footprint = structureFootprint(draft.route, draft.payload);
  return !planningReviewHeld(row, footprint) && ![...(row.structure?.attempts ?? []), ...(row.structure?.dependents ?? [])]
    .some(hold => footprintsOverlap(footprint, hold.footprint));
}

/** Read-only graph qualification and the same conditional local transaction serve both gestures. */
export async function reviewStructure(view: Custody, key: string, shown: EditorTripState, endpoint: string,
  current: () => boolean, save: boolean, token: string, confirmClear: (placeRoutes?: number) => Promise<boolean>): Promise<void> {
  const draft = view.structure?.drafts[key];
  if (!draft || !available(view, draft)) throw new CustodyRefusal('held');
  const route = structureRoute(endpoint, view.tripId, draft.route.kind, draft.route.target);
  const footprint = structureFootprint(route, draft.payload);
  const overlap = planningOverlap(view, footprint, new Set()).signature;
  const prior = compare(shown, endpoint, draft);
  const owner = await readStructureOwner(endpoint, view.account, view.tripId, route.kind.startsWith('segment-'));
  const latest = compare(owner, endpoint, draft);
  if (prior.comparison !== latest.comparison) throw new CustodyRefusal('stale');
  await access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    const stored = row.structure?.drafts[key];
    if (!current() || !stored || planningOverlap(row, footprint, new Set()).signature !== overlap ||
        JSON.stringify(stored) !== JSON.stringify(draft) || !available(row, stored))
      throw new CustodyRefusal('stale');
    if (!save) {
      stored.authoredRevision ??= stored.generation;
      stored.original ??= { payload: stored.payload, replacementBase: stored.replacementBase };
      Object.assign(stored, latest, { generation: ++row.generation, adopted: true, review: false });
    }
    return { next: row, value: undefined };
  });
  if (!save) return;
  if (!draft.adopted || draft.review || draft.comparison !== latest.comparison) throw new CustodyRefusal('review');
  let payload = draft.payload;
  let clearHeader: string | undefined;
  if (route.kind === 'place-save') {
    const prepared = await preparePlaceStructure(endpoint, 'places/' + route.target.id, token, payload as PlaceStructureRequest);
    validatePlaceStructurePreview(prepared, view.tripId, route.target.id, 'web-update');
    if (!current() || !await confirmClear(prepared.affectedSegmentIds.length)) return;
    payload = { ...payload, conditionToken: prepared.conditionToken, reviewed: true };
  } else if (route.kind === 'segment-save') {
    const consent = await confirmSegmentRoute(endpoint, token, { route, payload }, owner, current, confirmClear);
    if (consent === null) return;
    clearHeader = consent;
  }
  if (!current()) throw new CustodyRefusal('stale');
  const dispatch = await issueStructure(route, view.account, view.tripId, token,
    { replacementBase: latest.replacementBase, ...payload }, clearHeader);
  const attempt = await reserveStructure(view, key, dispatch, current);
  try {
    const evidence = await sendStructure(endpoint, token, attempt, current);
    await rememberStructure(view, attempt, evidence);
  } catch (error) {
    if (error instanceof KnownUnsentStructure) await releaseUnsentStructure(view, attempt);
    throw error;
  }
}
