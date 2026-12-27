<script setup lang="ts">
import { recoveryVisit } from '../../../../wwwroot/js/Areas/User/Trip/recoveryAccess.js';
import { preserveExcluded, removeChoice } from '../../../../wwwroot/js/Areas/User/Trip/selectionSettlement.js';
import { selectedReuse, validBase, replaced } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { message as tr, number } from '../../../../wwwroot/js/localization/messages.js';
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import CompositionStart from './CompositionStart.vue';
import CompositionMap from './CompositionMap.vue';
import SourceTree from './SourceTree.vue';
import ChoiceControls from './ChoiceControls.vue';
import FieldChoices from './FieldChoices.vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import { confirm, disposeConfirmDialogHost } from '../composables/useConfirmDialog';
import { CompositionError, compositionApi, editorUrl } from './compositionApi';
import { unavailable, changedSelection, requireSelection, selectionRevision, compositionPlanningScopes } from './compositionPlanning';
import { createCompositionState, draftKey, viewKey } from './compositionState';
import { buildAction, copy, find, foldChildren, newChoice, newReview, regionChildren, reviewAgainstCurrent, sourceSnapshot } from './compositionModel';
import { displayLabel, tripKind } from './compositionPresentation';
import type { Candidate, Selection } from './compositionTypes';
import type { EditorOptions } from '../types';
import { allPlanning } from '../../../../wwwroot/js/Areas/User/Trip/planningPreflight.js';
import { confirmTripInstance, photoLossMessage, deleteInput, lifecycleMessage, submitLifecycle } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleClient.js';
import { useCompositionDraft } from './useCompositionDraft';
import { useCompositionLanguage } from './useCompositionLanguage';
import './composition.css';

const props = defineProps<{ account: string; compositionId: string; token: string }>();
const api = compositionApi(props.token);
const store = createCompositionState(props.account, props.compositionId);
const state = store.state;
const visible = ref({ a: true, b: true, c: true });
const mapStatus = ref(''); const map = ref<InstanceType<typeof CompositionMap> | null>(null);
const workspaceElement = ref<HTMLElement | null>(null);
const inspectorElement = ref<HTMLElement | null>(null);
const inspectorHeading = ref<HTMLElement | null>(null);
const completionElement = ref<HTMLElement | null>(null);
const options = ref<EditorOptions | null>(null);
const candidates = ref<Candidate[]>([]); const candidateSearch = ref(''); const candidatePending = ref(false);
const candidateResultSearch = ref('');
const finishing = ref(false); const finished = ref(false); const finishedTripId = ref(''); const lifecycleError = ref('');
const storageError = ref(''); let candidateGeneration = 0; let disposed = false;
const key = draftKey(window.location.origin, props.account, props.compositionId);
const retainedView = useCompositionDraft(props.account, props.compositionId ? `compose/${props.compositionId}` : '', store.retain,
  store.restore, () => { storageError.value = tr('Editor.LifecycleStorageUnavailable', 'Trip save storage is unavailable. Check browser storage and try again.'); }, key);
const selectedDraft = computed(() => state.view.selection ? state.view.drafts[viewKey(state.view.selection)] ?? null : null);
const draft = computed(() => state.view.blockMode ? state.view.block : selectedDraft.value);
const choice = computed(() => selectedDraft.value?.items[0]);
const counterpart = computed(() => choice.value?.decision === 'reuse' || choice.value?.decision === 'remove' ? choice.value.destinationId : '');
const editUrl = computed(() => state.workspace ? editorUrl(state.workspace.tripId, props.compositionId) : '#');
const source = computed(() => state.workspace && state.view.selection ? sourceSnapshot(state.workspace, state.view.selection.side) : null);
const selectionTitle = computed(() => source.value && state.view.selection ? displayLabel(find(source.value, state.view.selection.kind, state.view.selection.id), state.view.selection.kind) : tr('Editor.CompositionSelectASourceIdea', 'Select a source idea'));
const credits = computed(() => state.workspace?.current.graph.credits ?? []);
useCompositionLanguage(
  () => Boolean(state.view.block?.items.length || Object.keys(state.view.drafts).length),
  () => state.pending || finishing.value || state.needsInspection
);

/** Authoritative C refresh preserves all local drafts. A refresh itself never renews selected originals. */
async function refresh(): Promise<boolean> {
  if (state.pending || !recoveryVisit('trip-composition-app')()) return false;
  ++candidateGeneration;
  candidates.value = [];
  candidatePending.value = false;
  const read = await store.read(() => api.read(props.compositionId));
  if (read && state.workspace) {
    try { const current = await api.editorState(state.workspace.tripId); if (!disposed && current.tripId === state.workspace.tripId) options.value = current.options; }
    catch { /* Source comparison and recovery remain usable if ordinary editor options are temporarily unavailable. */ }
  }
  return read;
}
/** Validate before publication, and prevent an older visit from replacing the visible graph. */
async function qualifiedRead(visiting: () => boolean) {
  try {
    const current = await api.read(props.compositionId);
    if (!visiting() || disposed) throw changedSelection();
    store.validateWorkspace(current);
    store.observe(current);
    return current;
  } catch (error) {
    if (visiting() && !disposed) {
      store.withdraw();
      state.error = error instanceof Error ? error.message : changedSelection().message;
    }
    throw error;
  }
}

