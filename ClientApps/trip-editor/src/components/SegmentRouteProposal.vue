<script setup lang="ts">
import { message as localize, number } from '../../../../wwwroot/js/localization/messages.js';
import { computed, onUnmounted, ref, watch } from 'vue';
import { EditorMutationHttpError, ExternalRouteProposalError, generateExternalRouteProposal } from '../api/tripEditorApi';
import type { EditorSegment, ExternalRouteProposal, Guid } from '../types';
import { editorErrorText } from './editorFeedbackText';
import { createSegmentRouteProposalStore } from './segmentRouteProposalState';

const props = defineProps<{
  antiforgeryToken: string;
  isSaving: boolean;
  manualDurationOverride: boolean;
  draftMode: string;
  draftTransportProfileId: Guid | null;
  draftContextKey: string;
  /** Pinned original from the active draft, never refreshed from parent Segment props. */
  originalRouteToken: string | null;
  segment: EditorSegment;
  tripId: Guid;
}>();

const emit = defineEmits<{
  generatingChanged: [generating: boolean];
  previewChanged: [proposal: ExternalRouteProposal | null];
}>();

const proposalStore = createSegmentRouteProposalStore();
const states = proposalStore.states;
const selectedProviderMode = ref('');
const proposalContextKey = computed(() => `${props.draftTransportProfileId ?? ''}:${props.draftMode}:${selectedProviderMode.value}`);
const state = computed(() => states[props.segment.id] ??= proposalStore.get(props.segment.id, proposalContextKey.value));
const capability = computed(() => props.segment.externalRouting ?? null);
const profileChanged = computed(() => props.draftMode !== props.segment.mode);

watch(() => props.segment.id, (segmentId, previousId) => {
  if (previousId) {
    proposalStore.discard(previousId);
    selectedProviderMode.value = '';
  }
  emit('previewChanged', proposalStore.get(segmentId, proposalContextKey.value).proposal);
}, { immediate: true });
watch(() => state.value.generating, value => emit('generatingChanged', value), { flush: 'sync' });
watch(() => props.draftContextKey, (value, previous) => {
  if (value === previous) return;
  const hadProposal = state.value.proposal !== null;
  proposalStore.invalidate(props.segment.id, 'draft-context-changed');
  if (hadProposal && !props.isSaving) state.value.error = localize('Editor.ProposalContextChanged', "Route context changed. The proposal was discarded; your draft route is unchanged.");
  emit('previewChanged', null);
  emit('generatingChanged', false);
}, { flush: 'sync' });
watch(proposalContextKey, profileKey => {
  const hadProposal = state.value.proposal !== null;
  if (!proposalStore.invalidateProfile(props.segment.id, profileKey)) return;
  if (hadProposal) state.value.error = localize('Editor.ProposalModeChanged', "Directions mode changed. Generate a new proposal to use this mode.");
  emit('previewChanged', null);
  emit('generatingChanged', false);
});

/** Starts only an explicit user-authorized provider request for this Segment. */
async function generate(): Promise<void> {
  if (!capability.value?.available || !selectedProviderMode.value || profileChanged.value || state.value.generating || props.isSaving) return;
  state.value.controller?.abort();
  const controller = new AbortController();
  const segmentId = props.segment.id;
  const requestId = proposalStore.begin(segmentId, proposalContextKey.value, controller);
  emit('previewChanged', null);
  try {
    const proposal = await generateExternalRouteProposal(
      props.tripId, segmentId, props.antiforgeryToken, props.originalRouteToken,
      selectedProviderMode.value, controller.signal);
    if (proposalStore.complete(segmentId, requestId, proposal)) emit('previewChanged', proposal);
  } catch (error) {
    const message = controller.signal.aborted
      ? localize('Editor.ProposalCancelled', "Route generation cancelled. The draft is unchanged.")
      : boundedMessage(error);
    proposalStore.fail(segmentId, requestId, message);
  }
}

/** Discards this Segment's proposal without changing its draft. */
function discard(): void {
  proposalStore.discard(props.segment.id);
  emit('previewChanged', null);
  selectedProviderMode.value = '';
}

