<script setup lang="ts">
import { computed } from 'vue';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { describePlanningTiming, planningFormText, planningPrecisionText, type PlanningEntry } from './planningTypes';
import type { AuthoredChange } from '../recovery/planningDraft';

const props = defineProps<{ changes?: AuthoredChange[] }>();
const kind = {
  window: message('Editor.PlanningWindow', 'Planning window'),
  presence: message('Editor.ActivityRequiringPresence', 'Activity requiring presence'),
  stay: message('Editor.StayBaseAvailability', 'Stay/base availability'),
  travel: message('Editor.Journey', 'Journey')
};

/** Only authored leaves can be shown without current source access. Never reconstruct inherited fields. */
function changeText({ field, value }: AuthoredChange): string {
  const part = field?.split('.').at(-1);
  if (value == null) return message('Editor.RemovedValue', 'Value removed');
  if (part === 'kind' && typeof value === 'string') return kind[value as keyof typeof kind];
  if (part === 'allocationMinutes') return message('Editor.MinutesAllocated', '{0} min', value);
  if (part === 'selectedOffsetSeconds') return message('Editor.OffsetSeconds', 'UTC offset in seconds {0}', value);
  if (part === 'precision') return planningPrecisionText(value as NonNullable<PlanningEntry['when']['value']>['precision']);
  if (part === 'state' && value === 'known') return message('Editor.KnownTime', 'Known time');
  if (part === 'form' || part === 'state') return planningFormText(value as PlanningEntry['when']['form']);
  return String(value);
}

/** A plain text projection stays selectable for private copying after a destination disappears. */
function line(change: AuthoredChange): string {
  if (change.action === 'clear') return message('Editor.ClearPlan', 'Remove all entries');
  if (change.action === 'reorder') return message('Editor.ReorderPlan', 'Entry order changed');
  const label = message('Editor.PlanningEntryDate', 'Date {0}', change.entry);
  if (change.action === 'remove') return [label, message('Editor.RemoveEntry', 'Remove entry')].join(' · ');
  if (change.action === 'add') {
    const item = change.value as PlanningEntry;
    return [label, item.label, item.when && describePlanningTiming(item.when), item.kind && kind[item.kind],
      item.allocationMinutes != null ? message('Editor.MinutesAllocated', '{0} min', item.allocationMinutes) : '']
      .filter(Boolean).join(' · ');
  }
  const bound = change.field?.startsWith('when.start') ? message('Editor.PlanningStart', 'Start')
    : change.field?.startsWith('when.end') ? message('Editor.PlanningEnd', 'End') : '';
  return [label, bound, changeText(change)].filter(Boolean).join(' · ');
}
const projection = computed(() => props.changes?.map(line).join('\n') ?? '');
</script>

<template>
  <!-- Read-only selection and copying use the same attributed payload. -->
  <p role="status">{{ message('Editor.PlanningRetainedDraft', 'Planning draft retained.') }}</p>
  <label v-if="projection" class="d-block">
    {{ message('Editor.PlanningAuthoredChanges', 'Your Planning changes') }}
    <textarea readonly class="form-control" :value="projection"></textarea>
  </label>
</template>
