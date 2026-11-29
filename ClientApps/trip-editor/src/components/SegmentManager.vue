<script setup lang="ts">
import { editorFieldError, editorProposalError } from '../editorValidation';
import { editorErrorText, editorOperationText, editorStatusText } from './editorFeedbackText';
import { date, message as localize } from '../../../../wwwroot/js/localization/messages.js';
import { computed, nextTick, onMounted, onUnmounted, reactive, ref, watch } from 'vue';
import { EditorValidationError } from '../api/tripEditorApi';
import { confirm } from '../composables/useConfirmDialog';
import type { EditorSurfaceController, EditorTarget } from '../composables/useEditorSurface';
import type { SegmentDraftRoutePreview } from '../map/leafletAdapter';
import type { EditorMutationResult, EditorSegment, EditorSegmentConflict, EditorSegmentDraft, EditorSegmentSaveRequest, EditorSegmentWaypointDraftRow, EditorTripState, ExternalRouteProposal, Guid } from '../types';
import { buildSegmentCreateTarget, buildSegmentEditTarget, segmentDraftKey } from './regionPlaceEditorTargets';
import { buildSegmentRequest, emptySegmentDraft, mapWaypointErrors, toSegmentDraft } from './regionPlaceDrafts';
import SegmentEditorSurface from './SegmentEditorSurface.vue';
import SegmentConflictNotice from './SegmentConflictNotice.vue';
import { beginSegmentRouteMapWork, stopSegmentRouteEdit, type SegmentRouteEditor, type SegmentRouteMapWorkLifecycleState } from './segmentRouteMapWork';
import { mutationFeedbackClass } from './useEditorMutationFeedback';
import { invokeSegmentRouteAction } from './segmentRouteWorkPolicy';
import type { EditorSegmentDraftPresentation, SegmentPresentationKey } from '../segments/editorSegmentPresentation';
import { resolveDraftSegmentPresentation, resolvePersistedSegmentPresentation } from '../segments/editorSegmentPresentation';
import { reverseSegmentDraftRoute } from '../segments/segmentPresentationResolver';
import { createSegmentRouteProposalDraftController, routeProposalDraftContextKey } from './segmentRouteProposalDraft';
import { createSegmentSemanticTaint } from './segmentSemanticTaint';
import { activateAuthoritativeSegment } from './segmentDraftActivation';
import { createSegmentNotesDraft } from './segmentNotesDraft';
import { deleteProtectedSegment, orderProtectedSegments } from '../recovery/segmentDispatch';
import type { EditorSegmentDeleteResult, EditorSegmentOrderResult } from '../types';

declare global {
  interface Window {
    Sortable?: {
      create: (element: HTMLElement, options: Record<string, unknown>) => { destroy: () => void };
    };
  }
}

const props = defineProps<{
  editorEndpoint: string;
  editorSurface: EditorSurfaceController;
  antiforgeryToken: string;
  hiddenSegmentIds: ReadonlySet<Guid>;
  routeEditor: SegmentRouteEditor;
  searchActive: boolean;
  segments: EditorSegment[];
  state: EditorTripState;
  activeSegmentKey: SegmentPresentationKey | null;
  selectSegment: (key: SegmentPresentationKey) => Promise<boolean>;
}>();

const emit = defineEmits<{
  dirtyStateChanged: [isDirty: boolean];
  hiddenSegmentIdsChanged: [ids: Set<Guid>];
  mutationApplied: [result: EditorMutationResult<unknown>];
  routeDraftPreviewChanged: [preview: SegmentDraftRoutePreview | null];
  activeSegmentDraftChanged: [snapshot: EditorSegmentDraftPresentation | null];
  activeSegmentCleared: [key: SegmentPresentationKey];
}>();