/** Selection reads current C before creating a new review; an existing draft keeps its own original baseline. */
async function select(selection: Selection): Promise<void> {
  if (!state.workspace || finished.value) return;
  const active = document.activeElement;
  // Only a narrow section transition that hides its focused source control transfers focus.
  const hiddenSourceFocus = state.view.tab !== 'inspector' && active instanceof HTMLElement
    && active.closest('.composition-source') && window.matchMedia('(max-width: 900px)').matches;
  state.view.selection = selection; state.view.blockMode = false; state.view.tab = 'inspector';
  ++candidateGeneration; candidatePending.value = false;
  state.view.collapsed = false; candidateSearch.value = ''; candidates.value = [];
  const selected = viewKey(selection);
  if (hiddenSourceFocus) {
    await nextTick();
    if (disposed || !state.view.selection || viewKey(state.view.selection) !== selected) return;
    if (state.view.tab === 'inspector' && (document.activeElement === active || document.activeElement === document.body)) {
      // Start at the selected context, independently of refresh/candidate latency and prior inspector scroll.
      if (inspectorElement.value) inspectorElement.value.scrollTop = 0;
      inspectorHeading.value?.focus({ preventScroll: true });
      inspectorHeading.value?.scrollIntoView({ block: 'nearest' });
    }
  }
  if (!state.view.drafts[selected]) {
    if (!state.pending && !await refresh()) return;
    if (!state.workspace || !state.view.selection || viewKey(state.view.selection) !== selected) return;
    const review = newReview(state.workspace, selection.side);
    review.items = [newChoice(state.workspace, selection.side, selection.kind, selection.id)]; state.view.drafts[selected] = review;
  }
  await searchCandidates();
}
/** A late candidate reply belongs only to its captured source/selection and query generation. */
async function searchCandidates(): Promise<void> {
  const selection = state.view.selection; if (!selection || selection.kind === 'trip') return;
  const selected = viewKey(selection); const generation = ++candidateGeneration; candidatePending.value = true;
  const submittedSearch = candidateSearch.value;
  try {
    const result = await api.request<{ candidates: Candidate[] }>(`/api/trip-compositions/${props.compositionId}/candidates?${new URLSearchParams({ source: selection.side, kind: selection.kind, sourceId: selection.id, search: submittedSearch })}`);
    if (!disposed && generation === candidateGeneration && state.view.selection && viewKey(state.view.selection) === selected) {
      candidates.value = result.candidates; candidateResultSearch.value = submittedSearch;
    }
  } catch (error) { if (!disposed && generation === candidateGeneration) state.error = error instanceof Error ? error.message : tr('Editor.CompositionCandidateSearchUnavailable', 'Candidate search unavailable.'); }
  finally { if (!disposed && generation === candidateGeneration) candidatePending.value = false; }
}
/** Explicit review replaces only comparison originals. Names, typed Notes, destinations and selected actions remain. */
async function reviewCurrent(): Promise<void> {
  const visiting = recoveryVisit('trip-composition-app');
  const retained = draft.value;
  if (state.pending || state.loading || !retained && !state.needsInspection) return;
  if (!await refresh() || !state.workspace || !visiting() || retained && unavailable(state.workspace, retained)) return;
  const shown = state.workspace;
  const input = store.retain();
  try {
    const approval = retained && await selectionRevision(retainedView.identity, props.account, shown, retained, true);
    if (!await confirm({ title: tr('Editor.CompositionReviewCurrentC', 'Review current C?'), message: tr('Editor.CompositionKeepYourChoicesAndUseCurrent', 'Keep your choices and use current C as the new comparison. Inspect the updated differences and placement before applying; this does not save the choices.'), confirmLabel: tr('Editor.CompositionReviewCurrentOriginals', 'Review current originals'), cancelLabel: tr('Editor.CompositionKeepPriorOriginals', 'Keep prior originals') })) return;
    if (!visiting() || disposed || state.workspace !== shown || input !== store.retain()) return;
    if (retained && draft.value === retained) {
      if (approval) {
        const latest = await qualifiedRead(visiting);
        if (unavailable(latest, retained)) {
          state.workspace = latest;
          throw changedSelection();
        }
        requireSelection(approval, await selectionRevision(retainedView.identity, props.account, latest, retained, true));
        if (!visiting() || input !== store.retain() || disposed || state.workspace !== shown) throw changedSelection();
      }
      preserveExcluded(state.view, retained);
      reviewAgainstCurrent(shown, retained);
      retained.approval = approval ?? undefined;
      delete retained.inspection;
    }
  } catch { state.error = changedSelection().message; return; }
  store.completeInspection();
  lifecycleError.value = '';
  state.status = tr('Editor.CompositionCurrentOriginalsLoadedReviewTheRetained', 'Current originals loaded. Review the retained choices before applying.');
}
/** Refreshes C, freezes the submitted review, prepares ordinary consent, then commits exactly one domain action. */
async function apply(): Promise<void> {
  const retained = draft.value; if (!retained || !state.workspace || state.pending || finishing.value) return;
  if (retained.inspection || unavailable(state.workspace, retained)) {
    state.error = changedSelection().message;
    return;
  }
  let action;
  try { action = buildAction(state.workspace, copy(retained)); }
  catch (error) { state.error = error instanceof Error ? error.message : tr('Editor.CompositionReviewYourSelectedFieldsAndDestination', 'Review your selected fields and destination.'); return; }
  const { account, compositionId } = props;
  const trip = state.workspace.tripId;
  const authored = JSON.stringify(retained);
  const selected = () => draft.value === retained && JSON.stringify(retained) === authored;
  const retainedBody = store.retain();
  const submittedKey = !state.view.blockMode && state.view.selection ? viewKey(state.view.selection) : null;
  let reviewed: typeof retained.approval;
  let ownsSavedDraft = false;
  const root = document.getElementById('trip-composition-app');
  const visiting = recoveryVisit('trip-composition-app');
  const live = () => visiting() && !disposed && props.account === account && props.compositionId === compositionId &&
    root?.isConnected === true && root.dataset.accountId === account && state.workspace?.tripId === trip;
  await store.submit(retained, action, async frozen => {
    if (!live() || !selected() || store.retain() !== retainedBody) throw new CompositionError(lifecycleMessage({ code: 'stale' }), 409, 'stale');
    const generation = await retainedView.stage(retainedBody);
    await api.write(account, 'compose-apply', [compositionId], { compositionId, ...frozen },
      () => live() && selected(), generation, compositionPlanningScopes(trip, frozen), trip, retainedView.slot, false, reviewed?.stamp);
    if (!live()) return null;
    // The operation has committed. A failed refresh cannot turn it back into a proposal.
    const settled = await retainedView.settled().catch(() => null);
    ownsSavedDraft = !!settled;
    if (!live()) return null;
    if (settled) {
      state.view.excluded = settled.excluded;
      if (submittedKey && !settled.drafts[submittedKey]) delete state.view.drafts[submittedKey];
      if (!submittedKey && !settled.block) {
        state.view.block = null;
        state.view.blockMode = false;
      }
    }
    let current;
    try { current = await api.readCurrent(compositionId); }
    catch (error) {
      if (!live()) return null;
      if (!(error instanceof CompositionError) || error.code !== 'composition-closed' && error.status !== 404) throw error;
      // The write is confirmed. A closed or missing workspace must stop displaying its captured sources.
      state.workspace = null;
      if (error.code === 'composition-closed') {
        finishedTripId.value = trip; finished.value = true;
      } else state.error = error.message;
      return null;
    }
    if (!live()) return null;
    return current;
  }, () => {}, { settled: () => live() && ownsSavedDraft, ownsAttempt: () => ownsSavedDraft, preparation: {
    cancelledMessage: tr('Editor.CompositionActionNotAppliedChoicesRetainedFor', 'Action not applied. Choices retained for review.'),
    review: async frozen => {
      if (selectedReuse(frozen).length && state.workspace) {
        reviewed = await selectionRevision(retainedView.identity, account, state.workspace, retained);
        if (retained.approval) requireSelection(retained.approval, reviewed);
      }
      const current = await qualifiedRead(visiting);
      if (!live()) return false;
      if (unavailable(current, retained)) {
        state.workspace = current;
        throw changedSelection();
      }
      state.workspace = current;
      if (selectedReuse(frozen).length && (!validBase(frozen.replacementBase) || current.replacementBase !== frozen.replacementBase))
        throw new Error(tr('Editor.ReviewChanged', 'The Trip changed. Review your saved changes before saving.'));
      if (reviewed) requireSelection(reviewed, await selectionRevision(retainedView.identity, account, current, retained, true, !!retained.approval));
      return api.prepare(current, frozen, message => confirm({
        title: tr('Editor.CompositionReviewConsequencesInC', 'Review consequences in C'), message,
        confirmLabel: tr('Editor.CompositionApplyReviewedAction', 'Apply reviewed action'),
        cancelLabel: tr('Editor.CompositionKeepChoices', 'Keep choices'), variant: 'warning'
      }));
    }
  } });
  if (finished.value && !disposed) { await nextTick(); completionElement.value?.focus(); }
}
/** Blocks keep each list/destination independent; the inspector shows the resulting placement for every item. */
function addToBlock(): void {
  if (!selectedDraft.value || !state.workspace) return;
  const review = selectedDraft.value;
  if (!state.view.block?.items.length) state.view.block = null;
  if (state.view.block && state.view.block.side !== review.side) { state.error = tr('Editor.CompositionOneActionBlockUsesASingle', 'One action block uses a single source. Apply or clear the existing block first.'); return; }
  if (state.view.block && review.replacementBase !== state.view.block.replacementBase) {
    state.error = tr('Editor.ReviewChanged', 'The Trip changed. Review your saved changes before saving.');
    return;
  }
  if (review.inspection || review.approval) {
    // Moving a reviewed choice changes its selection identity.
    if (state.view.block) state.view.block.inspection ??= review.inspection ?? 'absent';
  }
  const item = review.items[0];
  if (state.view.block?.items.some(c => c.kind === item.kind && c.sourceId === item.sourceId)) { state.error = tr('Editor.CompositionThisItemIsAlreadyInThe', 'This item is already in the block. Open the block to edit it.'); return; }
  // Resolve every conflict before changing existing owners; only the incoming item is copied.
  const block = { ...(state.view.block ?? copy(review)), items: [...(state.view.block?.items ?? []), copy(item)] };
  try {
    const scopes = block.items.filter(c => c.kind === 'region' && c.withChildren)
      .map(region => ({ region, children: regionChildren(state.workspace!, block, region) }));
    for (const { region, children } of scopes) foldChildren(block, region, children);
  } catch (error) { state.error = error instanceof Error ? error.message : tr('Editor.CompositionReviewTheConflictingChildChoices', 'Review the conflicting child choices.'); return; }
  // Keep the submitted draft reference so existing newer-input checks see additions made during a save.
  if (state.view.block) state.view.block.items = block.items; else state.view.block = block;
  state.error = ''; state.status = tr('Editor.CompositionAddedToReviewedBlockOpenIt', 'Added to reviewed block. Open it to check destinations and position.');
}
async function clearBlock(): Promise<void> {
  const block = state.view.block;
  const before = JSON.stringify(block);
  const visiting = recoveryVisit('trip-composition-app');
  if (!block || state.pending || !await confirm({ title: tr('Editor.CompositionClearLocalBlock2', 'Clear local block?'), message: tr('Editor.CompositionClearTheseUnappliedBlockChoicesSaved', 'Clear these unapplied block choices? Saved C and its comparison remain unchanged.'), confirmLabel: tr('Editor.CompositionClearLocalBlock', 'Clear local block'), cancelLabel: tr('Editor.CompositionKeepBlock', 'Keep block') })) return;
  if (!visiting() || block !== state.view.block || JSON.stringify(block) !== before || state.pending) return;
  preserveExcluded(state.view, block);
  state.view.block = null; state.view.blockMode = false;
}
function syncBlock(): void {
  const items = state.view.block?.items; if (!items?.length) return;
  const first = items[0];
  if (first.newRegionName) { state.error = tr('Editor.CompositionABlockSharesAnExistingDestination', 'A block shares an existing destination Region. To create one Region with several direct children atomically, use the Region-with-children scope.'); return; }
  for (const item of items.slice(1).filter(c => c.kind === first.kind && c.decision === 'copy')) {
    item.regionId = first.regionId; item.newRegionName = first.newRegionName; item.position = first.position; item.afterId = first.afterId;
  }
}
/** Finishing removes historical comparison payload only; neither publication nor pending local choices are implied. */
async function finish(): Promise<void> {
  if (finishing.value || state.pending || state.needsInspection || !state.workspace) return;
  const { account, compositionId } = props;
  const tripId = state.workspace.tripId;
  const authored = store.retain();
  const visiting = recoveryVisit('trip-composition-app');
  const live = () => visiting() && !disposed && account === props.account && compositionId === props.compositionId && state.workspace?.tripId === tripId;
  if (!await confirm({ title: tr('Editor.CompositionFinishComparison2', 'Finish comparison?'), message: tr('Editor.CompositionKeepCItsCurrentVisibilitySaved', 'Keep C, its current visibility, saved content and credits. Remove this comparison’s source snapshots and workspace decisions permanently. The historical comparison cannot reopen. Unapplied local choices will not be applied. You can continue ordinary editing and publication.'), confirmLabel: tr('Editor.CompositionFinishComparison', 'Finish comparison'), cancelLabel: tr('Editor.CompositionContinueComparison', 'Continue comparison'), variant: 'warning' })) return;
  finishing.value = true; lifecycleError.value = '';
  const current = () => live() && store.retain() === authored;
  try {
    const generation = await retainedView.stage(authored);
    const response = await api.write(account, 'compose-finish', [compositionId], { compositionId }, current, generation, [[tripId, allPlanning]], tripId, retainedView.slot);
    if (!live() || response.tripId !== tripId) return;
    // Closure hides captured material; a newer authored view stays in its own local generation.
    finishedTripId.value = tripId; finished.value = true;
    store.dispose(); state.workspace = null;
    await nextTick(); completionElement.value?.focus();
  } catch (error) {
    if (disposed) return;
    state.needsInspection = error instanceof CompositionError && error.code === 'attempt-held';
    lifecycleError.value = error instanceof Error ? error.message : lifecycleMessage({ code: 'unknown' });
  } finally { finishing.value = false; }
}
/** Deletes only the owned C instance shown in the confirmation. */
async function remove(): Promise<void> {
  if (state.pending || finishing.value || !state.workspace) return;
  const { account, compositionId, token } = props;
  const trip = state.workspace.tripId;
  const visiting = recoveryVisit('trip-composition-app');
  const current = () => visiting() && !disposed && account === props.account && compositionId === props.compositionId && state.workspace?.tripId === trip;
  finishing.value = true;
  try {
    const confirmed = await confirmTripInstance(trip);
    if (!current() || !await confirm({ title: tr('Editor.CompositionDeleteTripC', 'Delete Trip C?'), message: tr('Editor.CompositionPermanentlyDelete0AllItsContent', 'Permanently delete “{0}”, all its content and this comparison. A, B and independent copies remain unchanged. This cannot be undone.', confirmed.name) + photoLossMessage(confirmed.photoLoss), confirmLabel: tr('Editor.CompositionDeleteC', 'Delete C'), cancelLabel: tr('Editor.CompositionKeepC', 'Keep C'), variant: 'danger' })) return;
    await submitLifecycle({ account, token, current, input: deleteInput(trip, confirmed.tripInstanceId, 'index', confirmed.photoLossToken), scopes: [[trip, allPlanning]] });
    if (current()) window.location.assign('/User/Trip');
  } catch (error) { if (current()) lifecycleError.value = lifecycleMessage(error); }
  finally { finishing.value = false; }
}

