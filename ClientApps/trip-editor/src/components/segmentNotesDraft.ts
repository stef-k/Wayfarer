import { message } from '../../../../wwwroot/js/localization/messages.js';
import { computed, ref, watch, type Ref } from 'vue';
import { EditorSegmentConflictError } from '../api/tripEditorApi';
import type { EditorMutationResult, EditorSegment, EditorSegmentConflict, EditorSegmentDraft, EditorSegmentSaveRequest, EditorSegmentWaypointDraftRow, EditorTripState } from '../types';
import { buildSegmentRequest, toSegmentDraft } from './regionPlaceDrafts';
import { confirm } from '../composables/useConfirmDialog';
import { aggregateSegmentPlan, segmentDraftOriginals, sendSegment, stageSegment, type SegmentPlan } from '../recovery/segmentDispatch';
import { structureRoute } from '../recovery/structureRoutes';

/** Existing aggregate fields remain a single intent with their pinned route token, separate from Notes display/originals. */
const routeIntent = (draft: EditorSegmentDraft, request = buildSegmentRequest(draft)): string => {
  const { notesHtml: _notes, title: _title, aggregateConcurrencyToken: _token, ...route } = request;
  return JSON.stringify({ ...route, transportProfileId: draft.transportProfileId });
};

/** Requires a complete published route view before adopting a Segment save or a Place lifecycle effect. */
export const completeSegment = (next: EditorSegment): boolean => {
  const nullableString = (value: unknown): boolean => value === null || typeof value === 'string';
  const nullableNumber = (value: unknown): boolean => value === null || typeof value === 'number' && Number.isFinite(value);
  const geometry = (value: EditorSegment['route']): boolean => value === null
    || value?.type === 'LineString' && Array.isArray(value.coordinates) && value.coordinates.length >= 2
      && value.coordinates.every(c => Array.isArray(c) && c.length === 2 && c.every(n => typeof n === 'number' && Number.isFinite(n)));
  return typeof next?.id === 'string' && typeof next.tripId === 'string' && typeof next.notesHtml === 'string'
    && typeof next.originalRouteToken === 'string' && next.originalRouteToken.length > 0
    && typeof next.aggregateConcurrencyToken === 'string' && next.aggregateConcurrencyToken.length > 0
    && Array.isArray(next.waypointPlaceIds) && Array.isArray(next.waypointRouteVertexIndices)
    && nullableString(next.fromPlaceId) && nullableString(next.toPlaceId) && nullableString(next.transportProfileId)
    && (next.title === undefined || nullableString(next.title))
    && typeof next.mode === 'string' && nullableNumber(next.estimatedDistanceKm) && nullableNumber(next.estimatedDurationMinutes)
    && ['Manual', 'Automatic'].includes(next.estimatedDurationSource) && geometry(next.route) && geometry(next.effectiveRoute)
    && next.waypointPlaceIds.every(id => typeof id === 'string')
    && next.waypointRouteVertexIndices.length === next.waypointPlaceIds.length
    && next.waypointRouteVertexIndices.every(i => i === null || Number.isInteger(i))
    && typeof next.capabilities?.canEdit === 'boolean' && typeof next.displayOrder === 'number';
};

/** Compares the two published JSON views without making object property order part of the wire contract. */
const samePublishedValue = (left: unknown, right: unknown): boolean => {
  if (left === right) return true;
  if (!left || !right || typeof left !== 'object' || typeof right !== 'object' || Array.isArray(left) !== Array.isArray(right)) return false;
  const keys = Object.keys(left);
  return keys.length === Object.keys(right).length && keys.every(key => Object.hasOwn(right, key)
    && samePublishedValue((left as Record<string, unknown>)[key], (right as Record<string, unknown>)[key]));
};

