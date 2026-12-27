<script setup lang="ts">
import { recoveryVisit } from '../../../../wwwroot/js/Areas/User/Trip/recoveryAccess.js';
import { preserveExcluded, removeChoice } from '../../../../wwwroot/js/Areas/User/Trip/selectionSettlement.js';
import { selectedReuse, validBase, replaced } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { message as tr, number } from '../../../../wwwroot/js/localization/messages.js';
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import SourceTree from './SourceTree.vue';
import CompositionMap from './CompositionMap.vue';
import ChoiceControls from './ChoiceControls.vue';
import FieldChoices from './FieldChoices.vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import { confirm, disposeConfirmDialogHost } from '../composables/useConfirmDialog';
import { compositionApi, CompositionError } from './compositionApi';
import { unavailable, changedSelection, requireSelection, selectionRevision, compositionPlanningScopes } from './compositionPlanning';
import { createCompositionState, type RetainedView } from './compositionState';
import { buildAction, copy, find, newChoice, newReview, reviewAgainstCurrent } from './compositionModel';
import { displayLabel, tripKind } from './compositionPresentation';
import type { Selection, SourceOption, Workspace } from './compositionTypes';
import type { EditorOptions } from '../types';
import { useCompositionDraft } from './useCompositionDraft';
import { useCompositionLanguage } from './useCompositionLanguage';
import './composition.css';

const props = defineProps<{ account: string; token: string; source: string; destination: string }>();
const api = compositionApi(props.token);
let store = createCompositionState(props.account, 'copy', tr('Editor.CompositionDestinationTrip2', 'destination Trip'));
const state = ref(store.state);
const sourceId = ref(props.source); const destinationId = ref(props.destination);
const sourceSearch = ref(''); const destinationSearch = ref('');
const sources = ref<SourceOption[]>([]); const destinations = ref<SourceOption[]>([]);
const preview = ref<CopyPreview | null>(null); const options = ref<EditorOptions | null>(null);
const map = ref<InstanceType<typeof CompositionMap> | null>(null); const mapStatus = ref('');
const visible = ref({ a: false, b: true, c: true });
const loading = ref(false); const error = ref(''); const expanded = ref<string[]>([]);
const restoredNeedsReview = ref(false);
const pendingComparison = ref<Awaited<ReturnType<typeof selectionRevision>>>();
let generation = 0; let disposed = false;
interface Original { kind: string; id: string; value: string; children?: string }
interface CopyPreview { replacementBase?: string; sourceTripId: string; tripId: string; source: Workspace['sourceB']; current: Workspace['current']; context: string; originals: Original[] }
type CopyPair = { source: string; destination: string };
type RetainedCopy = CopyPair & { reviewed: CopyPair | null; view: RetainedView };
let restored: RetainedCopy | null = null;
const draft = computed(() => state.value.view.block);
/** Selection can change without transferring the authored view to a different preview. */
const readDraft = () => JSON.stringify({ source: sourceId.value, destination: destinationId.value,
  reviewed: preview.value ? { source: preview.value.sourceTripId, destination: preview.value.tripId } : restored?.reviewed ?? null,
  view: preview.value ? state.value.view : restored?.view ?? state.value.view } satisfies RetainedCopy);
const retainedView = useCompositionDraft(props.account, `copy/${props.source}/${props.destination}`, readDraft, serialized => {
  const saved: RetainedCopy = JSON.parse(serialized);
  // Reject unsupported rows and keep authored choices bound to their reviewed destination.
  if (saved.reviewed === undefined || saved.view.block && saved.view.block.baseline.graph.id !== saved.reviewed?.destination)
    throw new Error('Invalid retained Copy draft.');
  sourceId.value = saved.source; destinationId.value = saved.destination; restored = saved;
}, () => { error.value = tr('Editor.LifecycleStorageUnavailable', 'Trip save storage is unavailable. Check browser storage and try again.'); });
const { hydrated } = retainedView;
/** Manual preview becomes available after startup has resolved the hydrated draft. */
const startupComplete = ref(false);
useCompositionLanguage(
  () => Boolean(draft.value?.items.length || restored?.view.block?.items.length || sourceId.value !== props.source || destinationId.value !== props.destination),
  () => state.value.pending || state.value.needsInspection
);
const editUrl = computed(() => preview.value ? `/User/Trip/Edit/${preview.value.tripId}` : '/User/Trip');
/** Withhold preview material while keeping the reviewed pair and authored work independently. */
function withdraw(): void {
  if (preview.value) restored = JSON.parse(readDraft());
  ++generation;
  preview.value = null;
  pendingComparison.value = undefined;
  store.withdraw();
  options.value = null;
  sources.value = [];
  destinations.value = [];
  loading.value = false;
}