function expand(value: string, open: boolean): void {
  const current = state.view.expanded;
  if (open && !current.includes(value)) current.push(value);
  else if (!open) state.view.expanded = current.filter(x => x !== value);
}
/** Drawer uses the editor's map/navigation height budget and a keyboard/pointer equivalent with cancellation. */
let drag: { id: number; element: HTMLElement; before: number } | null = null;
function resize(event: KeyboardEvent): void {
  const amount = event.shiftKey ? 10 : 3;
  if (event.key === 'ArrowUp') state.view.drawer = Math.min(65, state.view.drawer + amount);
  else if (event.key === 'ArrowDown') state.view.drawer = Math.max(25, state.view.drawer - amount);
  else if (event.key === 'Home') state.view.drawer = 25;
  else if (event.key === 'End') state.view.drawer = 65;
  else if (event.key === 'Escape' && drag) { state.view.drawer = drag.before; stopResize(); }
  else return;
  event.preventDefault();
}
function startResize(event: PointerEvent): void {
  if (event.button !== 0) return;
  const element = event.currentTarget as HTMLElement;
  drag = { id: event.pointerId, element, before: state.view.drawer }; element.setPointerCapture(event.pointerId); element.focus();
}
function moveResize(event: PointerEvent): void {
  if (!drag || event.pointerId !== drag.id || !workspaceElement.value) return;
  const rect = workspaceElement.value.getBoundingClientRect();
  state.view.drawer = Math.max(25, Math.min(65, (rect.bottom - event.clientY) / rect.height * 100));
}
function stopResize(): void { if (drag?.element.hasPointerCapture(drag.id)) drag.element.releasePointerCapture(drag.id); drag = null; }
function cancelResize(): void { if (drag) state.view.drawer = drag.before; stopResize(); }
/** Invalidate earlier callbacks before the account guard reveals a new visit. */
function withdraw(): void {
  ++candidateGeneration;
  candidates.value = [];
  store.withdraw();
  options.value = null;
}
function resume(): void {
  if (props.compositionId && !finished.value) void refresh();
}
onMounted(async () => {
  window.addEventListener('trip-recovery-withdraw', withdraw);
  window.addEventListener('trip-recovery-resume', resume);
  window.addEventListener('blur', cancelResize); window.addEventListener('resize', cancelResize);
  if (!props.compositionId) return;
  await retainedView.ready().catch(() => {});
  if (retainedView.retired()) {
    state.needsInspection = true;
    lifecycleError.value = tr('Editor.RetiredSelection', 'An earlier copy may already exist. Review the destination before saving again.');
  }
  await refresh();
  if (state.view.selection && state.workspace && !find(sourceSnapshot(state.workspace, state.view.selection.side), state.view.selection.kind, state.view.selection.id)) state.view.selection = null;
  if (state.view.selection) await searchCandidates();
});
onUnmounted(() => {
  window.removeEventListener('trip-recovery-withdraw', withdraw);
  window.removeEventListener('trip-recovery-resume', resume);
  disposed = true; ++candidateGeneration; store.dispose(); stopResize(); disposeConfirmDialogHost();
  window.removeEventListener('blur', cancelResize); window.removeEventListener('resize', cancelResize);
});
watch(() => state.view.collapsed, cancelResize);
/** Restore only the retained child group, never the successful parent. */
function openExcluded(index: number): void {
  const view = state.view;
  if (!view.excluded?.[index] || view.block?.items.length) return;
  view.block = view.excluded.splice(index, 1)[0];
  view.blockMode = true;
}
</script>