/** Segment create/update publishes one matching Segment, an optional unique Segment order, and no unrelated mutations. */
const validateComplete = (result: EditorMutationResult<EditorSegment>, tripId: string, segmentId: string | null): void => {
  const next = result?.data;
  const affected = result?.affected;
  const unrelated = ['regions', 'places', 'areas', 'tags'] as const;
  const emptyOrders = [affected?.placeOrdersByRegionId, affected?.areaOrdersByRegionId].every(value => value !== null
    && typeof value === 'object' && !Array.isArray(value) && Object.keys(value).length === 0);
  if (result?.success !== true || !completeSegment(next) || !next.id || next.tripId !== tripId || segmentId !== null && next.id !== segmentId
    || typeof next.hasCustomRoute !== 'boolean' || typeof next.capabilities.canDelete !== 'boolean'
    || !next.originalValues || !Object.hasOwn(next.originalValues, 'notesHtml')
    || next.originalValues.notesHtml !== null && typeof next.originalValues.notesHtml !== 'string'
    || (next.originalValues.notesHtml ?? '') !== next.notesHtml
    || !Array.isArray(affected?.segments) || affected.segments.length !== 1 || !samePublishedValue(affected.segments[0], next)
    || unrelated.some(key => !Array.isArray(affected[key]) || affected[key].length !== 0)
    || !emptyOrders || [affected.metadata, affected.regionOrder, affected.tagOrder, affected.visitProgress, affected.options].some(value => value != null)
    || affected.segmentOrder != null && (!Array.isArray(affected.segmentOrder) || !affected.segmentOrder.every(id => typeof id === 'string')
      || new Set(affected.segmentOrder).size !== affected.segmentOrder.length || !affected.segmentOrder.includes(next.id))
    || segmentId === null && !affected.segmentOrder?.includes(next.id)
    || [...unrelated, 'segments' as const].some(key => !Array.isArray(result.deletedIds?.[key]) || result.deletedIds[key].length !== 0)
    || !Array.isArray(result.warnings) || result.warnings.some(warning => typeof warning?.code !== 'string' || typeof warning.message !== 'string'
      || warning.entityType !== null && typeof warning.entityType !== 'string' || warning.entityId !== null && typeof warning.entityId !== 'string'))
    throw new Error('The Segment save acknowledgement is incomplete. Keep your draft and review the unknown outcome.');
};

