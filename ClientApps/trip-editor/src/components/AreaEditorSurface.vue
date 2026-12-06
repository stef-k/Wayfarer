<script setup lang="ts">
import PlanningPhotos from "./PlanningPhotos.vue";
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import type { EditorSurfaceController, EditorTarget } from '../composables/useEditorSurface';
import type { EditorArea, EditorAreaDraft } from '../types';
import AreaEditorForm from './AreaEditorForm.vue';
import EditorSurface from './EditorSurface.vue';

defineProps<{
  activeArea: EditorArea | null;
  controller: EditorSurfaceController;
  draft: EditorAreaDraft;
  fieldErrors: (key: string) => string[];
  formId: string;
  /** Owner-selected visible Notes replacement; local echoes do not advance it. */
  notesAdoption: number;
  /** An explicit reset/session change retires the mounted Notes instance. */
  notesSession?: number;
  formSummaryErrors: string[];
  isDirty: boolean;
  isSaving: boolean;
  statusText: string;
  target: EditorTarget;
}>();

defineEmits<{
  cancel: [];
  delete: [];
  drawArea: [];
  reset: [];
  save: [];
}>();
</script>

<template>
  <EditorSurface :controller="controller" :target="target" :status-text="statusText">
    <template #body>
      <AreaEditorForm
        :draft="draft"
        :field-errors="fieldErrors"
        :form-id="formId"
        :notes-session="notesSession"
        :notes-adoption="notesAdoption"
        :form-summary-errors="formSummaryErrors"
        @save="$emit('save')"
      />
      <PlanningPhotos v-if="activeArea" :key="activeArea.photoInstanceId ?? activeArea.id"
        :target="activeArea.id" :instance="activeArea.photoInstanceId" kind="area" />
    </template>

    <template #footer>
      <button v-if="activeArea?.capabilities.canDelete" type="button" class="btn btn-outline-danger btn-sm me-auto" :disabled="isSaving" @click="$emit('delete')">
        {{ localize("Editor.Delete", "Delete") }}
      </button>
      <button type="button" class="btn btn-outline-light btn-sm" :disabled="isSaving" @click="$emit('drawArea')">{{ localize("Editor.DrawEditArea", "Draw/Edit Area") }}</button>
      <button type="button" class="btn btn-outline-light btn-sm" :disabled="isSaving" @click="$emit('cancel')">{{ localize("Shell.Cancel", "Cancel") }}</button>
      <button type="button" class="btn btn-outline-secondary btn-sm" :disabled="isSaving || !isDirty" @click="$emit('reset')">{{ localize("Editor.Reset", "Reset") }}</button>
      <button type="submit" :form="formId" class="btn btn-primary btn-sm" :disabled="isSaving">{{ localize("Editor.SaveArea", "Save Area") }}</button>
    </template>
  </EditorSurface>
</template>