const segmentFields = ['fromPlaceId', 'toPlaceId', 'waypointPlaceIds', 'waypointRouteVertexIndices', 'aggregateConcurrencyToken', 'mode', 'estimatedDistanceKm', 'estimatedDurationMinutes', 'estimatedDurationSource', 'notesHtml', 'route', 'route.coordinates'];
const segmentFormId = 'trip-editor-segment-form';
const segmentList = ref<HTMLElement | null>(null);
const segmentListKey = ref(0);
const draft = reactive<EditorSegmentDraft>(emptySegmentDraft());
const createBaselineRequest = ref<EditorSegmentSaveRequest | null>(null);
const persistedBaseline = ref<EditorSegmentDraft>(emptySegmentDraft());
const isSaving = ref(false);
const isGenerating = ref(false);
const isOrdering = ref(false);
const validationErrors = ref<Record<string, string[]>>({});
const proposalError = ref<string | null>(null);
const segmentConflict = ref<EditorSegmentConflict | null>(null);
const saveError = ref<string | null>(null);
const lastSavedAt = ref<string | null>(null);
const routeMapWork = reactive<SegmentRouteMapWorkLifecycleState>({ work: null, stopEdit: null });
const routeProposalDraftRevision = ref(0);
const semanticTaint = createSegmentSemanticTaint();
/** Vue collects the persisted editor's template ref as an array inside the Segment list. */
type SegmentSurface = { focusNotes: () => void; focusRouteAction: () => boolean };
const segmentEditorSurface = ref<SegmentSurface | SegmentSurface[] | null>(null);
let unregisterHandler: (() => void) | null = null;
let sortable: { destroy: () => void } | null = null;
let sortableRetry: number | null = null;
let reorderSnapshotIds: Guid[] | null = null;

const activeSegment = computed(() => (draft.id ? props.state.segmentsById[draft.id] ?? null : null));
const isDraftOpen = computed(() => props.editorSurface.isTargetActive(activeSegmentTarget.value) || draft.id !== null || Boolean(draft.fromPlaceId || draft.toPlaceId || draft.mode || draft.estimatedDistanceKm || draft.estimatedDurationMinutes || draft.notesHtml || draft.route));
const baselineRequest = computed(() => draft.id ? buildSegmentRequest(persistedBaseline.value) : createBaselineRequest.value ?? buildSegmentRequest(emptySegmentDraft()));
const isDirty = computed(() => Boolean(draft.durationIntent && draft.durationIntent !== 'keep') || draft.title !== persistedBaseline.value.title || notes.held.value || routeProposalDraft.hasProposal.value || JSON.stringify(buildSegmentRequest(draft)) !== JSON.stringify(baselineRequest.value));
const statusText = computed(() => isSaving.value ? 'Saving...' : isOrdering.value ? 'Saving order...' : saveError.value ? 'Save failed' : isDirty.value ? 'Unsaved changes' : lastSavedAt.value ? `Saved ${lastSavedAt.value}` : 'Saved');
const formSummaryErrors = computed(() => Object.entries(validationErrors.value)
  .filter(([key]) => !segmentFields.includes(key) && !key.startsWith('waypoint.'))
  .flatMap(([key, messages]) => key === 'proposal' && proposalError.value ? [proposalError.value] : messages.map(editorFieldError)));
const activeSegmentTarget = computed<EditorTarget>(() => draft.id && activeSegment.value
  ? buildSegmentEditTarget(activeSegment.value, segmentLabel(activeSegment.value))
  : buildSegmentCreateTarget());
const draftOrientation = computed(() => {
  if (!draft.route) return null;
  try {
    return resolveDraftSegmentPresentation({ key: draft.id ? persistedPresentationKey(draft.id) : createPresentationKey(), draft, work: null }, props.state).orientation;
  } catch {
    return 'ambiguous';
  }
});
const routeProposalContextKey = computed(() => routeProposalDraftContextKey(draft, props.state, routeProposalDraftRevision.value));
const routeProposalDraft = createSegmentRouteProposalDraftController(
  draft, routePreviewIdentity, preview => emit('routeDraftPreviewChanged', preview));
const notes = createSegmentNotesDraft({ draft, ownerState: () => props.state,
  active: () => props.editorSurface.isTargetActive(activeSegmentTarget.value), baseline: persistedBaseline, isSaving, current: () => activeSegment.value,
  routeAuthored: () => !semanticTaint.isSafe.value || Boolean(routeMapWork.work) || isGenerating.value,
  tripId: () => props.state.tripId, endpoint: () => props.editorEndpoint, antiforgery: () => props.antiforgeryToken, resetFeedback, applyError,
  buildRequest: () => routeProposalDraft.buildRequest(), accepted: acceptSavedSegment, showConflict });

watch(isDirty, value => emit('dirtyStateChanged', value), { immediate: true });
watch(
  () => [draft.id, draft.fromPlaceId, draft.toPlaceId, JSON.stringify(draft.route), JSON.stringify(draft.waypointRows)],
  () => { syncRouteDraftPreview(); publishPresentation(); },
  { flush: 'sync' }
);
watch(() => [props.segments.length, props.searchActive, segmentListKey.value], () => nextTick(attachSortable), { immediate: true });
watch(
  () => routeMapWork.work?.nodes.some(node => {
    if (node.kind !== 'anchor') return false;
    const location = props.state.placesById[node.placeId]?.location;
    return !location || location.longitude !== node.coordinate[0] || location.latitude !== node.coordinate[1];
  }) ?? false,
  stale => { if (stale) void invalidateStaleRouteWork(); }
);
watch(() => JSON.stringify(routeMapWork.work), publishPresentation, { flush: 'sync' });

