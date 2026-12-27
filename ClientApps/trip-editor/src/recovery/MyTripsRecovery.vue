<script setup lang="ts">
import { onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import { saveDraft, CustodyRefusal, heldFields, knownHistory, listCustody, type SettingsField } from './custody';
import { adoptMetadata } from './adoptMetadata';
import { receiptStatus, recoverMetadata, type Recovery } from './recoverMetadata';
import { custodyMessage } from './useMetadataCustody';
import ReceiptComparison from './ReceiptComparison.vue';
import StructureRecoveryPanel from './StructureRecoveryPanel.vue';
import PlanningRecoveryPanel from './PlanningRecoveryPanel.vue';
import { legacyRegionHoldKey } from './structureMutation';
import { isId } from './structureRoutes';

const props = defineProps<{ account: string; editorUrl: string }>();
const entries = shallowRef<Recovery[]>([]);
const busy = ref('');
const legacyTrips = ref<string[]>([]);
const error = ref('');
const opened = ref('');
/** Postponing destroys displayed owner comparisons but keeps private custody intact. */
function later(): void {
  entries.value = entries.value.map(item => ({ ...item, current: null }));
  opened.value = '';
}

const endpoint = (tripId: string): string => `/api/trips/${tripId}/editor`;
const editUrl = (tripId: string): string => props.editorUrl.replace('00000000-0000-0000-0000-000000000000', tripId);

let mounted = true;

/** Finds late reservations and history even when a Trip no longer has a card. */
async function refresh(): Promise<void> {
  const account = props.account;
  try {
    const rows = await listCustody(account);
    if (!mounted || account !== props.account) return;
    const displayed = new Map(entries.value.map(entry => [entry.row.tripId, entry]));
    entries.value = rows.map(row => {
      const prior = displayed.get(row.tripId);
      // The owner values are only a comparison for the generation that was checked.
      if (prior && prior.row.generation > row.generation) return prior;
      if (prior?.row.generation === row.generation && prior.row.attempts.length === row.attempts.length &&
          row.attempts.every((attempt, index) => attempt.permit.operationId === prior.row.attempts[index].permit.operationId) &&
          JSON.stringify(prior.row.review) === JSON.stringify(row.review)) return { ...prior, row };
      return { row, current: null, settled: prior?.settled };
    });
    const prefix = legacyRegionHoldKey(account, '');
    legacyTrips.value = Object.keys(localStorage).filter(key => key.startsWith(prefix)).map(key => key.slice(prefix.length))
      .filter(id => isId(id) && !entries.value.some(entry => entry.row.tripId === id));
  }
  catch { if (mounted && account === props.account) error.value = custodyMessage('storage'); }
}
onMounted(() => {
  void refresh();

});
onUnmounted(() => {
  mounted = false;

});
watch(() => props.account, () => {
  entries.value = [];
  busy.value = '';
  legacyTrips.value = [];
  void refresh();
}, { flush: 'sync' });

/** Fetches one historical attempt and current owner values without opening its graph. */
async function recover(tripId: string): Promise<void> {
  const account = props.account;
  busy.value = tripId;
  error.value = '';
  try {
    const result = await recoverMetadata(account, tripId, endpoint(tripId));
    if (!mounted || account !== props.account || opened.value !== tripId) return;
    entries.value = entries.value.map(entry =>
      entry.row.tripId === tripId && entry.row.generation <= result.row.generation ? result : entry);
    if (!result.current && (knownHistory(result.row).length || !heldFields(result.row).length && Object.keys(result.row.fields).length))
      error.value = custodyMessage('owner');
    else if (heldFields(result.row).length) error.value = custodyMessage('held');
  } catch { if (mounted && account === props.account) error.value = custodyMessage('storage'); }
  finally { if (account === props.account) busy.value = ''; }
}

/** Changes only the explicitly reviewed local base and preserves the saved draft generation on stale interactions. */
async function adopt(entry: Recovery, field: SettingsField): Promise<void> {
  const value = entry.row.fields[field];
  if (!value || !entry.current || !entries.value.includes(entry)) return;
  try {
    const row = await adoptMetadata(entry.row, entry.current, endpoint(entry.row.tripId), field,
      () => mounted && opened.value === entry.row.tripId && entries.value.includes(entry));
    entries.value = entries.value.map(prior => prior === entry ? { ...entry, row } : prior);
  } catch (failure) {
    error.value = custodyMessage(failure instanceof CustodyRefusal ? failure.reason : 'storage');
  }
}

/** Discard only the opened Notes generation, retaining immutable attempts and sibling input. */
async function discardNotes(entry: Recovery): Promise<void> {
  if (!entries.value.includes(entry) || opened.value !== entry.row.tripId) return;
  const { notesHtml, ...rest } = entry.row.fields;
  if (!notesHtml) return;
  try {
    await saveDraft(entry.row, rest, entry.current ?? undefined);
    await refresh();
  } catch { error.value = custodyMessage('stale'); }
}
</script>

<template>
  <section v-if="entries.length || legacyTrips.length || error" class="mb-3" aria-labelledby="trip-receipt-recovery-heading">
    <h3 id="trip-receipt-recovery-heading">{{ localize('Editor.ReceiptMyTrips', 'Recover Trip saves and drafts') }}</h3>
    <p v-if="error" role="status">{{ error }}</p>
    <article v-for="entry in entries" :key="entry.row.tripId" class="border rounded p-2 mb-2">
      <div class="d-flex flex-wrap gap-2 align-items-center">
        <strong>{{ entry.current?.name ?? localize('Editor.SavedChanges', 'Check your saved Trip changes before saving.') }}</strong>
        <button v-if="opened !== entry.row.tripId" class="btn btn-outline-primary btn-sm" type="button"
          @click="opened = entry.row.tripId; recover(entry.row.tripId)">{{ localize('Editor.ReviewChanges', 'Review changes') }}</button>
        <button v-else type="button" class="btn btn-link btn-sm" @click="later">{{ localize('Editor.Later', 'Later') }}</button>
      </div>
      <template v-if="opened === entry.row.tripId">
      <p v-if="entry.row.fields.notesHtml" class="mb-1">
        {{ localize('Editor.ReceiptDraftNotes', 'Retained Notes draft') }}
      </p>
      <button v-if="entry.row.fields.notesHtml" class="btn btn-link btn-sm" type="button" :disabled="!!busy"
        @click="discardNotes(entry)">{{ localize('Editor.DiscardNotesOnly', 'Discard only this Notes draft') }}</button>
      <p v-if="entry.row.fields.tags">{{ localize('Editor.Tags', 'Tags') }} · {{ entry.row.fields.tags.desired.tags?.join(', ') }}</p>
      <p v-if="entry.row.fields.shareProgressEnabled">
        {{ localize('Editor.ShareProgress', 'Share progress') }} ·
        {{ entry.row.fields.shareProgressEnabled.desired.shareProgressEnabled ? localize('Editor.Enabled', 'Enabled') : localize('Editor.Disabled', 'Disabled') }}
      </p>
      <p v-for="state in new Set([...entry.settled ?? [], ...knownHistory(entry.row)])" :key="state" role="status">{{ receiptStatus(state) }}</p>
      <ReceiptComparison v-if="entry.current" :current="entry.current" :drafts="entry.row.fields" :fields="entry.row.review"
        :disabled="!!busy" @adopt="field => adopt(entry, field)" />
      <StructureRecoveryPanel :account="account" :trip-id="entry.row.tripId" :endpoint="endpoint(entry.row.tripId)" standalone />
      <PlanningRecoveryPanel :account="account" :trip-id="entry.row.tripId" :endpoint="endpoint(entry.row.tripId)" standalone />
      <button v-if="entry.row.attempts.length || Object.keys(entry.row.fields).length" class="btn btn-outline-secondary btn-sm me-2" type="button" :disabled="!!busy" @click="recover(entry.row.tripId)">
        {{ localize('Editor.ReceiptRecover', 'Recover Trip save') }}
      </button>
      <a v-if="entry.current" :href="editUrl(entry.row.tripId)">{{ localize('Editor.EditTrip', 'Edit Trip') }}</a>
      </template>
    </article>
    <StructureRecoveryPanel v-for="tripId in legacyTrips" :key="tripId" :account="account" :trip-id="tripId" :endpoint="endpoint(tripId)" standalone />
  </section>
</template>
