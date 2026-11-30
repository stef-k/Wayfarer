<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { readCustody, type Custody } from './custody';
import { planningAttempts, planningSlot, recoverPlanning, adoptPlanning, discardPlanning, type PlanningComparison } from './planningCustody';
import { planningKey } from './planningDraft';
import { legacyPlanning } from './planningFloor';
import { structureCustodyChanged, structureOwnerLost } from './structureMutation';
import { receiptStatus } from './recoverMetadata';
import type { Target } from './structureRoutes';
import PlanningAuthoredChanges from '../planning/PlanningAuthoredChanges.vue';

const props = defineProps<{ account: string; tripId: string; endpoint: string; standalone?: boolean }>();
const row = shallowRef<Custody | null>(null);
const comparison = shallowRef<{ key: string; values: PlanningComparison } | null>(null);
const busy = ref(false);
const error = ref('');
let scopeVersion = 0;
let mounted = true;

/** Scope changes immediately withdraw owner values and stop former invocations from publishing. */
function scope() {
  const { account, tripId, endpoint } = props;
  const rootId = props.standalone ? 'trip-metadata-recovery' : 'trip-editor-app';
  const root = document.getElementById(rootId);
  const origin = window.location.origin;
  const version = scopeVersion;
  return { account, tripId, endpoint, current: () => mounted && version === scopeVersion && window.location.origin === origin &&
    root !== null && document.getElementById(rootId) === root && root.dataset.accountId === account &&
    (props.standalone || root.dataset.tripId === tripId) };
}

const targets = computed(() => {
  const found = new Map<string, Target>();
  const current = row.value;
  if (!current) return [];
  for (const draft of Object.values(current.planning?.drafts ?? {})) found.set(planningKey(draft.target), draft.target);
  for (const attempt of planningAttempts(current)) found.set(attempt.key, attempt.route.target);
  for (const item of [...(current.structure?.dependents ?? []), ...(current.structure?.earlierUnconfirmed ?? [])]) {
    if (legacyPlanning(item, props.endpoint, props.tripId)) found.set(planningKey(item.footprint.target), item.footprint.target);
  }
  return [...found];
});
const history = computed(() => Object.values(row.value?.planning?.outcomes ?? {}));
const earlier = computed(() => (row.value?.structure?.earlierUnconfirmed ?? []).some(item => legacyPlanning(item, props.endpoint, props.tripId)));

/** Acquires local custody without reading the owner's graph. */
async function refresh(): Promise<void> {
  const live = scope();
  try {
    const current = await readCustody(live.account, live.tripId);
    if (live.current()) row.value = current;
  } catch { if (live.current()) error.value = message('Editor.ReceiptStorage', 'The draft could not be stored. Keep this page open and retry.'); }
}

/** Owner loss withdraws the comparison and invalidates any invocation holding former owner values. */
function hideComparison(): void {
  scopeVersion++;
  comparison.value = null;
  busy.value = false;
}

/** Lookup and the authorized owner read are the only network requests made by this action. */
async function check(target: Target): Promise<void> {
  if (!row.value || busy.value) return;
  const live = scope();
  busy.value = true;
  comparison.value = null;
  error.value = '';
  try {
    const found = await recoverPlanning(live, target, row.value);
    if (!live.current()) return;
    row.value = found.row;
    if (found.comparison) comparison.value = { key: planningKey(target), values: found.comparison };
    else error.value = message('Editor.ReceiptOwnerUnavailable', 'Current Trip values are unavailable. Your draft and save history are retained.');
  } catch {
    if (!live.current()) return;
    error.value = message('Editor.PlanningLocalStale', 'This draft or workspace changed. Check server for current Planning.');
    await refresh();
  } finally { if (live.current()) busy.value = false; }
}

/** Only an explicit adoption can change the edit-start parent and aggregate. */
async function adopt(target: Target): Promise<void> {
  const live = scope();
  if (!comparison.value || comparison.value.key !== planningKey(target)) return;
  try {
    const next = await adoptPlanning(live, target, comparison.value.values);
    if (live.current()) row.value = next;
  } catch { if (live.current()) error.value = message('Editor.PlanningLocalStale', 'This draft or workspace changed. Check server for current Planning.'); }
  finally { if (live.current()) comparison.value = null; }
}

/** Discards the reviewed generation without releasing any outstanding reservation. */
async function discard(target: Target): Promise<void> {
  if (!row.value) return;
  const live = scope();
  try {
    const next = await discardPlanning(live, target, planningSlot(row.value, planningKey(target)));
    if (live.current()) row.value = next;
  } catch { if (live.current()) error.value = message('Editor.PlanningLocalStale', 'This draft or workspace changed. Check server for current Planning.'); }
  finally { if (live.current()) comparison.value = null; }
}

watch(() => [props.account, props.tripId, props.endpoint], () => {
  scopeVersion++;
  row.value = null;
  comparison.value = null;
  busy.value = false;
  error.value = '';
  void refresh();
}, { flush: 'sync' });
onMounted(() => {
  void refresh();
  window.addEventListener('focus', refresh);
  window.addEventListener(structureCustodyChanged, refresh);
  window.addEventListener(structureOwnerLost, hideComparison);
});
onUnmounted(() => {
  mounted = false;
  window.removeEventListener('focus', refresh);
  window.removeEventListener(structureCustodyChanged, refresh);
  window.removeEventListener(structureOwnerLost, hideComparison);
});
</script>

<template>
  <section v-if="targets.length || history.length || earlier || error" :aria-label="message('Editor.PlanningRecovery', 'Planning recovery')">
    <p v-if="error" role="status">{{ error }}</p>
    <p v-if="earlier" role="status">{{ message('Editor.PlanningEarlierUnconfirmed', 'Earlier Planning outcome unknown. The retired request can no longer change saved Planning.') }}</p>
    <p v-for="item in history" :key="`${item.key}/${item.time}`" role="status">{{ receiptStatus(item.state) }} · {{ item.time }} {{ item.code }}</p>
    <article v-for="[key, target] in targets" :key="key" class="border rounded p-2 mb-2">
      <p>{{ target.type }} · {{ target.id }}</p>
      <PlanningAuthoredChanges v-if="row?.planning?.drafts[key] || planningAttempts(row!, key).length"
        :changes="(row?.planning?.drafts[key] ?? planningAttempts(row!, key).at(-1))?.authored" />
      <button type="button" :disabled="busy" @click="check(target)">{{ message('Editor.StructureCheckServer', 'Check server') }}</button>
      <button v-if="row?.planning?.drafts[key]" type="button" :disabled="busy" @click="discard(target)">{{ message('Editor.PlanningDiscardDraft', 'Discard this draft') }}</button>
      <div v-if="comparison?.key === key">
        <p>{{ message('Editor.PlanningCurrentParent', 'Current parent · {0}', comparison.values.base.parentId) }}</p>
        <pre class="text-wrap">{{ JSON.stringify(comparison.values.base.planning, null, 2) }}</pre>
        <button v-if="row?.planning?.drafts[key]?.review" type="button" @click="adopt(target)">{{ message('Editor.PlanningUseComparison', 'Use current comparison') }}</button>
      </div>
    </article>
  </section>
</template>