onMounted(() => {
  unregisterHandler = props.editorSurface.registerTargetHandler(segmentDraftKey, {
    isDirty: () => isDirty.value,
    save: saveDraft,
    discard: discardDraft
  });
});

onUnmounted(() => {
  notes.reset(null);
  unregisterHandler?.();
  destroySortable();
  stopSegmentRouteEdit(routeMapWork);
  emit('routeDraftPreviewChanged', null);
  emit('activeSegmentDraftChanged', null);
  emit('dirtyStateChanged', false);
});

async function openCreate(): Promise<void> {
  const target = buildSegmentCreateTarget();
  const isAlreadyActive = props.editorSurface.isTargetActive(target);
  if (!props.state.permissions.canEditSegments || !(await props.editorSurface.activateTarget(target)) || isAlreadyActive) {
    return;
  }

  notes.reset(null, () => {
    Object.assign(draft, emptySegmentDraft());
    persistedBaseline.value = emptySegmentDraft();
  });
  createBaselineRequest.value = buildSegmentRequest(draft); semanticTaint.resetFromAuthoritativeBaseline();
  resetFeedback();
  syncRouteDraftPreview();
  await props.selectSegment(createPresentationKey());
  publishPresentation();
}

async function openEdit(segment: EditorSegment): Promise<boolean> {
  if (!segment.capabilities.canEdit) return false;

  return activatePersistedSegment(segment);
}

function resetDraft(): void {
  routeProposalDraft.preview(null);
  routeProposalDraftRevision.value += 1;
  const next = activeSegment.value ? toSegmentDraft(activeSegment.value) : emptySegmentDraft();
  const focusDestination = resetFocusDestination(draft, next);
  notes.reset(activeSegment.value, () => {
    persistedBaseline.value = cloneDraft(next);
    Object.assign(draft, next);
    semanticTaint.resetFromAuthoritativeBaseline();
  });
  resetFeedback();
  syncRouteDraftPreview();
  publishPresentation();
  void nextTick(async () => {
    await nextTick();
    const surface = Array.isArray(segmentEditorSurface.value) ? segmentEditorSurface.value[0] : segmentEditorSurface.value;
    if (focusDestination === 'notes') {
      surface?.focusNotes();
      return;
    }
    if (focusDestination === 'route' && surface?.focusRouteAction()) return;
    const requested = focusDestination ? document.querySelector<HTMLElement>(focusDestination) : null;
    const target = requested && isFocusable(requested) ? requested : document.querySelector<HTMLElement>('[data-segment-waypoint-group]');
    target?.focus();
  });
}

async function cancelDraft(): Promise<void> {
  await props.editorSurface.closeActiveTarget(localize('Editor.DiscardSegmentDraft', 'Discard unsaved segment changes?'));
}

async function saveDraft(): Promise<void> {
  if (isSaving.value || isGenerating.value) return;
  await notes.save();
}

/** Shares complete-save adoption between normal and explicitly confirmed aggregate requests. */
function acceptSavedSegment(result: EditorMutationResult<EditorSegment>, wasCreate: boolean): void {
  const savedDraft = notes.acceptComplete(result.data);
  if (!notes.retainRoute()) routeProposalDraft.preview(null);
  if (wasCreate) {
    emit('activeSegmentDraftChanged', { key: persistedPresentationKey(result.data.id), draft: cloneDraft(notes.retainRoute() ? draft : savedDraft), work: null });
    emit('routeDraftPreviewChanged', buildRouteDraftPreview(result.data.id));
  }
  emit('mutationApplied', result);
  createBaselineRequest.value = null;
  if (!notes.retainRoute()) semanticTaint.resetFromAuthoritativeBaseline();
  props.editorSurface.replaceActiveTarget(buildSegmentEditTarget(result.data, segmentLabel(result.data)));
  if (notes.retainRoute()) syncRouteDraftPreview();
  else emit('routeDraftPreviewChanged', null);
  publishPresentation();
  markSaved();
}

async function deleteDraft(): Promise<void> {
  const segment = activeSegment.value;
  if (!segment) {
    return;
  }

  await deleteSegmentWithConfirmation(segment, activeSegmentTarget.value);
}