function boundedMessage(error: unknown): string {
  // Session rejection must not invite provider retries or discard the current route draft.
  if (error instanceof EditorMutationHttpError && error.status === 401) return editorErrorText(error, localize('Editor.ProposalGenerationUnavailable', 'Route generation is unavailable. The draft is unchanged.'));
  if (!(error instanceof ExternalRouteProposalError)) return localize('Editor.ProposalGenerationUnavailable', "Route generation is unavailable. The draft is unchanged.");
  if (error.code === 'provider-mode-required' || error.code === 'unsupported-provider-mode') return localize('Editor.ProposalChooseMode', "Choose a supported Directions mode and generate again.");
  if (error.code === 'segment-anchors-invalid') return localize('Editor.ProposalCheckAnchors', "Check that every route stop has coordinates and the Segment has at most 50 stops.");
  if (error.code === 'segment-not-found') return localize('Editor.ProposalSegmentGone', "This Segment is no longer available. Reload the Trip.");
  if (error.code === 'no-provider-selected') return localize('Editor.ProposalSelectProvider', "Select a verified directions provider in your provider settings.");
  if (error.code === 'unauthorized' || error.code === 'verification-required' || error.code === 'personal-credential-unavailable') return localize('Editor.ProposalVerifyProvider', "Check directions authorization and verify your credential in provider settings.");
  if (['segment-aggregate-stale', 'segment-route-stale', 'route-proposal-context-stale'].includes(error.code))
    return localize('Editor.ProposalReloadRoute', 'Saved route details changed. Keep your draft and reload the current saved Segment before generating again.');
  if (error.code === 'routing-timeout')
    return localize('Editor.ProposalTimeout', 'Route generation timed out. Your draft is unchanged. Try again later.');
  if (error.code === 'request-cancelled')
    return localize('Editor.ProposalCancelled', 'Route generation cancelled. The draft is unchanged.');
  if (error.code === 'route-proposal-request-invalid')
    return localize('Editor.ProposalReloadRequest', 'This route request is unsupported. Keep your draft and reload the editor before trying again.');
  if (error.code.includes('unavailable') || error.code.includes('configuration')) return localize('Editor.ProposalRetryLater', "Route suggestions are temporarily unavailable.");
  if (error.code.includes('stale') || error.code.includes('expired')) return localize('Editor.ProposalGenerateAgain', "This proposal is stale or expired. Generate it again.");
  if (error.code.includes('rate') || error.code.includes('budget')) return localize('Editor.ProposalRequestLimit', 'The routing request limit was reached. Try again later.');
  return localize('Editor.ProposalUnsafeRoute', 'The routing provider could not produce a safe route. The draft is unchanged.');
}

onUnmounted(() => {
  proposalStore.dispose();
  emit('previewChanged', null);
  emit('generatingChanged', false);
});
</script>

