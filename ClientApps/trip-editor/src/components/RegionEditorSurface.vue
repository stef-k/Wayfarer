<script setup lang="ts">
import PlanningPhotos from "./PlanningPhotos.vue";
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import type { EditorSurfaceController, EditorTarget } from '../composables/useEditorSurface';
import type { EditorRegion } from '../types';
import EditorSurface from './EditorSurface.vue';
import RegionEditorForm from './RegionEditorForm.vue';
import type { RegionDraft } from './regionPlaceDrafts';

defineProps<{
  activeRegion: EditorRegion | null;
  controller: EditorSurfaceController;
  draft: RegionDraft;
  fieldErrors: (key: string) => string[];
  formId: string;
  /** Owner-selected visible Notes replacement; local echoes do not advance it. */
  notesAdoption: number;
  /** An explicit reset/session change retires the mounted Notes instance. */
  notesSession?: number;
  formSummaryErrors: string[];
  /** Localized cover refusal for the saved Region's save controls. */
  coverActionError?: string | null;
  isDirty: boolean;
  isSaving: boolean;
  statusText: string;
  target: EditorTarget;
}>();

defineEmits<{
  cancel: [];
  delete: [];
  reset: [];
  save: [];
  coverSaved: [url: string];
}>();
</script>

<template>
  <EditorSurface :controller="controller" :target="target" :status-text="statusText">
    <template #body>
      <RegionEditorForm
        :active-region="activeRegion"
        :draft="draft"
        :field-errors="fieldErrors"
        :form-id="formId"
        :notes-session="notesSession"
        :notes-adoption="notesAdoption"
        :form-summary-errors="formSummaryErrors"
        :is-saving="isSaving"
        @save="$emit('save')"
      />
      <PlanningPhotos v-if="activeRegion && !activeRegion.isShadow" :key="(activeRegion.photoInstanceId ?? activeRegion.id) + ':cover'"
        :target="activeRegion.id" :instance="activeRegion.photoInstanceId" kind="region-cover"
        :cover-url="draft.coverImageRawUrl" @update:cover-url="$emit('coverSaved', $event)" />
      <PlanningPhotos v-if="activeRegion && !activeRegion.isShadow" :key="activeRegion.photoInstanceId ?? activeRegion.id"
        :target="activeRegion.id" :instance="activeRegion.photoInstanceId" kind="region" />
    </template>

    <template #footer>
      <!-- Keep the corrective action readable in its own row beside the save controls. -->
      <div v-if="coverActionError" class="trip-editor-form-error w-100" role="alert">{{ coverActionError }}</div>
      <button v-if="activeRegion?.capabilities.canDelete" type="button" class="btn btn-outline-danger btn-sm me-auto" :disabled="isSaving" @click="$emit('delete')">
        {{ localize("Editor.Delete", "Delete") }}
      </button>
      <button type="button" class="btn btn-outline-light btn-sm" :disabled="isSaving" @click="$emit('cancel')">{{ localize("Shell.Cancel", "Cancel") }}</button>
      <button type="button" class="btn btn-outline-secondary btn-sm" :disabled="isSaving || !isDirty" @click="$emit('reset')">{{ localize("Editor.Reset", "Reset") }}</button>
      <button type="submit" :form="formId" class="btn btn-primary btn-sm" :disabled="isSaving">{{ localize("Editor.SaveRegion", "Save Region") }}</button>
    </template>
  </EditorSurface>
</template>