async function deleteSegmentFromRow(segment: EditorSegment): Promise<void> {
  if (!segment.capabilities.canDelete) return;

  const target = buildSegmentEditTarget(segment, segmentLabel(segment));
  if (!(await activatePersistedSegment(segment))) return;

  if (!props.editorSurface.isTargetActive(target) || draft.id !== segment.id) {
    return;
  }

  await deleteSegmentWithConfirmation(segment, target);
}

/** Switches target first, then installs all authoritative ownership for that Segment. */
async function activatePersistedSegment(
  segment: EditorSegment
): Promise<boolean> {
  const target = buildSegmentEditTarget(segment, segmentLabel(segment));
  const isAlreadyActive = props.editorSurface.isTargetActive(target);
  const activated = await activateAuthoritativeSegment({
    segment,
    isAlreadyActive,
    activateTarget: () => props.editorSurface.activateTarget(target),
    installAuthoritativeSegment
  });
  if (!activated || isAlreadyActive) return activated;
  syncRouteDraftPreview();
  await props.selectSegment(persistedPresentationKey(segment.id));
  publishPresentation();
  return true;
}

/** Replaces draft, persisted baseline, feedback, and semantic history as one ownership commit. */
function installAuthoritativeSegment(segment: EditorSegment): void {
  const authoritativeDraft = toSegmentDraft(segment);
  notes.reset(segment, () => {
    persistedBaseline.value = cloneDraft(authoritativeDraft);
    Object.assign(draft, authoritativeDraft);
  });
  createBaselineRequest.value = null;
  semanticTaint.resetFromAuthoritativeBaseline();
  resetFeedback();
}

async function deleteSegmentWithConfirmation(segment: EditorSegment, deletedTarget: EditorTarget): Promise<void> {
  if (!(await confirmDiscard(localize('Editor.DiscardSegmentBeforeDelete', 'Discard unsaved segment draft changes before deleting?')))) {
    return;
  }

  const graph = props.state;
  const endpoint = props.editorEndpoint;
  const current = () => props.editorEndpoint === endpoint && props.state.tripId === graph.tripId &&
    props.state.ownerId === graph.ownerId && props.state.segmentsById[segment.id] != null;
  isSaving.value = true;
  resetFeedback();
  try {
    const result = await deleteProtectedSegment<EditorSegmentDeleteResult>(endpoint, props.antiforgeryToken, graph, segment.id,
      current, (hasPlanning, viaCount) => confirm({
        title: localize('Editor.DeleteSegmentQuestion', 'Delete segment?'),
        message: hasPlanning
          ? localize('Editor.DeleteSegmentPlanningAndVia', 'Delete this Segment, its private planning, and {0} Via associations? Places will be kept.', viaCount)
          : localize('Editor.DeleteSegmentVia', 'Delete this Segment and its {0} Via associations? Places will be kept.', viaCount),
        confirmLabel: localize('Editor.Delete', 'Delete'), cancelLabel: localize('Editor.KeepSegment', 'Keep segment'), variant: 'danger'
      }));
    if (!result || !current()) return;
    notes.reset(null);
    emit('mutationApplied', result as EditorMutationResult<unknown>);
    const hidden = new Set(props.hiddenSegmentIds);
    hidden.delete(segment.id);
    emit('hiddenSegmentIdsChanged', hidden);
    Object.assign(draft, emptySegmentDraft());
    persistedBaseline.value = emptySegmentDraft();
    emit('routeDraftPreviewChanged', null);
    emit('activeSegmentCleared', persistedPresentationKey(segment.id));
    createBaselineRequest.value = null;
    props.editorSurface.clearActiveTarget(deletedTarget);
    markSaved();
  } catch (error) {
    applyError(error, 'Segment delete failed.');
  } finally {
    isSaving.value = false;
  }
}

function drawRoute(): void {
  routeProposalDraft.preview(null);
  routeProposalDraftRevision.value += 1;
  invokeSegmentRouteAction(draft, () => {
    const error = beginSegmentRouteMapWork(routePreviewIdentity(), draft, props.editorSurface, props.routeEditor, routeMapWork, props.state, focusRouteAction);
    if (!error) return;
    saveError.value = editorOperationText(error, localize('Editor.RouteWorkUnavailable', 'Route work could not start. Check the route stops and try again.'));
    void nextTick(() => document.getElementById('segment-route-work-error')?.focus());
  });
}

function clearRoute(): void {
  invokeSegmentRouteAction(draft, () => {
    draft.route = null;
    draft.waypointRouteVertexIndices = draft.waypointRows.map(() => null);
    draft.waypointRows.forEach(row => { row.routeVertexIndex = null; });
  });
}

/** Returns focus to the route action after map-work teardown completes. */
function focusRouteAction(): void {
  void nextTick(() => document.querySelector<HTMLButtonElement>('[data-segment-route-action]:not([disabled])')?.focus());
}