/** Binds Notes-only acknowledgements and feedback to the originating editor session. */
export const createSegmentNotesDraft = (options: {
  draft: EditorSegmentDraft;
  ownerState: () => EditorTripState;
  active: () => boolean;
  baseline: Ref<EditorSegmentDraft>;
  isSaving: Ref<boolean>;
  current: () => EditorSegment | null;
  tripId: () => string;
  routeAuthored: () => boolean;
  endpoint: () => string;
  antiforgery: () => string;
  resetFeedback: () => void;
  applyError: (error: unknown, fallback: string, rows?: EditorSegmentWaypointDraftRow[]) => void;
  buildRequest: () => EditorSegmentSaveRequest;
  accepted: (result: EditorMutationResult<EditorSegment>, wasCreate: boolean) => void;
  showConflict: (conflict: EditorSegmentConflict) => void;
}) => {
  const { draft, baseline, isSaving } = options;
  let originals = segmentDraftOriginals(options.ownerState(), null);
  let formSession = Symbol();
  let localId: string | undefined;
  let revision = 0;
  let suppressStage = false;
  let pendingStage: ReturnType<typeof stageSegment> | undefined;
  let acceptedProposalId: string | undefined;
  let submittedTitle = '';
  let originalTitle: string | null | undefined;
  const pending = ref(false);
  const uncertain = ref(false);
  const routeHeld = ref(false);
  const session = ref(0);
  // Notes adoption is independent of route/session identity and local v-model echoes.
  const notesAdoption = ref(0);
  let original: string | null | undefined;
  let routeChangedDuringSave = false;
  let submittedNotes: string | null | undefined;

  /** Takes only server-origin evidence, never inferring null from the displayed blank editor. */
  const pin = (segment: EditorSegment | null): void => {
    original = segment?.originalValues?.notesHtml;
    originalTitle = segment?.originalValues?.title;
  };

  /** Explicit open/reset/discard retires all late feedback and the old saving gate. */
  const reset = (segment: EditorSegment | null, install?: () => void): void => {
    suppressStage = true;
    try {
      install?.();
      resetSession(segment);
    } finally { suppressStage = false; }
  };

  /** Discards only the local editing session, respecting existing durable recovery holds. */
  function resetSession(segment: EditorSegment | null): void {
    revision++;
    session.value++;
    formSession = Symbol();
    localId = undefined;
    pendingStage = undefined;
    acceptedProposalId = undefined;
    originals = segmentDraftOriginals(options.ownerState(), segment?.id ?? null);
    draft.durationIntent = 'keep';
    installDurationControls();
    pending.value = uncertain.value = routeHeld.value = false;
    isSaving.value = false;
    pin(segment);
  }

  /** Updates displayed eligibility from the same edit-start values used to issue a duration original. */
  function installDurationControls(): void {
    draft.durationAvailable = originals.duration?.canSetManual ?? false;
    draft.durationSavedInputs = originals.duration?.savedInputs;
  }

  watch([() => routeIntent(draft, options.buildRequest()), options.routeAuthored], () => {
    if (pending.value) routeChangedDuringSave = true;
  }, { flush: 'sync' });
  watch(options.current, next => {
    if (!next || next.id !== draft.id || pending.value || uncertain.value || routeHeld.value) return;
    const titleDirty = draft.title !== baseline.value.title;
    if (!titleDirty) {
      draft.title = baseline.value.title = toSegmentDraft(next).title;
      originalTitle = next.originalValues?.title;
    }
    if (buildSegmentRequest(draft).notesHtml !== buildSegmentRequest(baseline.value).notesHtml || titleDirty) return;
    const previousNotes = draft.notesHtml;
    draft.notesHtml = baseline.value.notesHtml = toSegmentDraft(next).notesHtml;
    if (draft.notesHtml !== previousNotes) notesAdoption.value++;
    pin(next);
    // Parent refresh alone never silently rebases the aggregate token or route dependencies.
  });

  /** A hold remains dirty even when a newer reversal equals the old display baseline. */
  const held = computed(() => pending.value || uncertain.value || routeHeld.value);
  const onlyNotes = (proposal: boolean): boolean => Boolean(draft.id) && !proposal && !options.routeAuthored()
    && (!draft.durationIntent || draft.durationIntent === 'keep')
    && routeIntent(draft) === routeIntent(baseline.value)
    && (buildSegmentRequest(draft).notesHtml !== buildSegmentRequest(baseline.value).notesHtml || draft.title !== baseline.value.title);

  /** Blocks replay after uncertainty and implicit token advancement over a later route/proposal intention. */
  const blocked = (): boolean => {
    const message = uncertain.value
      ? 'The earlier Segment save has an unknown outcome. Keep your draft and explicitly review current saved state before saving again.'
      : routeHeld.value ? 'Route edits began during the earlier Segment save. Keep your route draft and explicitly review/reset current saved state before saving.' : null;
    if (message) options.applyError(new Error(message), message);
    return message !== null;
  };

  /** Rejects incomplete success before any local base or parent slice can change. */
  const validate = (result: EditorMutationResult<EditorSegment>, expectedTitle?: string | null): EditorSegment => {
    const next = result?.data;
    if (result?.success !== true || next?.id !== draft.id || next.tripId !== options.current()?.tripId
      || typeof next.notesHtml !== 'string' || !next.originalValues || !Object.hasOwn(next.originalValues, 'notesHtml')
      || next.originalValues.notesHtml !== null && typeof next.originalValues.notesHtml !== 'string'
      || (next.originalValues.notesHtml ?? '') !== next.notesHtml
      || expectedTitle !== undefined && (next.title !== expectedTitle || next.originalValues?.title !== expectedTitle)
      || !completeSegment(next)
      || result.affected?.segments?.length !== 1 || JSON.stringify(result.affected.segments[0]) !== JSON.stringify(next))
      throw new Error('The Segment Notes save acknowledgement is incomplete. Keep your draft and review the unknown outcome.');
    return next;
  };

  /** Freezes the selected mode, scalar originals and exact saved-route inputs for this revision. */
  const plan = (): SegmentPlan => {
    const preview = options.buildRequest();
    const accepted = preview.proposal?.proposalId === acceptedProposalId && acceptedProposalId !== undefined;
    const request = accepted ? preview : buildSegmentRequest(draft);
    const endpoint = options.endpoint();
    const tripId = options.tripId();
    const desired = buildSegmentRequest(draft).notesHtml;
    const notesChanged = desired !== buildSegmentRequest(baseline.value).notesHtml;
    const titleChanged = draft.title !== baseline.value.title;
    const scalars = {
      expected: { ...(notesChanged ? { notesHtml: original } : {}), ...(titleChanged ? { title: originalTitle ?? null } : {}) },
      changes: { ...(notesChanged ? { notesHtml: desired ?? '' } : {}), ...(titleChanged ? { title: draft.title.trim() || null } : {}) }
    };
    if (draft.id && onlyNotes(accepted)) return {
      route: structureRoute(endpoint, tripId, 'segment-fields', { type: 'segment', id: draft.id }), payload: scalars
    };
    if (draft.id) {
      if (!draft.originalRouteToken || original === undefined) throw new Error('Original Segment evidence is unavailable. Reload and review.');
      request.contract = 'segment-route-notes-1';
      request.originalRouteToken = draft.originalRouteToken;
      if (notesChanged || titleChanged) Object.assign(request, scalars);
      delete request.notesHtml;
      delete request.aggregateConcurrencyToken;
    }
    if (draft.durationIntent === 'resetAutomatic') request.durationChange = { kind: 'resetAutomatic' };
    if (draft.durationIntent === 'setManual') request.durationChange = {
      kind: 'setManual', minutes: draft.estimatedDurationMinutes === '' ? -1 : Number(draft.estimatedDurationMinutes)
    };
    return aggregateSegmentPlan(endpoint, tripId, draft.id, request,
      originals.anchors(request, options.ownerState().segmentReceiptOriginals), originals.order, originals.duration,
      draft.id ? '' : localId ??= crypto.randomUUID());
  };

  /** Advances local intent synchronously and queues its matching cross-tab CAS before any preview or permit. */
  watch(() => [JSON.stringify(options.buildRequest()), draft.title, draft.durationIntent, options.routeAuthored(), session.value],
    () => {
      revision++;
      if (suppressStage || !options.active()) return;
      if (!onlyNotes(false) && !options.routeAuthored() && (!draft.durationIntent || draft.durationIntent === 'keep') &&
          routeIntent(draft) === routeIntent(baseline.value) && draft.title === baseline.value.title &&
          buildSegmentRequest(draft).notesHtml === buildSegmentRequest(baseline.value).notesHtml && !pendingStage) return;
      try {
        pendingStage = stageSegment(options.endpoint(), plan(), formSession);
        void pendingStage.catch(() => { /* A deliberate Save presents the storage or generation failure. */ });
      } catch {
        // A not-yet-authorized form remains editable. Save will report the missing authority.
      }
    }, { flush: 'sync' });

  /** Adopts only a validated complete acknowledgement, retaining any newer Notes obligation. */
  const acceptComplete = (next: EditorSegment): EditorSegmentDraft => {
    const previousNotes = draft.notesHtml;
    const incoming = toSegmentDraft(next);
    const retainedTitle = draft.title !== submittedTitle ? draft.title : incoming.title;
    const newer = buildSegmentRequest(draft).notesHtml !== submittedNotes ? draft.notesHtml : null;
    pending.value = false;
    if (routeChangedDuringSave) {
      // Creation installs only its persisted identity; later route work still requires explicit review/reset.
      if (!draft.id) draft.id = baseline.value.id = next.id;
      // Later route/proposal work retains its original evidence until explicit review/reset.
      baseline.value.title = incoming.title;
      draft.title = retainedTitle;
      baseline.value.notesHtml = incoming.notesHtml;
      draft.notesHtml = newer ?? incoming.notesHtml;
      routeHeld.value = true;
    } else {
      baseline.value = JSON.parse(JSON.stringify(incoming)) as EditorSegmentDraft;
      Object.assign(draft, incoming, { notesHtml: newer ?? incoming.notesHtml, title: retainedTitle });
    }
    if (draft.notesHtml !== previousNotes) notesAdoption.value++;
    pin(next);
    return incoming;
  };

  /** Reserves and sends at most one fully staged invocation, with a final live check before fetch. */
  const save = async (): Promise<void> => {
    if (isSaving.value || blocked()) return;
    const attempt = session.value;
    const currentAttempt = (): boolean => attempt === session.value && options.active();
    const rows = draft.waypointRows.map(row => ({ ...row }));
    const segmentId = draft.id;
    const endpoint = options.endpoint();
    const tripId = options.tripId();
    pending.value = isSaving.value = true;
    options.resetFeedback();
    try {
      if (draft.proposalHasTotal === false && draft.durationIntent && draft.durationIntent !== 'keep')
        throw new Error('Select Keep duration before saving this proposal.');
      acceptedProposalId = options.buildRequest().proposal?.proposalId;
      const frozen = plan();
      if (frozen.route.kind === 'segment-fields' && original === undefined)
        throw new Error('Original Segment Notes are unavailable. Reload and review.');
      const formRevision = revision;
      const current = (): boolean => currentAttempt() && revision === formRevision &&
        options.endpoint() === endpoint && options.tripId() === tripId && draft.id === segmentId;
      const staged = stageSegment(endpoint, frozen, formSession);
      pendingStage = staged;
      await staged;
      if (!current()) return;
      submittedNotes = buildSegmentRequest(draft).notesHtml;
      submittedTitle = draft.title;
      routeChangedDuringSave = false;
      const result = await sendSegment<EditorSegment>(endpoint, options.antiforgery(), frozen, current, () => confirm({
        title: message('Editor.ClearCustomRouteQuestion', 'Clear custom route?'),
        message: message('Editor.SegmentConflictClear', 'This change clears the saved custom route and waypoint positions on that route. Confirm to save, or keep editing.'),
        confirmLabel: message('Editor.ClearCustomRouteSave', 'Clear route and save'),
        cancelLabel: message('Shell.KeepEditing', 'Keep editing'), variant: 'warning'
      }));
      if (!result || !current()) return;
      if (frozen.route.kind === 'segment-fields') validate(result);
      else validateComplete(result, tripId, segmentId);
      suppressStage = true;
      try {
        options.accepted(result, segmentId === null);
        originals = segmentDraftOriginals({ ...options.ownerState(), segmentReceiptOriginals: result.segmentReceiptOriginals,
          segmentsById: { ...options.ownerState().segmentsById, [result.data.id]: result.data } }, result.data.id);
        draft.durationIntent = 'keep';
        acceptedProposalId = undefined;
        installDurationControls();
        pendingStage = undefined;
        formSession = Symbol();
      } finally { suppressStage = false; }
    } catch (error) {
      if (!currentAttempt()) return;
      uncertain.value = false;
      if (error instanceof EditorSegmentConflictError) options.showConflict(error.conflict);
      options.applyError(error, 'Segment save failed.', rows);
    } finally {
      // Successful creation replaces the visible target. This session still owns its saving indicator.
      if (attempt === session.value) pending.value = isSaving.value = false;
    }
  };

  return { session, notesAdoption, held, save, reset, acceptComplete, retainRoute: () => routeHeld.value };
};
