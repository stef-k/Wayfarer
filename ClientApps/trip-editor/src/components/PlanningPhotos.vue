<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { mountPhotoGallery } from '../../../../wwwroot/js/Trip/photos/gallery.js';

const props = defineProps<{
  kind: 'place' | 'region' | 'area' | 'trip-cover' | 'region-cover';
  target: string;
  /** Lifetime of the saved entity shown by the enclosing editor, never taken from the gallery. */
  instance?: string;
  coverUrl?: string;
  /** Keeps cover controls out of the initial draft recovery and save focus order. */
  disabled?: boolean;
}>();
const emit = defineEmits<{ 'update:coverUrl': [value: string] }>();
const host = ref<HTMLElement>();

/** Hosts the existing protected picker outside the structural form and never reinitializes the form draft. */
onMounted(() => {
  const app = document.querySelector<HTMLElement>('#trip-editor-app');
  const template = document.querySelector<HTMLTemplateElement>('#planning-photo-editor-template');
  const root = template?.content.firstElementChild?.cloneNode(true) as HTMLElement | undefined;
  if (!app?.dataset.tripId || !app.dataset.accountId || !root || !host.value) return;
  Object.assign(root.dataset, {
    trip: app.dataset.tripId, owner: app.dataset.accountId, photoKind: props.kind, photoTarget: props.target,
    instance: props.instance ?? ''
  });
  host.value.append(root);
  mountPhotoGallery(root, { read: () => props.coverUrl ?? '', write: (url: string) => emit('update:coverUrl', url) });
});
</script>

<template>
  <div ref="host" :inert="props.disabled" />
</template>