/** Never reuse a previous visit's graph, including on a back-forward cache return. */
function resume(): void {
  void search(false);
  void search(true);
  void load('startup');
}

const pairMatches = computed(() => preview.value?.sourceTripId === sourceId.value && preview.value?.tripId === destinationId.value);
const selected = computed(() => draft.value?.items.flatMap(c => [c, ...c.withChildren ? c.children : []])
  .find(c => c.kind === state.value.view.selection?.kind && c.sourceId === state.value.view.selection?.id));

/** Source discovery and destination ownership use the existing bounded source catalogue. */
async function search(owned: boolean): Promise<void> {
  const visiting = recoveryVisit('trip-composition-app');
  const field = owned ? destinationSearch.value : sourceSearch.value;
  try {
    const values = await api.sources(field, owned);
    if (!visiting() || disposed || field !== (owned ? destinationSearch.value : sourceSearch.value)) return;
    if (owned) destinations.value = values; else sources.value = values;
  } catch (e) { error.value = e instanceof Error ? e.message : tr('Editor.CompositionTripSearchUnavailable', 'Trip search unavailable.'); }
}
/** Restores the reviewed pair or previews the selected pair after any required consent. */
async function load(mode: 'manual' | 'startup' = 'manual'): Promise<void> {
  if (!recoveryVisit('trip-composition-app')() || !hydrated.value || mode === 'manual' && !startupComplete.value || state.value.pending || loading.value) return;
  const selectedPair = { source: sourceId.value, destination: destinationId.value };
  const saved = restored;
  const savedPair = saved?.reviewed;
  const restoring = Boolean(savedPair && (mode === 'startup' || savedPair.source === selectedPair.source && savedPair.destination === selectedPair.destination));
  const { source, destination } = (restoring ? savedPair : null) ?? selectedPair;
  if (!source || !destination) return;
  const owner = store;
  const same = pairMatches.value;
  const retained = restoring ? saved?.view : null;
  const visiting = recoveryVisit('trip-composition-app');
  const isCurrent = () => visiting() && !disposed && store === owner && (restoring || sourceId.value === source && destinationId.value === destination);
  // Only the explicit review of the submitted pair can retire its inspection requirement.
  if (owner.state.needsInspection && !same && !restoring) return;
  // Replacement consent belongs to this pair and these choices, including selection and expansion.
  const reviewState = () => JSON.stringify({ view: state.value.view, expanded: expanded.value });
  const confirmed = reviewState();
  const choicesToReplace = draft.value?.items ?? restored?.view.block?.items;
  const affected = same && choicesToReplace?.flatMap(item => [item, ...item.withChildren ? item.children : []])
    .some(item => item.decision === 'reuse' && ['notes', 'planning'].some(key =>
      item.fields[key] && item.fields[key].operation !== 'keep'));
  if (!restoring && !affected && choicesToReplace?.length && !await confirm({ title: same ? tr('Editor.CompositionReviewCurrentSourceAndDestination', 'Review current source and destination?') : tr('Editor.CompositionChangeTheCopyContext', 'Change the copy context?'),
    message: same ? tr('Editor.CompositionReplaceTheReviewedOriginalsWithCurrent', 'Replace the reviewed originals with current source and destination values. Keep your choices for inspection; review changed values before applying.') : tr('Editor.CompositionClearTheseUnappliedChoicesAndPreview', 'Clear these unapplied choices and preview the selected source and destination?'),
    confirmLabel: tr('Editor.CompositionReviewCurrentValues', 'Review current values'), cancelLabel: tr('Editor.CompositionKeepChoices', 'Keep choices') })) return;
  if (!isCurrent()) return;
  if (!same && reviewState() !== confirmed) {
    error.value = tr('Editor.CompositionCopyChoicesChangedDuringConfirmationThey', 'Copy choices changed during confirmation. They remain in the previous context. Preview again to confirm replacement.');
    return;
  }
  const attempt = ++generation;
  let qualified = false;
  loading.value = true; error.value = '';
  try {
    const value = await api.request<CopyPreview>(`/api/trip-compositions/copy-preview?${new URLSearchParams({ sourceTripId: source, destinationTripId: destination })}`);
    if (!isCurrent() || attempt !== generation) return;
    if (value.sourceTripId !== source || value.tripId !== destination || !Array.isArray(value.originals) || !value.context)
      throw new Error(tr('Editor.CompositionThePreviewDoesNotMatchThe', 'The preview does not match the selected Trips. Review again.'));
    const previous = retained?.block ?? (same ? draft.value : null);
    if (previous?.items.flatMap(c => [c, ...c.children]).some(c => !find(value.source, c.kind, c.sourceId)))
      throw new Error(tr('Editor.CompositionASelectedSourceObjectWasRemoved', 'A selected source object was removed. Keep the old review or remove that local choice before refreshing.'));
    const choices = same ? copy(draft.value?.items ?? []) : [];
    const selection = same ? copy(state.value.view.selection) : null;
    const next = createCompositionState(props.account, 'copy', tr('Editor.CompositionDestinationTrip2', 'destination Trip'));
    const workspace: Workspace = { replacementBase: value.replacementBase, compositionId: 'copy', tripId: value.tripId, sourceA: value.source, sourceB: value.source, current: value.current, mappings: [] };
    if (!await next.read(async () => workspace)) throw new Error(next.state.error);
    if (!isCurrent() || attempt !== generation) { next.dispose(); return; }
    qualified = true;
    if (reviewState() !== confirmed) {
      next.dispose();
      throw new Error(tr('Editor.CompositionCopyChoicesChangedWhileThePreview', 'Copy choices changed while the preview loaded. They remain in the previous context. Preview again to confirm replacement.'));
    }
    if (same && draft.value) {
      const old = copy(draft.value);
      next.state.view.excluded = copy(state.value.view.excluded ?? []);
      preserveExcluded(next.state.view, old);
      choices.splice(0, choices.length, ...old.items);
    }
    const review = newReview(workspace, 'b'); review.items = choices; next.state.view.block = review; next.state.view.blockMode = true;
    next.state.view.selection = selection;
    const missing = previous && unavailable(workspace, previous);
    const comparison = previous?.items.length && !missing && (same || previous.inspection) ?
      await selectionRevision(retainedView.identity, props.account, workspace, previous, true) : undefined;
    if ((comparison || missing) && same && draft.value) {
      // Show the live preview beside prior originals. Adoption is a separate, read-only action.
      next.state.view.block = copy(draft.value);
      next.state.view.excluded = copy(state.value.view.excluded ?? []);
    }
    if (!isCurrent() || attempt !== generation || reviewState() !== confirmed) { next.dispose(); return; }
    pendingComparison.value = comparison;
    if (retained) {
      next.state.view = retained;
      next.state.view.block ??= newReview(workspace, 'b');
    }
    next.observe(workspace);
    restoredNeedsReview.value = !!comparison || !!retained?.block?.items.length || !!next.state.view.block?.inspection;
    restored = null;
    store.dispose(); store = next; state.value = store.state; preview.value = value;
    state.value.status = tr('Editor.CompositionPreviewReadyChooseObjectsDestinationsDependencies', 'Preview ready. Choose objects, destinations, dependencies and selected fields.');
    if (!same) expanded.value = value.source.regionOrder.map(id => `b/${id}`);
    options.value = null;
    try { const editor = await api.editorState(value.tripId); if (!disposed && attempt === generation) options.value = editor.options; }
    catch { /* Existing source choices and review remain usable; ordinary editing can repair unavailable route options. */ }
  } catch (e) {
    if (!disposed && attempt === generation) {
      // A refused switch says nothing about the previous pair. A failed refresh withdraws it.
      if ((same || restoring) && (!qualified || reviewState() === confirmed)) withdraw();
      error.value = e instanceof Error ? e.message : tr('Editor.CompositionPreviewUnavailable', 'Preview unavailable.');
    }
  }
  finally { if (!disposed && attempt === generation) loading.value = false; }
}
 /** Adopt only the displayed pair and exact input after checking both source access and destination facts. */