/** Rejects an observed authoritative anchor change instead of merging it into active W. */
async function invalidateStaleRouteWork(): Promise<void> {
  await props.editorSurface.invalidateMapWork();
  saveError.value = localize('Editor.SegmentRouteAnchorsChanged', 'Saved Place coordinates changed. Reload the current saved Segment before reopening route work.');
  await nextTick();
  document.getElementById('segment-route-work-error')?.focus();
}

function toggleVisibility(segment: EditorSegment): void {
  const hidden = new Set(props.hiddenSegmentIds);
  if (hidden.has(segment.id)) {
    hidden.delete(segment.id);
  } else {
    hidden.add(segment.id);
    emit('activeSegmentCleared', persistedPresentationKey(segment.id));
  }

  emit('hiddenSegmentIdsChanged', hidden);
}

async function reorder(ids: Guid[], previousIds: Guid[]): Promise<void> {
  if (isDirty.value && !(await confirmDiscard(localize('Editor.DiscardSegmentBeforeReorder', 'Discard unsaved segment changes before reordering?')))) {
    restoreSegmentOrder(previousIds);
    return;
  }

  if (isDirty.value) {
    discardDraft();
  }

  isOrdering.value = true;
  resetFeedback();
  try {
    const graph = props.state;
    const endpoint = props.editorEndpoint;
    const result = await orderProtectedSegments<EditorSegmentOrderResult>(endpoint, props.antiforgeryToken, graph, ids,
      () => props.editorEndpoint === endpoint && props.state.tripId === graph.tripId && props.state.ownerId === graph.ownerId);
    emit('mutationApplied', result as EditorMutationResult<unknown>);
    markSaved();
  } catch (error) {
    applyError(error, 'Segment reorder failed.');
    restoreSegmentOrder(previousIds);
  } finally {
    isOrdering.value = false;
  }
}

async function moveSegmentByKeyboard(segmentId: Guid, offset: number): Promise<void> {
  if (props.searchActive || isOrdering.value) {
    return;
  }

  const ids = props.segments.map(segment => segment.id);
  const index = ids.indexOf(segmentId);
  const nextIndex = index + offset;
  if (index < 0 || nextIndex < 0 || nextIndex >= ids.length) {
    return;
  }

  const previousIds = props.state.segmentOrder.filter(id => props.state.segmentsById[id]);
  const [id] = ids.splice(index, 1);
  ids.splice(nextIndex, 0, id);
  await reorder(ids, previousIds);
}

function attachSortable(): void {
  destroySortable();
  if (props.searchActive || !segmentList.value) {
    return;
  }

  if (!window.Sortable) {
    sortableRetry = window.setTimeout(() => {
      sortableRetry = null;
      attachSortable();
    }, 50);
    return;
  }

  sortable = window.Sortable.create(segmentList.value, {
    animation: 150,
    draggable: '.trip-editor-segment-row',
    handle: '.trip-editor-segment-drag-handle',
    onStart: () => {
      reorderSnapshotIds = props.state.segmentOrder.filter(id => props.state.segmentsById[id]);
    },
    onEnd: () => {
      if (!segmentList.value) {
        return;
      }

      const previousIds = reorderSnapshotIds ?? props.state.segmentOrder;
      reorderSnapshotIds = null;
      const ids = Array.from(segmentList.value.querySelectorAll<HTMLElement>('[data-segment-id]')).map(element => element.dataset.segmentId!);
      void reorder(ids, previousIds);
    }
  });
}

function destroySortable(): void {
  if (sortableRetry !== null) {
    window.clearTimeout(sortableRetry);
    sortableRetry = null;
  }
  sortable?.destroy();
  sortable = null;
}

function restoreSegmentOrder(_previousIds: Guid[]): void {
  segmentListKey.value += 1;
}

function discardDraft(): void {
  notes.reset(null);
  routeProposalDraft.preview(null);
  routeProposalDraftRevision.value += 1;
  const discardedKey = draft.id ? persistedPresentationKey(draft.id) : createPresentationKey();
  stopSegmentRouteEdit(routeMapWork);
  Object.assign(draft, emptySegmentDraft());
  persistedBaseline.value = emptySegmentDraft();
  createBaselineRequest.value = null;
  resetFeedback();
  emit('routeDraftPreviewChanged', null);
  emit('activeSegmentDraftChanged', null);
  emit('activeSegmentCleared', discardedKey);
}

