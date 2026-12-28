<script setup lang="ts">
import { placeNotesPreviewHtml } from '../displayHelpers';
import { computed } from 'vue';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { replaced, validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import type { EditorTripState } from '../types';
import { targetRow, type StructureDraft } from './structureCustody';
import { destinationLabel } from './destinationLabel';
import { approved, proposedFields, relatedSegments, requiresProposal } from './structureReview';

const props = defineProps<{ graph: EditorTripState; draft: StructureDraft; blocked: boolean }>();
defineEmits<{ review: [save: boolean] }>();
const target = computed(() => props.draft.route.target);
const entity = computed(() => targetRow(props.graph, target.value.type, target.value.id));
const labels: Record<string, string> = {
  fromPlaceId: message('Editor.FromPlace', 'From'), toPlaceId: message('Editor.ToPlace', 'To'),
  waypointPlaceIds: message('Editor.ReviewVia', 'Via'), estimatedDistanceKm: message('Editor.EstimatedDistanceKm', 'Estimated distance (km)'),
  notesHtml: message('Shell.Notes', 'Notes'), name: message('Editor.Name', 'Name'),
  title: message('Editor.CompositionSegmentTitle', 'Segment title'), center: message('Editor.ReceiptMapCenter', 'Map center'),
  coverImage: message('Editor.CoverImageURL', 'Cover Image URL'), address: message('Editor.Address', 'Address'),
  iconName: message('Editor.Icon', 'Icon'), markerColor: message('Editor.MarkerColor', 'Marker color'),
  regionId: message('Editor.Region', 'Region'), location: message('Editor.ReviewCoordinates', 'Coordinates'),
  reverseGeocode: message('Editor.ReviewGeocode', 'Look up the address'), fillHex: message('Editor.CompositionAreaFill', 'Area fill'),
  geometry: message('Editor.Geometry', 'Geometry'), mode: message('Editor.TransportMode', 'Transport mode'),
  route: message('Editor.Route', 'Route'), duration: message('Editor.EstimatedDurationMinutes', 'Estimated duration in minutes')
};

/** Resolve dependency names and selected values without exposing a retained token. */
function display(field: string, value: unknown): string {
  if (value === 'resetAutomatic' && field === 'duration') return message('Editor.UseAutomaticEstimate', 'Use automatic estimate');
  if (['fromPlaceId', 'toPlaceId', 'waypointPlaceIds'].includes(field) && typeof value === 'string')
    return destinationLabel(props.graph, { type: 'place', id: value });
  if (field === 'regionId' && typeof value === 'string') return props.graph.regionsById[value]?.name ?? '—';
  if (field === 'notesHtml' && typeof value === 'string') {
    const template = document.createElement('template');
    template.innerHTML = value;
    return template.content.textContent || message('Editor.ReceiptEmpty', 'Empty');
  }
  if (typeof value === 'boolean') return value ? message('Editor.Enabled', 'Enabled') : message('Editor.Disabled', 'Disabled');
  if (Array.isArray(value)) return value.map(item => display(field, item)).join(' · ');
  if (value && typeof value === 'object') {
    if ('coordinates' in value) return display(field, value.coordinates);
    if ('latitude' in value && 'longitude' in value) return [value.latitude, value.longitude].join(', ');
    if ('rawUrl' in value) return String(value.rawUrl);
    return '—';
  }
  return value == null ? message('Editor.ReceiptNull', 'Not set') : String(value);
}

/** Only a qualified owner comparison may show rich content through the existing sanitizer. */
function preview(key: string, value: unknown): string {
  return key === 'notesHtml' && typeof value === 'string' ? placeNotesPreviewHtml(value, Number.MAX_SAFE_INTEGER) : '';
}

const fields = computed(() => {
  const values = { ...entity.value, ...entity.value?.originalValues } as Record<string, unknown>;
  if (entity.value && 'geometry' in entity.value) values.geometry = entity.value.geometry;
  values.duration = values.estimatedDurationMinutes;
  return Object.entries(proposedFields(props.draft)).map(([key, proposed]) =>
    ({ key, label: labels[key], saved: preview(key, values[key]), proposed: preview(key, proposed), before: display(key, values[key]), after: display(key, proposed) }));
});
</script>

<template>
  <div v-if="entity && validBase(graph.replacementBase)" class="text-break">
    <strong>{{ destinationLabel(graph, target) }}</strong>
    <p v-if="replaced(draft.replacementBase, graph.replacementBase)" role="status">
      {{ message('Editor.ReplacedTrip', 'This Trip was replaced. Review the current destination before saving.') }}
    </p>
    <section v-for="field in fields" :key="field.key" class="my-2">
      <strong>{{ field.label }}</strong>
      <div>{{ message('Editor.CurrentValues', 'Currently saved') }}
        <div v-if="field.saved" class="overflow-auto" v-html="field.saved"></div>
        <span v-else> · {{ field.before }}</span>
      </div>
      <div>{{ message('Editor.AfterSaving', 'After saving') }}
        <div v-if="field.proposed" class="overflow-auto" v-html="field.proposed"></div>
        <span v-else> · {{ field.after }}</span>
      </div>
    </section>
    <p v-if="draft.route.kind === 'place-save'">{{ message('Editor.ReviewRouteEffects', 'A change of location can affect saved routes and clear location details.') }}</p>
    <ul v-if="draft.route.kind === 'place-save'">
      <li v-for="segment in relatedSegments(graph, draft)" :key="segment.id">
        {{ segment.title }} · {{ display('fromPlaceId', segment.fromPlaceId) }} → {{ display('toPlaceId', segment.toPlaceId) }}
      </li>
    </ul>
    <p v-if="requiresProposal(draft)" role="status">
      {{ message('Editor.PrepareRouteAgain', 'This route preview needs to be renewed in the Segment editor. Keep your Notes here until you have copied them.') }}
    </p>
    <button v-else-if="!approved(graph, draft)" type="button" class="btn btn-outline-primary btn-sm me-1" :disabled="blocked" @click="$emit('review', false)">
      {{ message('Editor.UseComparison', 'Use this comparison') }}
    </button>
    <button v-else type="button" class="btn btn-primary btn-sm me-1" :disabled="blocked" @click="$emit('review', true)">
      {{ message('Editor.ReviewSave', 'Save') }}
    </button>
  </div>
  <p v-else-if="entity">{{ message('Editor.LifecycleUpgradeRequired', 'Protected Trip saves are unavailable on this deployment. Reload after the upgrade completes.') }}</p>
  <p v-else>{{ message('Editor.ReviewUnavailable', 'No current destination is available. Your draft is kept in this browser.') }}</p>
</template>