async function usePreview(): Promise<void> {
  const visiting = recoveryVisit('trip-composition-app');
  const prior = pendingComparison.value;
  const shown = preview.value;
  const review = draft.value;
  const workspace = state.value.workspace;
  if (!prior || !shown || !review || !workspace || loading.value || !pairMatches.value) return;
  const body = readDraft();
  loading.value = true;
  try {
    const { sourceTripId, tripId } = shown;
    const updated = await api.request<CopyPreview>('/api/trip-compositions/copy-preview?' +
      new URLSearchParams({ sourceTripId, destinationTripId: tripId }));
    if (!visiting() || shown !== preview.value) return;
    if (updated.tripId !== tripId || updated.sourceTripId !== sourceTripId ||
        JSON.stringify(updated.source) !== JSON.stringify(shown.source)) throw changedSelection();
    store.observe({ ...workspace, current: updated.current });
    requireSelection(prior, await selectionRevision(retainedView.identity, props.account,
      { ...workspace, current: updated.current, replacementBase: updated.replacementBase }, review, true));
    if (!visiting() || disposed || readDraft() !== body || shown !== preview.value || pendingComparison.value !== prior) throw changedSelection();
    preserveExcluded(state.value.view, review);
    reviewAgainstCurrent(workspace, review);
    review.approval = prior;
    delete review.inspection;
    pendingComparison.value = undefined;
    restoredNeedsReview.value = false;
    error.value = '';
  } catch {
    if (visiting() && shown === preview.value) {
      withdraw();
      error.value = changedSelection().message;
    }
  }
  finally { loading.value = false; }
}