<template>
  <aside v-if="state.workspace && state.view.excluded?.length" class="border rounded p-2">
    <p v-if="state.view.excluded.some(item => item.inspection === 'uncertain')">
      {{ tr('Editor.SelectionUncertain', 'An earlier save succeeded. Some choices may already be included. Inspect the destination before applying them again.') }}
    </p>
    <p v-else>{{ tr('Editor.ExcludedNotes', 'Notes left out of the last selection are still here. Review them separately.') }}</p>
    <button v-for="(_, index) in state.view.excluded" :key="index" type="button" class="btn btn-outline-primary"
      :disabled="!!state.view.block?.items.length || state.pending" @click="openExcluded(index)">
      {{ tr('Editor.ReviewChanges', 'Review changes') }} {{ index + 1 }}
    </button>
  </aside>
  <CompositionStart v-if="!compositionId" :token="token" :account="account" />
  <section v-else-if="finished" ref="completionElement" class="composition-start" role="status" tabindex="-1">
    <h1>{{ tr('Editor.CompositionComparisonFinished', 'Comparison finished') }}</h1>
    <p v-if="finished">{{ tr('Editor.CompositionCKeepsItsSavedContentVisibility', 'C keeps its saved content, visibility and credits. This historical comparison cannot reopen.') }}</p>
    <p v-if="storageError" role="status">{{ storageError }}</p>
    <a :href="`/User/Trip/Edit/${finishedTripId}`">{{ tr('Editor.CompositionContinueOrdinaryEditingOfC', 'Continue ordinary editing of C') }}</a> · <a href="/User/Trip">{{ tr('Editor.MyTrips', 'My Trips') }}</a>
  </section>
  <section v-else ref="workspaceElement" class="composition-workspace" :class="{ 'drawer-collapsed': state.view.collapsed }" :style="{ '--composition-drawer': `${state.view.drawer}%` }" :aria-label="tr('Editor.CompositionTripComparisonWorkspace', 'Trip comparison workspace')">
    <header class="composition-header">
      <div><h1>{{ tr('Editor.CompositionCompareCombine', 'Compare & combine') }}</h1><p v-if="state.workspace"><strong class="source-c">C · {{ state.workspace.current.graph.name }}</strong> · {{ state.workspace.current.graph.isPublic ? tr('Editor.CompositionPublicSavedChangesUpdateTheSame', 'Public · saved changes update the same Trip') : tr('Editor.CompositionPrivateTrip', 'Private Trip') }} · {{ state.status || tr('Editor.CompositionSavedEditable', 'Saved / editable') }}</p></div>
      <nav :aria-label="tr('Editor.CompositionCompositionActions', 'Composition actions')"><a href="/User/Trip">{{ tr('Editor.MyTrips', 'My Trips') }}</a><a v-if="state.workspace" :href="editUrl">{{ tr('Editor.CompositionEditCPublish', 'Edit C / publish') }}</a>
        <button type="button" :disabled="state.loading || state.pending || finishing" @click="state.needsInspection ? reviewCurrent() : refresh()">{{ tr('Editor.CompositionRefreshSavedC', 'Refresh saved C') }}</button>
        <button type="button" :disabled="!state.workspace || state.pending || state.needsInspection || finishing" @click="finish">{{ tr('Editor.CompositionFinishComparison', 'Finish comparison') }}</button>
        <button type="button" class="composition-delete" :disabled="!state.workspace || state.pending || finishing" @click="remove">{{ tr('Editor.CompositionDeleteC', 'Delete C') }}</button>
      </nav>
    </header>
    <div class="composition-feedback" aria-live="polite">
      <p v-if="!state.workspace && state.error">{{ tr('Editor.ComparisonUnavailable', 'The comparison is unavailable. Recover your own Notes in My Trips.') }}</p>
      <p v-if="state.error" role="alert">{{ state.error }} <a :href="editUrl">{{ tr('Editor.CompositionInspectSavedC', 'Inspect saved C') }}</a></p>
      <p v-if="lifecycleError" role="alert">{{ lifecycleError }} <a :href="editUrl">{{ tr('Editor.CompositionInspectSavedC', 'Inspect saved C') }}</a></p>
      <p v-if="draft && replaced(draft.replacementBase, state.workspace?.replacementBase)" role="status">
        {{ tr('Editor.ReplacedTrip', 'This Trip was replaced. Review the current destination before saving.') }}
      </p>
      <p v-if="state.needsInspection" role="status">{{ tr('Editor.CompositionTheSubmittedActionMayStillFinish', 'The submitted action may still finish. Review current C before switching language.') }}</p>
      <p v-if="storageError">{{ storageError }}</p>
      <span v-if="state.loading">{{ tr('Editor.CompositionLoadingCurrentSavedC', 'Loading current saved C…') }}</span><span v-else>{{ state.status }}</span>
    </div>
    <template v-if="state.workspace">
      <div class="composition-map-frame">
        <CompositionMap ref="map" :workspace="state.workspace" :selection="state.view.selection" :counterpart="counterpart" :visible="visible" @select="select" @status="mapStatus = $event" />
        <fieldset class="composition-layers"><legend>{{ tr('Editor.CompositionMapLayers', 'Map layers') }}</legend><label v-for="side in (['a', 'b', 'c'] as const)" :key="side" :class="`source-${side}`"><input v-model="visible[side]" type="checkbox" /> {{ side.toUpperCase() }} · {{ side === 'c' ? tr('Editor.CompositionEditableResult', 'Editable result') : tr('Editor.CompositionReadOnlySource', 'Read-only source') }}</label><button type="button" @click="map?.focus()">{{ tr('Editor.CompositionFocusSelection', 'Focus selection') }}</button></fieldset>
        <p class="composition-map-status" role="status">{{ mapStatus }}</p>
      </div>
      <div class="composition-drawer-bar">
        <div v-if="!state.view.collapsed" class="composition-resize" role="separator" tabindex="0" :aria-label="tr('Editor.CompositionResizeComparisonDrawer', 'Resize comparison drawer')" aria-orientation="horizontal" :aria-valuenow="Math.round(state.view.drawer)" aria-valuemin="25" aria-valuemax="65"
          :title="tr('Editor.CompositionDragOrUseUpDownArrows', 'Drag or use Up/Down arrows; Shift for larger steps; Home/End; Escape cancels drag')" @keydown="resize" @pointerdown="startResize" @pointermove="moveResize" @pointerup="stopResize" @pointercancel="cancelResize" @lostpointercapture="stopResize"></div>
        <button type="button" :aria-expanded="!state.view.collapsed" aria-controls="comparison-drawer" @click="state.view.collapsed = !state.view.collapsed">{{ state.view.collapsed ? tr('Editor.CompositionShowComparison', 'Show comparison') : tr('Editor.CompositionCollapseComparison', 'Collapse comparison') }}</button>
      </div>
      <div v-show="!state.view.collapsed" id="comparison-drawer" class="composition-drawer" :inert="finishing">
        <nav class="composition-tabs" :aria-label="tr('Editor.CompositionComparisonDrawerSections', 'Comparison drawer sections')"><button v-for="tab in ['a', 'b', 'inspector']" :key="tab" type="button" :aria-pressed="state.view.tab === tab" @click="state.view.tab = tab">{{ tab === 'inspector' ? tr('Editor.CompositionInspector', 'Inspector') : tr('Editor.CompositionSource0', 'Source {0}', tab.toUpperCase()) }}</button></nav>
        <SourceTree v-for="side in (['a', 'b'] as const)" v-show="state.view.tab === side" :key="side" :class="`composition-tree-${side}`" :snapshot="sourceSnapshot(state.workspace, side)" :side="side" :selection="state.view.selection" :mappings="state.workspace.mappings" :expanded="state.view.expanded" :counterpart="state.view.selection && counterpart ? { kind: state.view.selection.kind, id: counterpart } : null" @select="select" @expand="expand" />
        <section v-show="state.view.tab === 'inspector'" ref="inspectorElement" class="composition-inspector" :aria-label="tr('Editor.CompositionContextualComparisonInspector', 'Contextual comparison inspector')">
          <h2 ref="inspectorHeading" tabindex="-1" :aria-describedby="state.view.selection && !state.view.blockMode ? 'composition-selection-context' : undefined">{{ state.view.blockMode ? tr('Editor.CompositionReviewedItemBlock', 'Reviewed item block') : selectionTitle }}</h2>
          <p v-if="state.view.selection && !state.view.blockMode" id="composition-selection-context">{{ tr('Editor.CompositionSource01ReadOnlyCaptured', 'Source {0} · {1} · Read-only captured idea', state.view.selection.side.toUpperCase(), tripKind(state.view.selection.kind)) }}</p>
          <p v-if="source?.mediaOmitted" role="status">{{ tr('Editor.CompositionSomeSourceMediaWasOmittedBy', 'Some source media was omitted by its permissions/storage policy. Reselect eligible images explicitly in C’s ordinary editor; copying does not grant media permission.') }}</p>
          <template v-if="choice && !state.view.blockMode && state.view.selection?.kind !== 'trip'">
            <form @submit.prevent="searchCandidates"><label class="composition-field">{{ tr('Editor.CompositionManualCounterpartSearch', 'Manual counterpart search') }}<input v-model="candidateSearch" type="search" maxlength="200" /></label><button :disabled="candidatePending">{{ candidatePending ? tr('Editor.CompositionSearching', 'Searching…') : tr('Editor.CompositionFindPossibleCounterparts', 'Find possible counterparts') }}</button></form>
            <details><summary>{{ tr('Editor.CompositionPossibleMatchReviewNeeded0Suggestions', 'Possible match—review needed · {0} suggestions', number(candidates.length)) }}</summary>
              <p>{{ tr('Editor.CompositionEvidenceHelpsReviewItDoesNot', 'Evidence helps review; it does not prove identity. Nearby Places and overlapping Areas may be distinct.') }}</p>
              <p>{{ tr('Editor.CompositionResultsFor0', 'Results for {0}.', candidateResultSearch ? `“${candidateResultSearch}”` : tr('Editor.CompositionTheUnfilteredSourceSelection', 'the unfiltered source selection')) }}</p>
              <div v-for="candidate in candidates" :key="candidate.destinationId" class="composition-candidate">
                <strong>{{ candidate.name }}</strong> · {{ tr('Editor.CompositionPossibleMatchReviewNeeded', 'Possible match—review needed') }}
                <p>{{ candidate.sameName ? tr('Editor.CompositionSameName', 'Same name') : tr('Editor.CompositionDifferentName', 'Different name') }}<span v-if="candidate.distanceKm !== null"> · {{ tr('Editor.Composition0MetresApart', '{0} metres apart', number(Math.round(candidate.distanceKm * 1000))) }}</span><span v-if="candidate.geometry"> · {{ tr('Editor.CompositionGeometry0', 'Geometry: {0}', candidate.geometry) }}</span><span v-if="candidate.mappedChildren"> · {{ tr('Editor.CompositionConfirmedChildCounterparts0', 'Confirmed child counterparts: {0}', number(candidate.mappedChildren)) }}</span><span v-if="state.view.selection?.kind === 'segment'"> · {{ candidate.mappedAnchors ? tr('Editor.CompositionConfirmedMappedAnchors', 'Confirmed mapped anchors') : tr('Editor.CompositionDifferentOrUnconfirmedAnchors', 'Different or unconfirmed anchors') }} · {{ tr('Editor.CompositionMode0Profile1', 'Mode: {0} · Profile: {1}', candidate.sameMode ? tr('Editor.CompositionSame', 'same') : tr('Editor.CompositionDifferent', 'different'), candidate.sameProfile ? tr('Editor.CompositionSame', 'same') : tr('Editor.CompositionDifferent', 'different')) }}</span></p>
                <button type="button" @click="choice.destinationId = candidate.destinationId; choice.decision = 'reuse'">{{ tr('Editor.CompositionReviewThisCCounterpart', 'Review this C counterpart') }}</button>
              </div>
            </details>
          </template>
          <div v-if="draft" :aria-busy="state.pending">
            <p v-if="draft.inspection" role="status">{{ draft.inspection === 'retired'
        ? tr('Editor.RetiredSelection', 'An earlier copy may already exist. Review the destination before saving again.')
        : draft.inspection === 'uncertain'
              ? tr('Editor.SelectionUncertain', 'An earlier save succeeded. Some choices may already be included. Inspect the destination before applying them again.')
              : tr('Editor.ReviewChanged', 'The Trip changed. Review your saved changes before saving.') }}</p>
            <p>{{ tr('Editor.CompositionTheseReviewChoicesAreLocalUntil', 'These review choices are local until Apply. All earlier successful actions are already saved in C.') }}</p>
            <template v-for="(item, index) in draft.items" :key="`${item.kind}/${item.sourceId}`">
              <p v-if="state.view.blockMode"><strong>{{ tr('Editor.CompositionBlockItem0', 'Block item {0}', number(index + 1)) }}</strong>
                <button type="button" :disabled="index === 0" @click="[draft.items[index - 1], draft.items[index]] = [draft.items[index], draft.items[index - 1]]">{{ tr('Editor.CompositionMoveUpInBlock', 'Move up in block') }}</button>
                <button type="button" :disabled="index === draft.items.length - 1" @click="[draft.items[index], draft.items[index + 1]] = [draft.items[index + 1], draft.items[index]]">{{ tr('Editor.CompositionMoveDownInBlock', 'Move down in block') }}</button>
              </p>
              <ChoiceControls :workspace="state.workspace" :review="draft" :choice="item" :editor-url="editUrl" :options="options" />
              <FieldChoices v-if="item.decision === 'copy' || item.decision === 'reuse' && find(draft.baseline, item.kind, item.destinationId)" :workspace="state.workspace" :review="draft" :choice="item" :editor-url="editUrl" :options="options" />
              <button v-if="state.view.blockMode" type="button" @click="removeChoice(state.view, draft, index)">{{ tr('Editor.CompositionRemoveFromLocalBlock', 'Remove from local block') }}</button>
            </template>
            <button v-if="state.view.blockMode && draft.items.length > 1" type="button" @click="syncBlock">{{ tr('Editor.CompositionUseFirstItemSDestinationPosition', 'Use first item’s destination / position for same-type copies') }}</button>
            <button v-if="state.view.blockMode" type="button" :disabled="state.pending" @click="clearBlock">{{ tr('Editor.CompositionClearLocalBlock', 'Clear local block') }}</button>
            <p v-if="state.view.blockMode">{{ tr('Editor.CompositionNewSiblingsInEachDestinationList', 'New siblings in each destination list enter one contiguous block in the displayed order. Reused identities stay at their current positions.') }}</p>
            <div class="composition-actions"><button type="button" :disabled="state.pending || state.needsInspection || finishing || !!draft.inspection || unavailable(state.workspace, draft) || !draft.items.length" @click="apply">{{ state.pending ? tr('Editor.CompositionSavingSubmittedAction', 'Saving submitted action…') : tr('Editor.CompositionApplyReviewedActionToC', 'Apply reviewed action to C') }}</button>
              <button type="button" :disabled="state.pending" @click="reviewCurrent">{{ tr('Editor.CompositionReviewCurrentCRefreshOriginals', 'Review current C / refresh originals') }}</button>
              <button v-if="!state.view.blockMode" type="button" @click="addToBlock">{{ tr('Editor.CompositionAddThisReviewedItemToBlock', 'Add this reviewed item to block') }}</button>
            </div>
          </div>
          <p v-else>{{ tr('Editor.CompositionSelectASourceRegionPlaceArea', 'Select a source Region, Place, Area, Trip details or Trip-level Segment. The map focuses its actual geography.') }}</p>
          <p v-if="state.view.block?.items.length"><button type="button" @click="state.view.blockMode = !state.view.blockMode">{{ state.view.blockMode ? tr('Editor.CompositionReturnToSelectedItem', 'Return to selected item') : tr('Editor.CompositionReviewBlock0Items', 'Review block · {0} items', state.view.block.items.length) }}</button></p>
          <details class="composition-credits"><summary>{{ tr('Editor.SourcesCredits', 'Sources & credits') }}</summary><p>{{ tr('Editor.CompositionOwnerSContributions0InheritedTerms', 'Owner’s contributions: {0}. Inherited terms stay separate. Copy/adoption carries applicable source notices.', state.workspace.current.graph.contributionPolicy || tr('Editor.CompositionNoPublicationGrantSelected', 'No publication grant selected')) }}</p>
            <p v-for="(credit, index) in credits" :key="index">{{ credit.contributor }} · {{ credit.sourceTitle }} · {{ credit.licence }}<br />{{ credit.notices }} {{ credit.modifications }}</p>
            <p v-if="source && source.graph.id !== state.workspace.current.graph.id">{{ tr('Editor.CompositionReviewSourceTerms0', 'Review source terms: {0}', source.graph.contributionPolicy || tr('Editor.CompositionOwnedSource', 'Owned source')) }}<span v-for="(credit, index) in source.graph.credits" :key="index"> · {{ credit.contributor }} · {{ credit.sourceTitle }} · {{ credit.licence }} · {{ credit.notices }} {{ credit.modifications }}</span></p>
            <a :href="editUrl">{{ tr('Editor.CompositionInspectCorrectPublishableCreditsInTrip', 'Inspect/correct publishable credits in Trip settings') }}</a>
          </details>
        </section>
      </div>
    </template>
    <p v-else class="composition-start">{{ tr('Editor.CompositionLoadingOrComparisonUnavailable', 'Loading or comparison unavailable.') }} <button type="button" :disabled="state.loading" @click="refresh()">{{ tr('Editor.CompositionTryReadingAgain', 'Try reading again') }}</button> · <a href="/User/Trip">{{ tr('Editor.MyTrips', 'My Trips') }}</a></p>
  </section>
  <ConfirmDialog />
</template>
