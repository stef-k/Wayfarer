<script setup lang="ts">
import PrivateNotes from './PrivateNotes.vue';
import NotesComparison from './NotesComparison.vue';
import { affected } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { available, reviewStructure } from './structureReview';
import { computed, inject, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { message, plural } from '../../../../wwwroot/js/localization/messages.js';
import { readCustody, type Custody } from './custody';
import { metadataWorkspaceError, receiptStatus } from './recoverMetadata';
import { discardStructure, emptyStructure, observeStructure, settleStructure, targetRow } from './structureCustody';
import { legacyRegionHold, legacyRegionHoldKey, regionOrderRefused, structureCustodyChanged, structureCustodyChannel, structureOwnerLost } from './structureMutation';
import { readStructureOwner, StructureOwnerUnavailable } from './structureOwner';
import { object } from './receiptStructureResults';
import { isId, planningContract, segmentContract } from './structureRoutes';
import type { EditorTripState } from '../types';
import type { Evidence, TerminalState } from './receiptApi';

const props = defineProps<{ account: string; tripId: string; endpoint: string; standalone?: boolean }>();
const workspaceError = inject(metadataWorkspaceError, null);
const row = shallowRef<Custody | null>(null);
const graph = shallowRef<EditorTripState | null>(null);
const legacy = ref<string | null>(null);
const error = ref('');
const busy = ref(false);
let mounted = true;
let visit = 0;
/** Invalidate all pending owner publications before hiding the current browser visit. */
function withdraw(): void {
  visit++;
  graph.value = null;
  busy.value = false;
}
let custodyChannel: BroadcastChannel | null = null;

const custody = computed(() => {
  const state = row.value?.structure ?? emptyStructure();
  return { ...state, attempts: state.attempts.filter(attempt => attempt.permit.contract !== planningContract) };
});
const histories = computed(() => Object.entries(custody.value.outcomes)
  .filter(([id]) => custody.value.attempts.some(attempt => attempt.permit.operationId === id) || graph.value !== null));
/** Drops stale display state immediately when the containing page changes owner or Trip. */
watch(() => [props.account, props.tripId, props.endpoint], () => {
  row.value = null;
  graph.value = null;
  legacy.value = null;
  error.value = '';
  void refresh();
}, { flush: 'sync' });

/** Reads only the old target identity for a read-only comparison; malformed holds remain visible. */
const legacySource = computed(() => {
  if (!legacy.value) return null;
  try {
    const value: unknown = JSON.parse(legacy.value);
    return object(value) && isId(value.sourceId) ? value.sourceId : null;
  } catch { return null; }
});

const drafts = computed(() => Object.entries(custody.value.drafts));
const visible = computed(() => !!error.value || legacy.value !== null || histories.value.length || drafts.value.length ||
  custody.value.attempts.length || custody.value.dependents.length || custody.value.earlierUnconfirmed?.length);

/** Refreshes browser records without contacting the server or changing generations. */
async function refresh(): Promise<void> {
  const { account, tripId, endpoint } = props;
  const ticket = visit;
  const current = (): boolean => mounted && visit === ticket && props.account === account && props.tripId === tripId && props.endpoint === endpoint;
  try {
    const hold = legacyRegionHold(account, tripId);
    const stored = await readCustody(account, tripId);
    if (!current()) return;
    legacy.value = hold;
    row.value = stored;
  } catch {
    if (!current()) return;
    error.value = message('Editor.ReceiptStorage', 'The draft could not be stored. Keep this page open and retry.');
  }
}

/** Clears the former private graph only after a qualified owner-scope denial. */
function hideOwner(): void {
  graph.value = null;
  if (workspaceError && !props.standalone)
    workspaceError.value = message('Editor.LoadUnauthorized', 'Your session ended or you no longer have access. Sign in again or return to My Trips.');
}

/** Publishes only operation IDs whose terminal refusal has already been settled in custody. */
function releaseRefusedRegionOrders(settled: Custody): void {
  if (!settled.structure) return;
  const { attempts, outcomes } = settled.structure;
  const pending = new Set(attempts.map(attempt => attempt.permit.operationId));
  for (const [id, evidence] of Object.entries(outcomes)) {
    if (evidence.kind === 'region-order' && evidence.state === 'terminalUnapplied' && !pending.has(id))
      window.dispatchEvent(new CustomEvent<string>(regionOrderRefused, { detail: id }));
  }
}

/** Fetches historical receipts and current owner state with GETs, then settles only compared generations. */
async function checkServer(): Promise<void> {
  if (busy.value) return;
  busy.value = true;
  error.value = '';
  const { account, tripId, endpoint } = props;
  const ticket = visit;
  const current = (): boolean => mounted && visit === ticket && props.account === account && props.tripId === tripId && props.endpoint === endpoint;
  try {
    graph.value = null;
    let before = await readCustody(account, tripId);
    before = await observeStructure(before, endpoint);
    if (!current()) return;
    row.value = before;
    const owner = await readStructureOwner(endpoint, account, tripId);
    const settled = await settleStructure(before, owner, current);
    if (!current()) return;
    row.value = settled;
    graph.value = owner;
    releaseRefusedRegionOrders(settled);
    if (custody.value.attempts.some(attempt => !custody.value.outcomes[attempt.permit.operationId]))
      error.value = message('Editor.ReceiptHeld', 'The earlier save is still unconfirmed. Keep your draft and check again.');
  } catch (failure) {
    if (!current()) return;
    if (failure instanceof StructureOwnerUnavailable) hideOwner();
    error.value = message('Editor.ReceiptOwnerUnavailable', 'Current Trip values are unavailable. Your draft and save history are retained.');
  } finally {
    busy.value = false;
  }
}

/** Adoption and dispatch have separate gestures and each qualifies its displayed evidence. */
async function act(key: string, save: boolean): Promise<void> {
  const before = graph.value;
  const ticket = visit;
  const current = () => mounted && visit === ticket && graph.value === before;
  const token = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input, #browser-antiforgery input')?.value;
  if (!row.value || !before || busy.value || !token) return;
  busy.value = true;
  try {
    await reviewStructure(row.value, key, before, props.endpoint, current, save, token, async routes =>
      routes !== undefined ? window.confirm(message('Editor.ReviewPlaceSaveDetail',
        'Review the current dependency base for {0}. {1} Changed coordinates clear retained enrichment; Address changes only when explicitly edited. Your authored values remain as submitted.',
        before.placesById[row.value!.structure!.drafts[key].route.target.id].name,
        plural('Editor.ReviewPlaceAffectedRoutes', routes, 'This save affects {0} route.', 'This save affects {0} routes.'))) :
      window.confirm(message('Editor.ReviewClearRoute', 'Saving will clear the current route. Continue?')));
    if (!current()) return;
    busy.value = false;
    await checkServer();
  } catch {
    if (!current()) return;
    busy.value = false;
    await checkServer();
    error.value = message('Editor.SavedChanges', 'Check your saved Trip changes before saving.');
  }
}

/** Retains the historical attempt and clears only the selected local draft generation. */
async function discard(key: string): Promise<void> {
  if (!row.value) return;
  try { row.value = await discardStructure(row.value, key); }
  catch { await refresh(); }
}

/** A local acknowledgement of an earlier proofless hold cannot authorize another deletion. */
function dismissLegacy(): void {
  if (!graph.value || legacyRegionHold(props.account, props.tripId) !== legacy.value) return;
  localStorage.removeItem(legacyRegionHoldKey(props.account, props.tripId));
  legacy.value = null;
  window.dispatchEvent(new Event('region-deletion-hold'));
}

const desired = (payload: object): unknown => {
  const value = payload as Record<string, unknown>;
  return value.changes ?? value.value ?? Object.fromEntries(Object.entries(value)
    .filter(([key]) => !['expected', 'confirmationToken', 'conditionToken', 'reviewed'].includes(key)));
};

const targetName = (type: string, id: string): string => {
  const target = graph.value && targetRow(graph.value, type, id);
  return target && ('name' in target ? target.name : target.title) || id;
};
const currentParent = (type: string, id: string): string | null => {
  const current = graph.value && targetRow(graph.value, type, id);
  return current && 'regionId' in current ? current.regionId : null;
};
const originalParent = (payload: object): string | null => {
  const original = (payload as { expected?: { regionId?: string; place?: { regionId?: string } } }).expected;
  return original?.regionId ?? original?.place?.regionId ?? null;
};

/** Describes a known saved creation whose generated row is unavailable in the owner graph. */
function historyStatus(id: string, evidence: Evidence & { state: TerminalState }): string {
  const attempt = custody.value.attempts.find(item => item.permit.operationId === id);
  if (attempt?.route.kind.endsWith('-create') && object(evidence.result) && typeof evidence.result.id === 'string' &&
      (!graph.value || !targetRow(graph.value, attempt.route.kind.slice(0, -7), evidence.result.id)))
    return message('Editor.StructureSavedUnavailable', 'Saved, current details unavailable.');
  return receiptStatus(evidence.state);
}

/** Names the current Segment from the independent owner read, including when history outlives the row. */
function currentSegmentStatus(evidence: Evidence): string | null {
  if (!graph.value || evidence.contract !== segmentContract || !object(evidence.result)) return null;
  const id = object(evidence.result.segment) ? evidence.result.segment.id : evidence.result.id;
  if (!isId(id)) return null;
  const current = graph.value.segmentsById[id];
  if (!current) return message('Editor.StructureTargetUnavailable', 'The original target is no longer available.');
  return current.title
    ? message('Editor.StructureCurrentSegment', 'Current Segment · {0}', current.title)
    : message('Editor.StructureCurrentUntitledSegment', 'The current Segment has no title.');
}

/** Lists only committed historical order vectors, independent of the current owner graph. */
function historicalOrders(result: Record<string, unknown>): { label: string; ids: string }[] {
  const output: { label: string; ids: string }[] = [];
  const record = (label: string, items: unknown) => {
    if (Array.isArray(items)) output.push({ label, ids: items.map(item => item.id).join(' → ') });
  };
  record(message('Editor.StructureRegionOrder', 'Saved Region order'), result.regionOrder);
  record(message('Editor.StructureSegmentOrder', 'Saved Segment order'), result.segmentOrder);
  for (const [label, single, plural] of [
    [message('Editor.StructurePlaceOrder', 'Saved Place order'), result.placeOrder, result.placeOrders],
    [message('Editor.StructureAreaOrder', 'Saved Area order'), result.areaOrder, result.areaOrders]
  ] as const) {
    for (const vector of [single, ...(Array.isArray(plural) ? plural : [])]) {
      if (object(vector)) record(`${label} (${vector.regionId})`, vector.items);
    }
  }
  return output;
}

onMounted(() => {
  void refresh();
  window.addEventListener(structureCustodyChanged, refresh);
  window.addEventListener('trip-recovery-withdraw', withdraw);
  window.addEventListener(structureOwnerLost, hideOwner);
  window.addEventListener('focus', refresh);
  if (typeof BroadcastChannel !== 'undefined') {
    custodyChannel = new BroadcastChannel(structureCustodyChannel);
    custodyChannel.onmessage = () => { void refresh(); };
  }
});
onUnmounted(() => {
  mounted = false;
  window.removeEventListener(structureCustodyChanged, refresh);
  window.removeEventListener('trip-recovery-withdraw', withdraw);
  window.removeEventListener(structureOwnerLost, hideOwner);
  window.removeEventListener('focus', refresh);
  custodyChannel?.close();
});
</script>

<template>
  <section v-if="visible" class="border rounded p-2 mb-2" aria-label="Trip save recovery" data-structure-recovery>
    <p v-if="error" role="status" class="mb-1">{{ error }}</p>
    <div v-for="[id, evidence] in histories" :key="id" class="mb-1">
      <p role="status" class="mb-0">
        {{ historyStatus(id, evidence) }}
        <span v-if="object(evidence.result) && typeof evidence.result.id === 'string'">{{ evidence.result.id }}</span>
        <span v-if="object(evidence.result) && object(evidence.result.segment)">{{ evidence.result.segment.id }}</span>
      </p>
      <p v-if="currentSegmentStatus(evidence)" class="mb-1" data-structure-current-segment>{{ currentSegmentStatus(evidence) }}</p>
      <details v-if="object(evidence.result) && historicalOrders(evidence.result).length" class="mb-1">
        <summary>{{ message('Editor.StructureSavedOrders', 'Orders at time of save') }}</summary>
        <dl class="mb-1">
          <template v-for="vector in historicalOrders(evidence.result)" :key="vector.label">
            <dt>{{ vector.label }}</dt>
            <dd class="text-break">{{ vector.ids || message('Editor.ReceiptEmpty', 'Empty') }}</dd>
          </template>
        </dl>
      </details>
    </div>
    <p v-if="custody.dependents.some(item => item.version === 5 && item.method === 'POST')" class="mb-1">
      {{ message('Editor.LifecycleUnconfirmed', 'The Trip save is unconfirmed. Use Save Recovery to check its outcome.') }}
    </p>
    <p v-if="custody.dependents.some(item => item.version !== 5)" class="mb-1">
      {{ message('Editor.StructureDependentHeld', 'An earlier Planning or Segment save is still unconfirmed.') }}
    </p>
    <p v-for="entry in custody.earlierUnconfirmed" :key="entry.id" class="mb-1">
      {{ message('Editor.EarlierTripDispatchUnknown', 'Earlier save outcome unknown. Review current values before submitting again.') }}
      <span class="text-break">{{ entry.method }} {{ entry.path }}</span>
    </p>
    <p v-if="legacy !== null" class="mb-1">
      {{ message('Editor.StructureLegacyHold', 'An earlier Region deletion has no recoverable receipt.') }}
      <span v-if="graph && legacySource" class="d-block">
        {{ graph.regionsById[legacySource]
          ? message('Editor.StructureCurrentRegion', 'Current Region') + ' · ' + graph.regionsById[legacySource].name
          : message('Editor.StructureTargetUnavailable', 'The original target is no longer available.') }}
        <span class="text-break">{{ legacySource }}</span>
      </span>
      <button v-if="graph" type="button" class="btn btn-sm btn-outline-secondary" @click="dismissLegacy">
        {{ message('Editor.StructureDismiss', 'Dismiss notice') }}
      </button>
    </p>
    <details v-for="[key, draft] in drafts" :key="key" class="mb-2">
      <summary>{{ message('Editor.StructureDraft', 'Retained draft') }} · {{ affected(draft.route.kind, draft.payload) ? message('Shell.Notes', 'Notes') : targetName(draft.route.target.type, draft.route.target.id) }}</summary>
      <template v-if="affected(draft.route.kind, draft.payload)">
        <PrivateNotes v-if="!graph || !targetRow(graph, draft.route.target.type, draft.route.target.id)" :draft="draft" />
        <NotesComparison v-if="graph && row" :graph="graph" :draft="draft" :blocked="busy || !available(row, draft)"
          @review="save => act(key, save)" />
        <p v-else>{{ message('Editor.ReviewCheck', 'Check the current Trip to review this draft.') }}</p>
      </template>
      <template v-else>
      <p v-if="graph && !draft.route.kind.endsWith('-create') && draft.route.target.type !== 'trip'
        && !targetRow(graph, draft.route.target.type, draft.route.target.id)" class="mb-1">
        {{ message('Editor.StructureTargetUnavailable', 'The original target is no longer available.') }}
      </p>
      <p v-if="originalParent(draft.payload) && currentParent(draft.route.target.type, draft.route.target.id)
        && originalParent(draft.payload) !== currentParent(draft.route.target.type, draft.route.target.id)" class="mb-1">
        {{ message('Editor.StructureParentChanged', 'Review the changed parent before saving.') }}
        {{ originalParent(draft.payload) }} → {{ currentParent(draft.route.target.type, draft.route.target.id) }}
      </p>
      <pre class="text-wrap text-break">{{ JSON.stringify(desired(draft.payload), null, 2) }}</pre>
      </template>
      <button type="button" class="btn btn-outline-secondary btn-sm" :disabled="busy" @click="discard(key)">
        {{ message('Editor.StructureDiscard', 'Discard local draft') }}
      </button>
    </details>
    <button type="button" class="btn btn-outline-secondary btn-sm" :disabled="busy" @click="checkServer">
      {{ message('Editor.StructureCheckServer', 'Check server') }}
    </button>
  </section>
</template>