<template>
  <section v-if="capability?.available" class="border rounded p-2 mt-3" aria-labelledby="external-route-heading">
    <h3 id="external-route-heading" class="fs-6">{{ localize("Editor.ExternalRoutedPath", "External routed path") }}</h3>
    <p class="small mb-1"><strong>{{ capability.providerDisplayName }}</strong></p>
    <p v-if="capability.disclosure" class="small mb-1">{{ capability.disclosure === 'Route coordinates are sent to Geoapify.'
      ? localize('Editor.ProposalGeoapifyDisclosure', 'Route coordinates are sent to Geoapify.')
      : localize('Editor.ProposalDisclosure', 'Route coordinates are sent to {0}.', capability.providerDisplayName) }}</p>
    <p v-if="capability.attribution?.includes('Powered by Geoapify')" class="small text-muted mb-2">
      <a href="https://www.geoapify.com/" rel="follow">Powered by Geoapify</a> ·
      <a href="https://www.openstreetmap.org/copyright">© OpenStreetMap contributors</a>
    </p>
    <p v-else-if="capability.attribution" class="small text-muted mb-2">{{ capability.attribution }}</p>
    <p v-if="profileChanged" class="small text-warning">{{ localize("Editor.SaveTheTransportProfileChangeBeforeGenerating", "Save the transport-profile change before generating a new proposal.") }}</p>
    <label :for="`provider-mode-${segment.id}`" class="form-label small">{{ localize("Editor.DirectionsMode", "Directions mode") }}</label>
    <select :id="`provider-mode-${segment.id}`" v-model="selectedProviderMode" :disabled="isSaving" class="form-select form-select-sm mb-2">
      <option value="">{{ localize("Editor.ChooseAMode", "Choose a mode") }}</option>
      <option v-for="mode in capability.modes" :key="mode.key" :value="mode.key">{{ mode.label }}</option>
    </select>
    <p class="small text-muted">{{ localize("Editor.UsedOnlyToCalculateThisRouteThe", "Used only to calculate this route. The Segment's transport profile stays unchanged.") }}</p>
    <button v-if="!state.proposal" type="button" class="btn btn-outline-info btn-sm" :disabled="isSaving || state.generating || profileChanged || !selectedProviderMode" @click="generate">
      {{ state.generating ? localize('Editor.ProposalGenerating', 'Generating…') : localize('Editor.ProposalGenerate', 'Generate routed path') }}
    </button>
    <button v-if="state.generating" type="button" class="btn btn-outline-secondary btn-sm ms-2" @click="discard">{{ localize("Editor.CancelGeneration", "Cancel generation") }}</button>
    <div v-if="state.proposal" role="status" class="mt-2">
      <p class="small mb-2">{{ localize("Editor.ReviewTheProposedRouteAndEstimatesSave", "Review the proposed route and estimates. Save Segment uses this proposal and saves your other Segment changes. Discard proposal keeps your previous route.") }}</p>
      <!-- Estimates stay separate from the ordinary fields until canonical Save succeeds. -->
      <dl class="small mb-2 proposal-estimates">
        <!-- Round only displayed estimates; proposal values retain their original precision. -->
        <dt>{{ localize("Editor.ProposedDistance", "Proposed distance") }}</dt>
        <dd><strong>{{ state.proposal.distanceMetres == null ? localize('Editor.EstimateUnavailable', 'Unavailable') : localize('Editor.EstimateDistance', '{0} km', number(state.proposal.distanceMetres / 1000, { maximumFractionDigits: 2 })) }}</strong></dd>
        <dt>{{ localize("Editor.EstimatedTravelTime", "Estimated travel time") }}</dt>
        <dd><strong>{{ state.proposal.durationSeconds == null ? localize('Editor.EstimateUnavailable', 'Unavailable') : localize('Editor.ProposalDurationEstimate', '{0} minutes', number(state.proposal.durationSeconds / 60, { maximumFractionDigits: 2 })) }}</strong></dd>
      </dl>
      <p v-if="state.proposal.durationSeconds == null" class="small">{{ manualDurationOverride
        ? localize('Editor.ProposalKeepsManualWithoutAutomatic', 'Save keeps your current Manual duration. Automatic will be unavailable.')
        : localize('Editor.ProposalRemovesAutomatic', 'Save removes the current Automatic estimate. Automatic will be unavailable.') }}</p>
      <p v-else-if="manualDurationOverride" class="small">{{ localize("Editor.SaveKeepsYourManualDurationInsteadOf", "Save keeps your manual duration instead of the proposed duration estimate.") }}</p>
      <button type="button" class="btn btn-outline-secondary btn-sm ms-2" :disabled="isSaving" @click="discard">{{ localize("Editor.DiscardProposal", "Discard proposal") }}</button>
    </div>
    <p v-if="state.error" class="trip-editor-form-error mt-2 mb-0" role="alert" tabindex="-1">{{ state.error }}</p>
  </section>
</template>

<style scoped>
/* Labels and bold values identify estimates in both themes without color alone. */
.proposal-estimates strong { color: var(--bs-info-text-emphasis); }
</style>