/** Reverses only D; Save remains the sole persistence/reconciliation boundary. */
function reverseRoute(): void {
  if (!draft.route || routeMapWork.work || draftOrientation.value !== 'reversed') return;
  reverseSegmentDraftRoute(draft);
  syncRouteDraftPreview();
  publishPresentation();
}

/** Publishes a cloned D/W presentation while this component retains all mutation authority. */
function publishPresentation(): void {
  if (!props.editorSurface.isTargetActive(activeSegmentTarget.value)) return;
  emit('activeSegmentDraftChanged', {
    key: draft.id ? persistedPresentationKey(draft.id) : createPresentationKey(),
    draft: cloneDraft(draft),
    work: routeMapWork.work ? JSON.parse(JSON.stringify(routeMapWork.work)) : null
  });
}

const persistedPresentationKey = (id: Guid): SegmentPresentationKey => ({ kind: 'persisted', id });
const createPresentationKey = (): SegmentPresentationKey => ({ kind: 'create-draft', token: 'segment-create-draft' });

/** Derives current compact and accessible text from persisted ordered anchors. */
function segmentJourney(segment: EditorSegment): { compact: string; accessible: string } {
  const presentation = draft.id === segment.id && props.editorSurface.isTargetActive(activeSegmentTarget.value)
    ? resolveDraftSegmentPresentation({ key: persistedPresentationKey(segment.id), draft, work: routeMapWork.work }, props.state)
    : resolvePersistedSegmentPresentation(segment, props.state);
  return { compact: presentation.anchors.compactTrail, accessible: presentation.anchors.accessibleName };
}

function isActiveSegment(segment: EditorSegment): boolean {
  return props.activeSegmentKey?.kind === 'persisted' && props.activeSegmentKey.id === segment.id;
}

/// Publishes the active segment form route without exposing form state to Leaflet internals.
function syncRouteDraftPreview(): void {
  if (!props.editorSurface.isTargetActive(activeSegmentTarget.value)) {
    return;
  }

  if (routeProposalDraft.publishIfPresent()) return;
  if (draft.waypointPlaceIds.length > 0) {
    emit('routeDraftPreviewChanged', null);
    return;
  }
  emit('routeDraftPreviewChanged', buildRouteDraftPreview());
}

/** Retains pending geometry separately; discard never restores a draft snapshot. */
const previewRouteProposal = (proposal: ExternalRouteProposal | null): void =>
  {
    draft.proposalHasTotal = proposal ? proposal.durationSeconds != null : undefined;
    routeProposalDraft.preview(proposal);
    syncRouteDraftPreview();
  };

function buildRouteDraftPreview(segmentId: Guid | null = draft.id): SegmentDraftRoutePreview {
  return {
    fromPlaceId: draft.fromPlaceId,
    identity: routePreviewIdentity(),
    route: draft.route ? JSON.parse(JSON.stringify(draft.route)) : null,
    segmentId,
    toPlaceId: draft.toPlaceId
  };
}

function routePreviewIdentity(): string {
  return draft.id ?? activeSegmentTarget.value.identity;
}

function confirmDiscard(message: string): Promise<boolean> {
  if (!isDirty.value) {
    return Promise.resolve(true);
  }

  return confirm({
    title: localize('Editor.DiscardQuestion', 'Discard changes?'),
    message,
    confirmLabel: localize('Editor.Discard', 'Discard'),
    cancelLabel: localize('Shell.KeepEditing', 'Keep editing'),
    variant: 'warning'
  });
}

function fieldErrors(key: string): string[] {
  return (validationErrors.value[key] ?? []).map(editorFieldError);
}

function showConflict(conflict: EditorSegmentConflict): void {
  segmentConflict.value = conflict;
  void nextTick(() => document.getElementById('segment-conflict-heading')?.focus());
}

function clearFieldError(key: string): void {
  if (!(key in validationErrors.value)) return;
  const next = { ...validationErrors.value };
  delete next[key];
  validationErrors.value = next;
}

function applyError(error: unknown, fallback: string, submittedWaypointRows: EditorSegmentWaypointDraftRow[] = []): void {
  // Keep server field keys and submitted waypoint-row identity through focus and presentation.
  if (error instanceof EditorValidationError) {
    proposalError.value = editorProposalError(error.code);
    validationErrors.value = mapWaypointErrors(error.errors, submittedWaypointRows);
    void nextTick(() => {
      const firstKey = Object.keys(validationErrors.value)[0];
      const rowId = firstKey?.startsWith('waypoint.') ? firstKey.slice('waypoint.'.length) : null;
      const target = rowId ? document.querySelector<HTMLElement>(`[data-waypoint-client-id="${CSS.escape(rowId)}"]`)
        : firstKey?.startsWith('waypoint') ? document.querySelector<HTMLElement>('[data-segment-waypoint-group]')
          : firstKey ? document.querySelector<HTMLElement>(`[data-segment-field="${CSS.escape(firstKey)}"]`) : null;
      target?.focus();
    });
  }

  saveError.value = editorErrorText(error, fallback);
}

