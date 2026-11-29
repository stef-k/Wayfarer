<script setup lang="ts">
import { message as localize, plural } from '../../../../wwwroot/js/localization/messages.js';
import { computed, ref } from 'vue';
import type { EditorSegmentDraft, EditorTripState, Guid } from '../types';
import RichNotesEditor from './RichNotesEditor.vue';
import SegmentWaypointEditor from './SegmentWaypointEditor.vue';
import { fallbackRoute } from './segmentRouteMapWork';
import { segmentPlaceGroups, segmentPlaceHasLocation, segmentPlaceUnavailableLabel } from './segmentPlaceChoices';

const props = defineProps<{
  baselineDraft: EditorSegmentDraft;
  draft: EditorSegmentDraft;
  fieldErrors: (key: string) => string[];
  formId: string;
  /** Owner-selected visible Notes replacement; local echoes do not advance it. */
  notesAdoption: number;
  /** An explicit reset/session change retires the mounted Notes instance. */
  notesSession?: number;
  formSummaryErrors: string[];
  isDirty: boolean;
  isSaving: boolean;
  semanticEditsSafe: boolean;
  state: EditorTripState;
}>();

defineEmits<{
  clearError: [key: string];
  save: [];
  semanticEditsUnsafe: [];
}>();

const notesEditor = ref<{ focusEditor: () => void } | null>(null);

/** Delegates Reset focus to the shared native editing surface. */
function focusNotes(): void {
  notesEditor.value?.focusEditor();
}

defineExpose({ focusNotes });

/** New route authoring can qualify its own inputs. An unchanged route uses the owner original. */
const durationChangeAllowed = computed(() => {
  const { draft, baselineDraft } = props;
  if (draft.proposalHasTotal !== undefined) return draft.proposalHasTotal;
  if (draft.durationAvailable) return true;
  return Boolean(draft.mode) && (!draft.id || draft.mode !== baselineDraft.mode ||
    draft.fromPlaceId !== baselineDraft.fromPlaceId || draft.toPlaceId !== baselineDraft.toPlaceId ||
    JSON.stringify(draft.route) !== JSON.stringify(baselineDraft.route) ||
    JSON.stringify(draft.waypointRows) !== JSON.stringify(baselineDraft.waypointRows));
});

const placeGroups = computed(() => segmentPlaceGroups(props.state));
// Preserve the current inactive or legacy value as a disabled option; changing away removes it from the selectable list.
/** Retains the stored mode value when its profile is inactive. */
const transportModes = computed(() => {
  const active = props.state.options.transportModes;
  if (!props.draft.mode || active.some(mode => mode.value === props.draft.mode)) return active;
  return [{ value: props.draft.mode, label: localize('Editor.InactiveMode', '{0} (inactive)', props.draft.mode), speedKmh: null, inactive: true }, ...active];
});
/** Describes the current draft route without changing its saved or dirty state. */
const routeSummary = computed(() => {
  if (props.draft.route) {
    const count = props.draft.route.coordinates.length;
    return props.isDirty
      ? plural('Editor.UnsavedCustomRouteSummary', count, 'Unsaved route · {0} custom route point', 'Unsaved route · {0} custom route points')
      : plural('Editor.SavedCustomRouteSummary', count, 'Saved route · {0} custom route point', 'Saved route · {0} custom route points');
  }

  if (!fallbackRoute(props.draft, props.state)) return localize('Editor.NoRoute', 'No route');
  return props.isDirty
    ? localize('Editor.UnsavedOrderedAnchorFallback', 'Ordered anchor fallback available · unsaved')
    : localize('Editor.OrderedAnchorFallback', 'Ordered anchor fallback available');
});

/** Keeps a stale endpoint visible without silently changing the saved draft. */
function unavailableEndpoint(id: Guid | null): boolean {
  return Boolean(id && !placeGroups.value.some(group => group.places.some(place => place.id === id)));
}
</script>

