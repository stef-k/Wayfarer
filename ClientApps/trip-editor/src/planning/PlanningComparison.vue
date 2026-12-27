<script setup lang="ts">
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { describePlanningTiming, type PlanningEntry } from './planningTypes';

defineProps<{ destination: string; current: PlanningEntry[]; proposed: PlanningEntry[] }>();
const kind = {
  window: message('Editor.PlanningWindow', 'Planning window'),
  presence: message('Editor.ActivityRequiringPresence', 'Activity requiring presence'),
  stay: message('Editor.StayBaseAvailability', 'Stay/base availability'),
  travel: message('Editor.Journey', 'Journey')
};

/** Include explicit offset choices when the same wall time occurs twice. */
function timing(entry: PlanningEntry): string {
  const { when } = entry;
  const offsets = [when.value, when.start?.value, when.end?.value].flatMap(value => {
    const seconds = value?.selectedOffsetSeconds;
    if (seconds == null) return [];
    const minutes = Math.abs(seconds) / 60;
    return ['UTC' + (seconds < 0 ? '−' : '+') + Math.floor(minutes / 60) + ':' + String(minutes % 60).padStart(2, '0')];
  });
  return [describePlanningTiming(when), ...offsets].join(' · ');
}
</script>

<template>
  <div class="text-break" data-planning-comparison>
    <strong>{{ destination }}</strong>
    <section v-for="(entries, side) in [current, proposed]" :key="side" class="my-2">
      <strong>{{ side ? message('Editor.AfterSaving', 'After saving') : message('Editor.CurrentValues', 'Currently saved') }}</strong>
      <p v-if="!entries.length">{{ message('Editor.EmptyPlanning', 'No planned entries') }}</p>
      <ol>
        <li v-for="entry in entries" :key="entry.id">
          <span v-if="entry.label">{{ entry.label }} · </span>
          <span v-if="entry.kind">{{ kind[entry.kind] }} · </span>
          {{ timing(entry) }}
          <span v-if="entry.allocationMinutes != null"> · {{ message('Editor.MinutesAllocated', '{0} min', entry.allocationMinutes) }}</span>
          <strong v-if="!side && !proposed.some(item => item.id === entry.id)" class="d-block text-danger">
            {{ message('Editor.RemovePlanning', 'Saving will remove this entry.') }}
          </strong>
          <strong v-if="side && !current.some(item => item.id === entry.id)">{{ message('Editor.AddPlanning', 'New entry') }}</strong>
        </li>
      </ol>
    </section>
  </div>
</template>
