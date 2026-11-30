<script setup lang="ts">
import { computed } from 'vue';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import type { AuthoredChange } from '../recovery/planningDraft';

const props = defineProps<{ changes?: AuthoredChange[] }>();
const projection = computed(() => props.changes?.length ? JSON.stringify(props.changes, null, 2) : '');
</script>

<template>
  <!-- Read-only selection and copying use the same attributed payload. -->
  <p role="status">{{ message('Editor.PlanningRetainedDraft', 'Planning draft retained.') }}</p>
  <label v-if="projection" class="d-block">
    {{ message('Editor.PlanningAuthoredChanges', 'Your Planning changes') }}
    <textarea readonly class="form-control" :value="projection"></textarea>
  </label>
</template>