function resetFeedback(): void {
  validationErrors.value = {};
  proposalError.value = null;
  saveError.value = null;
  segmentConflict.value = null;
}

/** Resolves Reset focus from the first changed visible Segment control in document order. */
function resetFocusDestination(current: EditorSegmentDraft, baseline: EditorSegmentDraft): string | null {
  const changed = (key: keyof EditorSegmentDraft): boolean => JSON.stringify(current[key]) !== JSON.stringify(baseline[key]);
  const ordered: Array<[() => boolean, string]> = [
    [() => changed('fromPlaceId'), '[data-segment-field="fromPlaceId"]'],
    [() => changed('waypointPlaceIds') || changed('waypointRouteVertexIndices'), '[data-segment-waypoint-group]'],
    [() => changed('toPlaceId'), '[data-segment-field="toPlaceId"]'],
    [() => changed('mode'), '[data-segment-field="mode"]'],
    [() => changed('estimatedDurationSource'), `[data-segment-field="estimatedDurationSource"][value="${baseline.estimatedDurationSource}"]`],
    [() => changed('estimatedDurationMinutes'), '[data-segment-field="estimatedDurationMinutes"]'],
    [() => changed('notesHtml'), 'notes'],
    [() => changed('route'), 'route']
  ];
  return ordered.find(([isChanged]) => isChanged())?.[1] ?? null;
}

/** Rejects hidden or disabled Reset destinations after responsive rerendering. */
function isFocusable(element: HTMLElement): boolean {
  return !element.hasAttribute('disabled') && element.getClientRects().length > 0;
}

/** Replaces the complete draft only after explicit confirmation against current server state. */
async function reloadCurrentSegment(): Promise<void> {
  if (!segmentConflict.value || !(await confirm({ title: localize('Editor.ReloadSavedSegmentQuestion', 'Reload current saved Segment?'),
    message: localize('Editor.ReloadSavedSegmentDiscard', 'Discard this complete unsaved Segment draft and load the current saved version?'),
    confirmLabel: localize('Editor.ReloadCurrentSavedSegment', 'Reload current saved Segment'), cancelLabel: localize('Shell.KeepEditing', 'Keep editing'), variant: 'warning' }))) return;
  installAuthoritativeSegment(segmentConflict.value.currentSegment);
  syncRouteDraftPreview();
}

function cloneDraft(value: EditorSegmentDraft): EditorSegmentDraft {
  return JSON.parse(JSON.stringify(value)) as EditorSegmentDraft;
}

function markSaved(): void {
  lastSavedAt.value = date(new Date(), { timeStyle: 'short' });
  saveError.value = null;
}

function segmentLabel(segment: EditorSegment): string {
  const from = segment.fromPlaceId ? props.state.placesById[segment.fromPlaceId]?.name : null;
  const to = segment.toPlaceId ? props.state.placesById[segment.toPlaceId]?.name : null;
  return segment.title || [from, to].filter(Boolean).join(' to ') || segment.mode || 'Segment';
}

/** Catalog labels and stored mode names retain their authored values. */
function modeText(segment: EditorSegment): string {
  return props.state.options.transportModes.find(mode => mode.value === segment.mode)?.label
    ?? (segment.mode || localize('Editor.ModeUnset', 'Mode unset'));
}

</script>