<template>
  <form :id="formId" class="trip-editor-form" @submit.prevent="$emit('save')">
    <div v-if="formSummaryErrors.length > 0" class="trip-editor-form-error" role="alert">
      <p v-for="message in formSummaryErrors" :key="message">{{ message }}</p>
    </div>

    <label class="trip-editor-field">
      <span>{{ localize("Editor.SegmentTitleOptional", "Segment title (optional)") }}</span>
      <input v-model="draft.title" data-segment-field="title" maxlength="200" :placeholder="localize('Editor.UseDerivedJourneyLabel', 'Use derived journey label')" />
      <small v-for="message in fieldErrors('title')" :key="message">{{ message }}</small>
    </label>
    <label class="trip-editor-field">
      <span>{{ localize("Editor.FromPlace", "From place") }}</span>
      <select v-model="draft.fromPlaceId" data-segment-field="fromPlaceId" @change="$emit('clearError', 'fromPlaceId'); $emit('semanticEditsUnsafe')">
        <option :value="null">{{ localize("Editor.Unlinked", "Unlinked") }}</option>
        <option v-if="draft.fromPlaceId && unavailableEndpoint(draft.fromPlaceId)" :value="draft.fromPlaceId" disabled>{{ segmentPlaceUnavailableLabel(state, draft.fromPlaceId) }}</option>
        <optgroup v-for="group in placeGroups" :key="group.id" :label="group.label">
          <option v-for="place in group.places" :key="place.id" :value="place.id" :disabled="!segmentPlaceHasLocation(place)">{{ segmentPlaceHasLocation(place) ? place.name : segmentPlaceUnavailableLabel(state, place.id) }}</option>
        </optgroup>
      </select>
      <small v-for="message in fieldErrors('fromPlaceId')" :key="message">{{ message }}</small>
    </label>

    <SegmentWaypointEditor :baseline-draft="baselineDraft" :draft="draft" :field-errors="fieldErrors" :is-saving="isSaving" :semantic-edits-safe="semanticEditsSafe" :state="state" @clear-error="$emit('clearError', $event)" @semantic-edits-unsafe="$emit('semanticEditsUnsafe')" />

    <label class="trip-editor-field">
      <span>{{ localize("Editor.ToPlace", "To place") }}</span>
      <select v-model="draft.toPlaceId" data-segment-field="toPlaceId" @change="$emit('clearError', 'toPlaceId'); $emit('semanticEditsUnsafe')">
        <option :value="null">{{ localize("Editor.Unlinked", "Unlinked") }}</option>
        <option v-if="draft.toPlaceId && unavailableEndpoint(draft.toPlaceId)" :value="draft.toPlaceId" disabled>{{ segmentPlaceUnavailableLabel(state, draft.toPlaceId) }}</option>
        <optgroup v-for="group in placeGroups" :key="group.id" :label="group.label">
          <option v-for="place in group.places" :key="place.id" :value="place.id" :disabled="!segmentPlaceHasLocation(place)">{{ segmentPlaceHasLocation(place) ? place.name : segmentPlaceUnavailableLabel(state, place.id) }}</option>
        </optgroup>
      </select>
      <small v-for="message in fieldErrors('toPlaceId')" :key="message">{{ message }}</small>
    </label>

    <label class="trip-editor-field">
      <span>{{ localize("Editor.TransportMode", "Transport mode") }}</span>
      <select v-model="draft.mode" data-segment-field="mode">
        <option value="">{{ localize("Editor.Unset", "Unset") }}</option>
        <option v-for="mode in transportModes" :key="mode.value" :value="mode.value" :disabled="'inactive' in mode && mode.inactive">{{ mode.label }}</option>
      </select>
      <small v-for="message in fieldErrors('mode')" :key="message">{{ message }}</small>
    </label>

    <div class="trip-editor-field-grid">
      <label class="trip-editor-field">
        <span>{{ localize("Editor.EstimatedDistanceKm", "Estimated distance km") }}</span>
        <input :value="draft.estimatedDistanceKm" type="number" readonly aria-readonly="true" />
        <small v-for="message in fieldErrors('estimatedDistanceKm')" :key="message">{{ message }}</small>
      </label>

      <div class="trip-editor-field">
        <span>{{ localize("Editor.DurationEstimate", "Duration estimate") }}</span>
        <label><input v-model="draft.durationIntent" data-segment-field="durationIntent" type="radio" value="keep" /> {{ localize("Editor.KeepDuration", "Keep duration") }}</label>
        <label v-if="draft.id"><input v-model="draft.durationIntent" :disabled="!durationChangeAllowed" data-segment-field="durationIntent" type="radio" value="resetAutomatic" /> {{ localize("Editor.UseAutomaticEstimate", "Use automatic estimate") }}</label>
        <label><input v-model="draft.durationIntent" :disabled="!durationChangeAllowed" data-segment-field="durationIntent" type="radio" value="setManual" /> {{ localize("Editor.EnterManually", "Enter manually") }}</label>
        <small v-if="draft.durationSavedInputs === 'providerUnavailable' && draft.proposalHasTotal === undefined">{{ localize("Editor.OriginalProviderEstimateUnavailable", "The original Automatic estimate is unavailable. Generate and save a new provider route to restore it.") }}</small>
        <small v-if="draft.proposalHasTotal === false && draft.durationIntent !== 'keep'">{{ localize("Editor.ProposalRequiresKeepDuration", "Select Keep duration before saving this proposal.") }}</small>
        <small v-for="message in fieldErrors('estimatedDurationSource')" :key="message">{{ message }}</small>
      </div>

      <label class="trip-editor-field">
        <span>{{ localize("Editor.EstimatedDurationMinutes", "Estimated duration minutes") }}</span>
        <input v-if="draft.durationIntent === 'setManual'" v-model="draft.estimatedDurationMinutes" data-segment-field="estimatedDurationMinutes" type="number" min="0" step="any" />
        <input v-else :value="draft.estimatedDurationMinutes" type="number" disabled readonly aria-readonly="true" :placeholder="draft.estimatedDurationMinutes === '' ? localize('Editor.EstimateNeedsRouteSpeed', 'Unavailable until route and speed are available') : undefined" />
        <small v-for="message in fieldErrors('estimatedDurationMinutes')" :key="message">{{ message }}</small>
      </label>
    </div>

    <div data-segment-field="notesHtml" tabindex="-1">
      <RichNotesEditor :adoption-revision="notesAdoption" :key="notesSession" ref="notesEditor" :editor-id="`${formId}-notes`" v-model="draft.notesHtml" :label="localize('Shell.Notes', 'Notes')" :validation-messages="fieldErrors('notesHtml')" />
    </div>

    <div class="trip-editor-field" data-segment-field="route" tabindex="-1">
      <span>{{ localize("Editor.Route", "Route") }}</span>
      <p class="trip-editor-empty-state">{{ routeSummary }}</p>
      <small v-for="message in [...fieldErrors('route'), ...fieldErrors('route.coordinates')]" :key="message">{{ message }}</small>
    </div>
  </form>
</template>
