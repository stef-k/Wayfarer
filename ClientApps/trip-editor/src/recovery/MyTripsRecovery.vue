<script setup lang="ts">
import PrivateNotes from './PrivateNotes.vue';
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
import { discardSelectionNote, retainedLinks, openAlternative, openSelection, slots, type Link } from './retainedWork';
import { isId } from './structureRoutes';

const props = defineProps<{ account: string; editorUrl: string }>();
const links = shallowRef<Link[]>([]);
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
    const views = await retainedLinks(account);
    if (!mounted || account !== props.account) return;
    links.value = views;
    for (const { trip } of views) {
      if (!rows.some(row => row.tripId === trip)) rows.push({ account, tripId: trip, generation: 0,
        fields: {}, review: [], attempts: [], outcomes: {} });
    }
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
onMounted(() => { void refresh(); });
onUnmounted(() => { mounted = false; });

/** Unsaved versions from a retained tab are opened only by a separate local gesture. */
async function restore(entry: Recovery, choice: Link | string): Promise<void> {
  const current = () => mounted && entries.value.includes(entry) && opened.value === entry.row.tripId;
  try {
    if (typeof choice === 'string') {
      await openAlternative(entry.row, choice, current);
      await refresh();
    } else {
      await openSelection(props.account, choice, current);
      if (current()) location.assign(choice.href);
    }
  } catch { error.value = custodyMessage('stale'); }
}
watch(() => props.account, () => {
  entries.value = [];
  links.value = [];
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

/** Private recovery stays available after Finish and permanent source or destination loss. */
async function discardChoice(entry: Recovery, link: Link, index: number): Promise<void> {
  try {
    await discardSelectionNote(props.account, link, index, () =>
      mounted && opened.value === entry.row.tripId && entries.value.includes(entry) && links.value.includes(link));
    await refresh();
  } catch { error.value = custodyMessage('stale'); }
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
      <div v-for="link in links.filter(item => item.trip === entry.row.tripId)" :key="link.parked ?? link.slot">
        <button v-if="link.parked" type="button" class="btn btn-link" @click="restore(entry, link)">
          {{ localize('Editor.OpenOtherDraft', 'Open a draft from another window') }}
        </button>
        <a v-else :href="link.href">{{ link.slot.startsWith('copy/') ? localize('Editor.CompositionCopyToExistingTrip', 'Copy to existing Trip')
          : localize('Editor.CompositionTripComparisonWorkspace', 'Trip comparison workspace') }}</a>
        <p v-if="link.uncertain" role="status">{{ localize('Editor.SelectionUncertain', 'An earlier save succeeded. Some choices may already be included. Inspect the destination before applying them again.') }}</p>
        <section v-for="(note, index) in link.notes" :key="link.generation + index" class="border-start ps-3 mb-2">
          <strong>{{ localize('Editor.ReceiptDraftNotes', 'Retained Notes draft') }} {{ index + 1 }}</strong>
          <PrivateNotes :draft="note" />
          <button type="button" class="btn btn-link btn-sm" @click="discardChoice(entry, link, index)">
            {{ localize('Editor.DiscardNotesOnly', 'Discard only this Notes draft') }}
          </button>
        </section>
      </div>
      <div v-for="item in entry.row.alternatives" :key="item.id">
        <p v-if="slots(entry.row, item)?.[item.key]">{{ localize('Editor.StoredOtherDraft', 'Another window saved a separate draft. Resolve this draft first to open it.') }}</p>
        <button v-else class="btn btn-link" type="button" @click="restore(entry, item.id)">
          {{ localize('Editor.OpenOtherDraft', 'Open a draft from another window') }}
        </button>
      </div>
      <p v-if="entry.row.fields.notesHtml" class="mb-1">
        {{ localize('Editor.ReceiptDraftNotes', 'Retained Notes draft') }}
      </p>
      <PrivateNotes v-if="!entry.current && entry.row.fields.notesHtml" :draft="entry.row.fields.notesHtml" />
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
