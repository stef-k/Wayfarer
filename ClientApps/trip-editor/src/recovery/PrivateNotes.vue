<script setup lang="ts">
import { computed } from 'vue';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import type { DraftEntry } from './custody';
import type { StructureDraft } from './structureCustody';
import { privateNotes, type SelectionNote } from './privateNotes';

const props = defineProps<{ draft: StructureDraft | DraftEntry | SelectionNote }>();

/** Extract copyable text in an inert template. Never attach stored links or media to the page. */
const text = computed(() => {
  const html = privateNotes(props.draft);
  if (!html) return html;
  const template = document.createElement('template');
  template.innerHTML = html;
  template.content.querySelectorAll('script,style,svg,iframe,object').forEach(element => element.remove());
  template.content.querySelectorAll('br,p,li,div').forEach(element => element.after('\n'));
  return template.content.textContent?.trim() || undefined;
});
</script>

<template>
  <p v-if="text === ''">{{ message('Editor.DraftClearNotes', 'Your draft clears the Notes.') }}</p>
  <label v-else-if="text" class="d-block">{{ message('Editor.DraftNotesText', 'Text you wrote') }}
    <textarea readonly class="form-control" rows="3" :value="text"></textarea>
  </label>
  <p v-else-if="!('payload' in draft) && !('desired' in draft)">{{ message('Editor.ReviewPrivate', 'The draft includes earlier content. Check access before viewing it.') }}</p>
</template>