/** Selection stays editable during waits; submitted actions retain their own immutable draft and ownership. */
function select(selection: Selection): void {
  if (!state.value.workspace || selection.kind === 'trip' || !draft.value) return;
  state.value.view.selection = selection;
  if (!selected.value) {
    // A scope-off child remains the same owner when selected independently, then folds back without replacement.
    const parent = draft.value.items.find(item => item.children.some(child =>
      child.kind === selection.kind && child.sourceId === selection.id));
    const cached = parent?.children.find(c => c.kind === selection.kind && c.sourceId === selection.id);
    if (parent && cached) parent.children = parent.children.filter(child => child !== cached);
    draft.value.items.push(cached ?? newChoice(state.value.workspace, 'b', selection.kind, selection.id));
  }
}
function expand(key: string, open: boolean): void {
  expanded.value = open ? [...new Set([...expanded.value, key])] : expanded.value.filter(x => x !== key);
}
/** One apply sends reviewed source originals plus the existing composition intent; never retries an unconfirmed copy. */
async function apply(): Promise<void> {
  if (!draft.value?.items.length || state.value.pending || loading.value || draft.value.inspection || !preview.value || !state.value.workspace || !pairMatches.value || restoredNeedsReview.value) return;
  if (unavailable(state.value.workspace, draft.value)) return;
  const owned = store; const submittedPreview = copy(preview.value); const submittedDraft = draft.value;
  const workspace = state.value.workspace;
  const authored = readDraft();
  let ownsSavedDraft = false;
  const account = props.account;
  const root = document.getElementById('trip-composition-app');
  const visiting = recoveryVisit('trip-composition-app');
  const live = () => !!preview.value && visiting() && !disposed && props.account === account && root?.isConnected === true &&
    root.dataset.accountId === account && store === owned && sourceId.value === submittedPreview.sourceTripId &&
    destinationId.value === submittedPreview.tripId;
  try {
    const action = buildAction(workspace, submittedDraft);
    await owned.submit(submittedDraft, action, async frozen => {
      const selected = frozen.items.flatMap(i => [i, ...i.children ?? []]);
      const identities = new Set(selected.map(i => `${i.kind}/${i.sourceId}`).concat(selected.flatMap(i => (i.anchors ?? []).map(a => `place/${a.sourceId}`))));
      const originals = submittedPreview.originals.filter(o => identities.has(`${o.kind}/${o.id}`));
      const { sourceTripId, tripId } = submittedPreview;
      const scopes = compositionPlanningScopes(tripId, frozen, submittedPreview.source.planning ? sourceTripId : undefined);
      const current = () => live() && draft.value === submittedDraft && readDraft() === authored;
      let reviewed;
      if (selectedReuse(frozen).length) {
        reviewed = await selectionRevision(retainedView.identity, account, workspace, submittedDraft);
        if (submittedDraft.approval) requireSelection(submittedDraft.approval, reviewed);
        try {
          const latest = await api.request<CopyPreview>('/api/trip-compositions/copy-preview?' +
            new URLSearchParams({ sourceTripId, destinationTripId: tripId }));
          if (!live() || latest.sourceTripId !== sourceTripId || latest.tripId !== tripId ||
              JSON.stringify(latest.source) !== JSON.stringify(submittedPreview.source)) throw changedSelection();
          const fresh = { ...workspace, current: latest.current, replacementBase: latest.replacementBase };
          owned.validateWorkspace(fresh);
          owned.observe(fresh);
          requireSelection(reviewed, await selectionRevision(retainedView.identity, account, fresh, submittedDraft, true, !!submittedDraft.approval));
          const owner = await api.editorState(tripId);
          if (!validBase(frozen.replacementBase) || owner.replacementBase !== frozen.replacementBase ||
              owner.ownerId !== account || owner.tripId !== tripId) throw changedSelection();
        } catch (failure) {
          if (live()) {
            withdraw();
            error.value = changedSelection().message;
          }
          throw failure;
        }
      }
      const revision = await retainedView.stage(authored);
      await api.write(account, 'copy', [sourceTripId, tripId], { sourceTripId, destinationTripId: tripId,
        replacementBase: frozen.replacementBase, context: submittedPreview.context, originals, items: frozen.items }, current, revision, scopes, tripId, retainedView.slot, false, reviewed?.stamp);
      // A late reply for an old pair cannot publish its graph over a new pair.
      if (!live()) return null;
      const settled = await retainedView.settled().catch(() => null);
      ownsSavedDraft = !!settled;
      if (!live()) return null;
      if (settled && !settled.block) {
        owned.state.view.excluded = settled.excluded;
        owned.state.view.block = newReview(workspace, 'b');
      }
      const updated = await api.request<CopyPreview>(`/api/trip-compositions/copy-preview?${new URLSearchParams({ sourceTripId, destinationTripId: tripId })}`);
      if (!live()) return null;
      if (updated.sourceTripId !== sourceTripId || updated.tripId !== tripId ||
          JSON.stringify(updated.source) !== JSON.stringify(submittedPreview.source)) {
        withdraw();
        return null;
      }
      preview.value = updated;
      return { replacementBase: updated.replacementBase, compositionId: 'copy', tripId: updated.tripId, current: updated.current, mappings: [] };
    }, () => {
      if (owned.state.workspace && !owned.state.view.block?.items.length) owned.state.view.block = newReview(owned.state.workspace, 'b');
    }, {
      settled: () => live() && ownsSavedDraft, ownsAttempt: () => live() && ownsSavedDraft,
      preparation: {
        cancelledMessage: tr('Editor.CompositionCopyNotAppliedChoicesRetained', 'Copy not applied. Choices retained.'),
        review: frozen => api.prepare(workspace, frozen, message => confirm({
          title: tr('Editor.CompositionReviewDestinationConsequences', 'Review destination consequences'), message,
          confirmLabel: tr('Editor.CompositionApplyReviewedCopy', 'Apply reviewed copy'),
          cancelLabel: tr('Editor.CompositionKeepChoices', 'Keep choices'), variant: 'warning'
        }))
      }
    });
  } catch (e) { error.value = e instanceof Error ? e.message : tr('Editor.CompositionReviewTheSelectedChoices', 'Review the selected choices.'); }
}
onMounted(async () => {
  window.addEventListener('trip-recovery-withdraw', withdraw);
  window.addEventListener('trip-recovery-resume', resume);
  try { await retainedView.ready(); }
  catch { return; } // The draft storage handler provides recovery guidance.
  if (disposed) return;
  // Catalogue responses populate selectors independently of the initial preview decision.
  void search(false);
  void search(true);
  await load('startup');
  startupComplete.value = true;
});
onUnmounted(() => {
  window.removeEventListener('trip-recovery-withdraw', withdraw);
  window.removeEventListener('trip-recovery-resume', resume);
  disposed = true; ++generation; store.dispose(); disposeConfirmDialogHost(); });