<template>
  <section class="trip-editor-panel">
    <div class="trip-editor-panel__line">
      <h2>{{ localize("Editor.Segments", "Segments") }}</h2>
      <span class="trip-editor-save-state" :class="mutationFeedbackClass(statusText)" role="status">{{ editorStatusText(statusText) }}</span>
    </div>
    <div v-if="saveError" id="segment-route-work-error" class="trip-editor-form-error" role="alert" tabindex="-1">{{ saveError }}</div>
    <SegmentConflictNotice v-if="segmentConflict" :segment="segmentConflict.currentSegment"
      :places="state.placesById" :mode-label="modeText(segmentConflict.currentSegment)" @reload="reloadCurrentSegment" />
    <button type="button" class="btn btn-primary btn-sm trip-editor-add-button" :disabled="isSaving || isOrdering" @click="openCreate">{{ localize("Editor.AddSegment", "Add Segment") }}</button>

    <SegmentEditorSurface :notes-adoption="notes.notesAdoption.value" :notes-session="notes.session.value" v-if="isDraftOpen && !draft.id" ref="segmentEditorSurface" :active-segment="activeSegment" :antiforgery-token="antiforgeryToken" :baseline-draft="persistedBaseline" :controller="editorSurface" :draft="draft" :draft-context-key="routeProposalContextKey" :field-errors="fieldErrors" :form-id="segmentFormId" :form-summary-errors="formSummaryErrors" :is-dirty="isDirty" :is-saving="isSaving" :is-generating="isGenerating" :manual-duration-override="routeProposalDraft.manualOverride.value" :route-orientation="draftOrientation" :route-map-work-active="Boolean(routeMapWork.work)" :semantic-edits-safe="semanticTaint.isSafe.value" :state="state" :status-text="statusText" :target="activeSegmentTarget" @cancel="cancelDraft" @clear-error="clearFieldError" @clear-route="clearRoute" @delete="deleteDraft" @draw-route="drawRoute" @reset="resetDraft" @reverse-route="reverseRoute" @route-proposal-generating-changed="isGenerating = $event" @route-proposal-preview-changed="previewRouteProposal" @save="saveDraft" @semantic-edits-unsafe="semanticTaint.markUnsafe" />

    <ul v-if="segments.length > 0" :key="segmentListKey" ref="segmentList" class="trip-editor-segments">
      <li v-for="segment in segments" :key="segment.id" class="trip-editor-segment-row" :data-segment-id="segment.id">
        <button type="button" class="trip-editor-icon-button trip-editor-segment-drag-handle" :title="localize('Editor.DragToReorderSegment', 'Drag to reorder segment')" :aria-label="localize('Editor.DragToReorderSegment', 'Drag to reorder segment')" @keydown.arrow-up.prevent="moveSegmentByKeyboard(segment.id, -1)" @keydown.arrow-down.prevent="moveSegmentByKeyboard(segment.id, 1)">↕</button>
        <button type="button" class="trip-editor-icon-button" :title="hiddenSegmentIds.has(segment.id) ? localize('Editor.ShowSegment', 'Show segment') : localize('Editor.HideSegment', 'Hide segment')" :aria-label="hiddenSegmentIds.has(segment.id) ? localize('Editor.ShowSegment', 'Show segment') : localize('Editor.HideSegment', 'Hide segment')" @click="toggleVisibility(segment)">{{ hiddenSegmentIds.has(segment.id) ? '○' : '●' }}</button>
        <button type="button" class="trip-editor-list-button" :aria-current="isActiveSegment(segment) ? 'true' : undefined" :aria-label="segmentJourney(segment).accessible" @click="openEdit(segment)">
          <span>{{ segmentJourney(segment).compact }}</span>
          <small>{{ modeText(segment) }}</small>
        </button>
        <button type="button" class="trip-editor-icon-button" :title="localize('Editor.DeleteSegment', 'Delete segment')" :aria-label="localize('Editor.DeleteSegment', 'Delete segment')" @click="deleteSegmentFromRow(segment)">×</button>

        <SegmentEditorSurface :notes-adoption="notes.notesAdoption.value" :notes-session="notes.session.value" v-if="draft.id === segment.id && editorSurface.isTargetActive(activeSegmentTarget)" ref="segmentEditorSurface" :active-segment="activeSegment" :antiforgery-token="antiforgeryToken" :baseline-draft="persistedBaseline" :controller="editorSurface" :draft="draft" :draft-context-key="routeProposalContextKey" :field-errors="fieldErrors" :form-id="segmentFormId" :form-summary-errors="formSummaryErrors" :is-dirty="isDirty" :is-saving="isSaving" :is-generating="isGenerating" :manual-duration-override="routeProposalDraft.manualOverride.value" :route-orientation="draftOrientation" :route-map-work-active="Boolean(routeMapWork.work)" :semantic-edits-safe="semanticTaint.isSafe.value" :state="state" :status-text="statusText" :target="activeSegmentTarget" @cancel="cancelDraft" @clear-error="clearFieldError" @clear-route="clearRoute" @delete="deleteDraft" @draw-route="drawRoute" @reset="resetDraft" @reverse-route="reverseRoute" @route-proposal-generating-changed="isGenerating = $event" @route-proposal-preview-changed="previewRouteProposal" @save="saveDraft" @semantic-edits-unsafe="semanticTaint.markUnsafe" />
      </li>
    </ul>
    <p v-else class="trip-editor-empty-state">{{ localize("Editor.NoTravelSegmentsAddedYet", "No travel segments added yet.") }}</p>
  </section>
</template>
