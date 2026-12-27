<script setup lang="ts">
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import type { EditorTripMetadata } from '../types';
import { placeNotesPreviewHtml } from '../displayHelpers';
import { computed } from 'vue';
import { replaced, validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { toMetadataDraft, type MetadataDraft } from '../components/metadataDraft';
import { type DraftEntries, type SettingsField } from './custody';

const props = defineProps<{ drafts: DraftEntries; current: EditorTripMetadata; fields: SettingsField[]; disabled?: boolean }>();
defineEmits<{ adopt: [field: SettingsField] }>();

/** Localizes labels for fields that may require explicit comparison-base adoption. */
const label = (field: SettingsField): string => {
  switch (field) {
    case 'name': return localize('Editor.Name', 'Name');
    case 'notesHtml': return localize('Shell.Notes', 'Notes');
    case 'coverImage': return localize('Editor.CoverImageURL', 'Cover Image URL');
    case 'center': return localize('Editor.ReceiptMapCenter', 'Map center');
    case 'zoom': return localize('Editor.Zoom', 'Zoom');
    case 'isPublic': return localize('Editor.PublicTrip', 'Public trip');
    case 'contributionPolicy': return localize('Editor.PublicationPolicy', 'Publication policy');
    case 'credits': return localize('Editor.SourcesCredits', 'Sources & credits');
    case 'tags': return localize('Editor.Tags', 'Tags');
    case 'shareProgressEnabled': return localize('Editor.ShareProgress', 'Share progress');
  }
};

const settings = (key: string) => !['tags', 'shareProgressEnabled'].includes(key);
const group = computed(() => props.drafts.notesHtml ? (Object.keys(props.drafts) as SettingsField[]).filter(settings) : []);
const review = computed(() => props.fields.find(field => group.value.includes(field)));

/** Present human-readable owner values and proposed values without injecting untrusted rich text. */
function display(field: SettingsField, input: Partial<MetadataDraft>): string {
  const value = field === 'center' ? [input.centerLatitude, input.centerLongitude].join(', ')
    : field === 'coverImage' ? input.coverImageRawUrl : input[field];
  if (value == null) return localize('Editor.ReceiptNull', 'Not set');
  const empty = localize('Editor.ReceiptEmpty', 'Empty');
  if (field === 'notesHtml') {
    const template = document.createElement('template');
    template.innerHTML = String(value);
    return template.content.textContent || empty;
  }
  if (typeof value === 'boolean') return value ? localize('Editor.Enabled', 'Enabled') : localize('Editor.Disabled', 'Disabled');
  if (Array.isArray(value)) return value.map(item => typeof item === 'string' ? item :
    Object.values(item).filter(Boolean).join(' · ')).join('\n') || empty;
  return String(value) || empty;
}

const owner = computed(() => ({ ...toMetadataDraft(props.current), tags: props.current.tags?.map(tag => tag.name) }));
</script>

<template>
  <section v-if="fields.length || group.length" role="status" class="trip-editor-form-warning">
    <strong>{{ current.name }}</strong>
    <p v-if="group.length && !validBase(current.replacementBase)">
      {{ localize('Editor.LifecycleUpgradeRequired', 'Protected Trip saves are unavailable on this deployment. Reload after the upgrade completes.') }}
    </p>
    <p v-if="replaced(drafts.notesHtml?.replacementBase, current.replacementBase)">
      {{ localize('Editor.ReplacedTrip', 'This Trip was replaced. Review the current destination before saving.') }}
    </p>
    <div v-for="field in new Set([...group, ...fields])" :key="field">
      <strong>{{ localize('Editor.ReceiptCurrent', 'Current {0}', label(field)) }}</strong>
      <div v-if="field === 'notesHtml' && owner.notesHtml" class="text-break overflow-auto"
        v-html="placeNotesPreviewHtml(owner.notesHtml, Number.MAX_SAFE_INTEGER)"></div>
      <pre v-else class="text-wrap text-break">{{ display(field, owner) }}</pre>
      <strong>{{ localize('Editor.AfterSaving', 'After saving') }}</strong>
      <div v-if="field === 'notesHtml' && drafts.notesHtml?.desired.notesHtml" class="text-break overflow-auto"
        v-html="placeNotesPreviewHtml(drafts.notesHtml.desired.notesHtml, Number.MAX_SAFE_INTEGER)"></div>
      <pre v-else class="text-wrap text-break">{{ display(field, drafts[field]?.desired ?? {}) }}</pre>
      <button v-if="!group.includes(field)" type="button" class="btn btn-outline-secondary btn-sm"
        :disabled="disabled" @click="$emit('adopt', field)">
        {{ localize('Editor.ReceiptAdopt', 'Use current {0} as comparison base', label(field)) }}
      </button>
    </div>
    <button v-if="review" type="button" class="btn btn-outline-secondary btn-sm"
      :disabled="disabled || !validBase(current.replacementBase)" @click="$emit('adopt', review)">
      {{ localize('Editor.UseComparison', 'Use this comparison') }}
    </button>
  </section>
</template>