/** Restore only the retained child group, never the successful parent. */
function openExcluded(index: number): void {
  const view = state.value.view;
  if (!view.excluded?.[index] || view.block?.items.length) return;
  view.block = view.excluded.splice(index, 1)[0];
  restoredNeedsReview.value = true;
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
  <section class="copy-to-trip" :aria-label="tr('Editor.CompositionCopyToExistingTrip', 'Copy to existing Trip')">
    <header><h1>{{ tr('Editor.CompositionCopyToExistingTrip', 'Copy to existing Trip') }}</h1><p>{{ tr('Editor.CompositionChooseAnOwnedOrPubliclyReusable', 'Choose an owned or publicly reusable source and an existing Trip you own. Source Trips stay unchanged.') }}</p><a href="/User/Trip">{{ tr('Editor.MyTrips', 'My Trips') }}</a></header>
    <div class="copy-context">
      <fieldset :disabled="!hydrated"><legend>{{ tr('Editor.CompositionReadOnlySource', 'Read-only source') }}</legend><form @submit.prevent="search(false)"><label class="composition-field">{{ tr('Editor.CompositionFindSourceTrip', 'Find source Trip') }}<input v-model="sourceSearch" type="search" maxlength="200" /></label><button>{{ tr('Editor.CompositionSearchSources', 'Search sources') }}</button></form>
        <label class="composition-field">{{ tr('Editor.CompositionSourceTrip', 'Source Trip') }}<select v-model="sourceId" :aria-label="tr('Editor.CompositionSourceTrip', 'Source Trip')"><option value="">{{ tr('Editor.CompositionSelectSource', 'Select source') }}</option><option v-if="sourceId && !sources.some(x => x.id === sourceId)" :value="sourceId">{{ tr('Editor.CompositionSelectedSource', 'Selected source') }}</option><option v-for="item in sources" :key="item.id" :value="item.id">{{ item.name }} · {{ item.owned ? tr('Editor.CompositionOwned', 'Owned') : item.contributionPolicy }}</option></select></label></fieldset>
      <fieldset :disabled="!hydrated"><legend>{{ tr('Editor.CompositionExistingOwnedDestination', 'Existing owned destination') }}</legend><form @submit.prevent="search(true)"><label class="composition-field">{{ tr('Editor.CompositionFindDestinationTrip', 'Find destination Trip') }}<input v-model="destinationSearch" type="search" maxlength="200" /></label><button>{{ tr('Editor.CompositionSearchDestinations', 'Search destinations') }}</button></form>
        <label class="composition-field">{{ tr('Editor.CompositionDestinationTrip', 'Destination Trip') }}<select v-model="destinationId" :aria-label="tr('Editor.CompositionDestinationTrip', 'Destination Trip')"><option value="">{{ tr('Editor.CompositionSelectDestination', 'Select destination') }}</option><option v-if="destinationId && !destinations.some(x => x.id === destinationId)" :value="destinationId">{{ tr('Editor.CompositionSelectedDestination', 'Selected destination') }}</option><option v-for="item in destinations" :key="item.id" :value="item.id">{{ item.name }}</option></select></label></fieldset>
    </div>
    <button type="button" :disabled="!startupComplete || loading || state.pending || state.needsInspection && !pairMatches && !restored || !sourceId || !destinationId" @click="load()">{{ loading ? tr('Editor.CompositionLoadingPreview', 'Loading preview…') : preview && pairMatches ? tr('Editor.CompositionRefreshAndReviewCurrentValues', 'Refresh and review current values') : tr('Editor.CompositionPreviewCopyChoices', 'Preview copy choices') }}</button>
    <div aria-live="polite"><p v-if="error || state.error" role="alert">{{ error || state.error }} <a :href="editUrl">{{ tr('Editor.CompositionInspectDestinationTrip', 'Inspect destination Trip') }}</a></p><p>{{ state.status }}</p>
      <p v-if="draft && replaced(draft.replacementBase, state.workspace?.replacementBase)" role="status">
        {{ tr('Editor.ReplacedTrip', 'This Trip was replaced. Review the current destination before saving.') }}
      </p>
      <p v-if="state.needsInspection" role="status">{{ tr('Editor.CompositionTheSubmittedCopyMayStillFinish', 'The submitted copy may still finish. Review the current values for the original pair before switching language.') }}</p>
      <p v-if="state.pending">{{ tr('Editor.CompositionSavingTheSubmittedChoices', 'Saving the submitted choices…') }}</p><p v-if="preview && !pairMatches">{{ tr('Editor.CompositionTripSelectionChangedPreviewTheSelected', 'Trip selection changed. Preview the selected pair before applying choices.') }}</p></div>
    <p v-if="!state.workspace && (error || state.error)">{{ tr('Editor.ComparisonUnavailable', 'The comparison is unavailable. Recover your own Notes in My Trips.') }}</p>
    <template v-if="preview && state.workspace && draft">
      <p v-if="draft.inspection" role="status">{{ draft.inspection === 'retired'
        ? tr('Editor.RetiredSelection', 'An earlier copy may already exist. Review the destination before saving again.')
        : draft.inspection === 'uncertain'
        ? tr('Editor.SelectionUncertain', 'An earlier save succeeded. Some choices may already be included. Inspect the destination before applying them again.')
        : tr('Editor.ReviewChanged', 'The Trip changed. Review your saved changes before saving.') }}</p>
      <h2>{{ tr('Editor.CompositionDestination0', 'Destination · {0}', state.workspace.current.graph.name) }}</h2><p>{{ state.workspace.current.graph.isPublic ? tr('Editor.CompositionPublicSavedContentUpdatesThisTrip', 'Public · saved content updates this Trip') : tr('Editor.TripPrivate', 'Private') }} · <a :href="editUrl">{{ tr('Editor.CompositionEditInspectDestinationTrip', 'Edit / inspect destination Trip') }}</a></p>
      <p v-if="preview.source.mediaOmitted" role="status">{{ tr('Editor.CompositionUnqualifiedSourceCoversAndNotesImages', 'Unqualified source covers and Notes images were omitted. Copying does not grant media permission; reselect eligible images in the destination editor.') }}</p>
      <div class="copy-map">
        <CompositionMap ref="map" :workspace="state.workspace" :selection="state.view.selection" :counterpart="selected?.destinationId || ''" :visible="visible" :map-label="tr('Editor.CompositionSourceAndExistingDestinationTripMap', 'Source and existing destination Trip map')" @select="select" @status="mapStatus = $event" />
      </div>
      <fieldset><legend>{{ tr('Editor.CompositionPreviewMap', 'Preview map') }}</legend><label><input v-model="visible.b" type="checkbox" /> {{ tr('Editor.CompositionSourceOrange', 'Source (orange)') }}</label> · <label><input v-model="visible.c" type="checkbox" /> {{ tr('Editor.CompositionDestinationGreen', 'Destination (green)') }}</label><button type="button" @click="map?.focus()">{{ tr('Editor.CompositionFocusSelectedGeography', 'Focus selected geography') }}</button></fieldset><p role="status">{{ mapStatus }}</p>
      <div class="copy-review">
        <SourceTree :snapshot="preview.source" side="b" :selection="state.view.selection" :mappings="[]" :expanded="expanded" objects-only :caption="tr('Editor.CompositionSource', 'Source')" @select="select" @expand="expand" />
        <section :aria-label="tr('Editor.CompositionReviewedCopyChoices', 'Reviewed copy choices')">
          <h2>{{ tr('Editor.CompositionReviewProposedEffect0Selected', 'Review proposed effect · {0} selected', number(draft.items.length)) }}</h2>
          <p>{{ tr('Editor.CompositionEachListReceivesAContiguousBlock', 'Each list receives a contiguous block in the displayed order. Reused objects keep their identity, container and position. Trip metadata is unchanged; own planning is copied only when explicitly selected.') }}</p>
          <p v-if="!draft.items.length">{{ tr('Editor.CompositionSelectARegionPlaceAreaOr', 'Select a Region, Place, Area or Trip-level Segment from the source.') }}</p>
          <details v-for="(item, index) in draft.items" :key="`${item.kind}/${item.sourceId}`" :open="item === selected || item.withChildren && item.children.includes(selected!)">
            <summary>{{ index + 1 }} · {{ tripKind(item.kind) }} · {{ displayLabel(find(preview.source, item.kind, item.sourceId), item.kind) }}</summary>
            <button type="button" :disabled="index === 0" @click="[draft.items[index - 1], draft.items[index]] = [draft.items[index], draft.items[index - 1]]">{{ tr('Editor.MoveUp', 'Move up') }}</button>
            <button type="button" :disabled="index === draft.items.length - 1" @click="[draft.items[index], draft.items[index + 1]] = [draft.items[index + 1], draft.items[index]]">{{ tr('Editor.MoveDown', 'Move down') }}</button>
            <button type="button" @click="removeChoice(state.view, draft, index)">{{ tr('Editor.CompositionRemoveLocalChoice', 'Remove local choice') }}</button>
            <ChoiceControls :workspace="state.workspace" :review="draft" :choice="item" :editor-url="editUrl" :options="options" existing-trip />
            <FieldChoices v-if="item.decision === 'copy' || item.decision === 'reuse' && find(draft.baseline, item.kind, item.destinationId)" :workspace="state.workspace" :review="draft" :choice="item" :editor-url="editUrl" :options="options" existing-trip />
          </details>
          <details class="composition-credits"><summary>{{ tr('Editor.CompositionApplicableSourceCreditsNotices', 'Applicable source credits & notices') }}</summary>
            <p>{{ tr('Editor.CompositionDestinationOwnerSContributionPolicyStays', 'Destination owner’s contribution policy stays {0}. Inherited notices remain separate.', state.workspace.current.graph.contributionPolicy || tr('Editor.CompositionUnselected', 'unselected')) }}</p>
            <p v-if="!preview.source.planning">{{ preview.source.graph.name }} · {{ preview.source.graph.contributionPolicy }} · {{ tr('Editor.CompositionSelectedContentAdapted', 'Selected content adapted.') }}</p>
            <p v-for="(credit, index) in preview.source.graph.credits" :key="index">{{ credit.contributor }} · {{ credit.sourceTitle }} · {{ credit.licence }} · {{ credit.notices }} {{ credit.modifications }}</p>
            <p>{{ tr('Editor.CompositionApplicableNoticesAccompanyCopiedContentOr', 'Applicable notices accompany copied content or selected source fields. Existing destination notices stay.') }}</p>
          </details>
          <button v-if="pendingComparison" type="button" :disabled="loading || !pairMatches" @click="usePreview">
            {{ tr('Editor.UseComparison', 'Use this comparison') }}
          </button>
          <button type="button" :disabled="state.pending || state.needsInspection || restoredNeedsReview || !!draft.inspection || unavailable(state.workspace, draft) || loading || !pairMatches || !draft.items.length" @click="apply">{{ state.pending ? tr('Editor.CompositionSavingSubmittedCopy', 'Saving submitted copy…') : tr('Editor.CompositionApplyReviewedCopyToDestination', 'Apply reviewed copy to destination') }}</button>
        </section>
      </div>
    </template>
  </section>
  <ConfirmDialog />
</template>
