import { readCustody, CustodyRefusal, type Custody } from '../recovery/custody';
import { dispatchAuthority, type Target } from '../recovery/structureRoutes';
import { adoptPlanning, discardPlanning, ownerPlanningBase, persistPlanning, planningAttempts, planningSlot,
  recoverPlanning, submitPlanning, type PlanningComparison, type PlanningScope, type PlanningSlot } from '../recovery/planningCustody';
import { authoredPlanning, detached as copy, equalPlanning, type AuthoredChange } from '../recovery/planningDraft';
import { structureCustodyChanged } from '../recovery/structureMutation';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { planningValidationText } from './planningFindingText';
import { holdLanguageNavigation, isLanguageUnload, registerLanguageDraft } from '../../../../wwwroot/js/localization/languageNavigation.js';
import { computed, onMounted, onUnmounted, provide, reactive, watch, type InjectionKey, type Ref } from 'vue';
import type { EditorTripState } from '../types';
import { observeMutationDispatch } from '../api/tripEditorApi';
import type { EditorTarget } from '../composables/useEditorSurface';
import type { PlanningAggregate, PlanningEntry, PlanningRequest } from './planningTypes';

/** Compares owner values independent of property order. */
export const samePlanning = equalPlanning;

/** Workspace-lifetime draft; held attempts survive disclosure/target/dock changes. */
export interface PlanningDraft {
  replacementBase?: string;
  kind: Target['type']; id: string; parentId: string; original: PlanningAggregate | null; entries: PlanningEntry[];
  loaded: boolean; slot?: PlanningSlot; attributionBase?: PlanningAggregate | null; authored?: AuthoredChange[];
  restricted?: boolean; needsReview?: boolean; comparison?: PlanningComparison;
  pending: boolean; uncertain: boolean; error: string | null; confirmed: boolean; deleted?: boolean;
}

/** Creates private planning state inside the existing owner workspace, with no persisted check memory. */
export const createPlanningWorkspace = (state: Ref<EditorTripState | null>, endpoint: string, antiforgery: string) => {
  const drafts = reactive<Record<string, PlanningDraft>>({});
  const monitoring = new Map<string, () => void>();
  const queues = new WeakMap<PlanningDraft, Promise<Custody>>();
  const partition = () => [state.value?.ownerId, state.value?.tripId].join('/');
  let mounted = true;
  let publicationPosition = 0;
  watch(partition, () => {
    for (const [key, stop] of monitoring) { stop(); delete drafts[key]; }
    monitoring.clear();
  }, { flush: 'sync' });

  /** Captures this mounted origin/account/Trip and, when dispatching, its active form invocation. */
  const scope = (current: () => boolean = () => true): PlanningScope => {
    const authority = dispatchAuthority(endpoint);
    const origin = window.location.origin;
    return { ...authority, current: () => {
      try {
        return mounted && current() && window.location.origin === origin && dispatchAuthority(endpoint) === authority &&
          state.value?.ownerId === authority.account && state.value.tripId === authority.tripId;
      } catch { return false; }
    } };
  };
  const dispatches = new WeakMap<object, number>();
  const planningPositions = new Map<string, number>();
  const deletedTargets = new Set<string>();
  /** The API carries dispatch provenance by object identity, scoped to this workspace and never serialized. */
  const capturePublication = (): ((result: object) => void) => {
    const position = ++publicationPosition;
    return result => { dispatches.set(result, position); };
  };
  const isDeleted = (kind: string, id: string): boolean => deletedTargets.has(`${kind}/${id}`);
  /** Fresh server snapshots advance clean forms; local attempts fence only older or overlapping publication. */
  const publishPlanning = <T extends { id: string; regionId?: string; planning?: PlanningAggregate | null; planningDiagnostics?: unknown }>(result: object, kind: string, incoming: T, previous?: T): T => {
    const key = `${kind}/${incoming.id}`;
    const position = dispatches.get(result) ?? ++publicationPosition;
    const draft = drafts[key];
    if (previous && (!Object.hasOwn(incoming, 'planning') || position < (planningPositions.get(key) ?? 0) || draft?.pending || draft?.uncertain))
      return { ...incoming, planning: previous.planning, planningDiagnostics: previous.planningDiagnostics };
    planningPositions.set(key, position);
    if (draft?.loaded && !dirty(draft)) {
      draft.original = copy(incoming.planning ?? null);
      draft.attributionBase = copy(draft.original);
      draft.entries = copy(incoming.planning?.entries ?? []);
      draft.parentId = incoming.regionId ?? state.value?.tripId ?? draft.parentId;
      draft.confirmed = false;
    }
    return incoming;
  };
  const current = (target: EditorTarget) => {
    const graph = state.value;
    if (!graph || target.mode === 'add') return null;
    if (target.kind === 'metadata') return { kind: 'trip' as const, entity: graph.metadata, parent: graph.tripId };
    const entity = target.kind === 'region' ? graph.regionsById[target.entityId!]
      : target.kind === 'place' ? graph.placesById[target.entityId!]
      : target.kind === 'area' ? graph.areasById[target.entityId!] : graph.segmentsById[target.entityId!];
    return entity ? { kind: target.kind, entity, parent: 'regionId' in entity ? entity.regionId : graph.tripId } : null;
  };
  const diagnostics = (target: EditorTarget): string[] => (current(target)?.entity as { planningDiagnostics?: { message: string }[] } | undefined)?.planningDiagnostics?.map(d => planningValidationText(d.message, message('Editor.PlanningReviewStored', 'Review current time or zone rules before changing saved planning.'))) ?? [];
  const value = (draft: PlanningDraft): PlanningAggregate | null => draft.entries.length ? { format: 1, entries: copy(draft.entries) } : null;
  const dirty = (draft: PlanningDraft): boolean => draft.slot?.generation !== undefined || draft.pending || draft.uncertain ||
    !samePlanning(value(draft), draft.original);
  const identity = (draft: PlanningDraft): Target => ({ type: draft.kind, id: draft.id });
  const keyOf = (draft: PlanningDraft): string => `${draft.kind}/${draft.id}`;
  const notify = (): void => { window.dispatchEvent(new Event(structureCustodyChanged)); };

  /** Installs persisted values without attributing hydration or owner publication to the user. */
  const hydrate = (draft: PlanningDraft, row: Custody): void => {
    const key = keyOf(draft);
    const stored = row.planning?.drafts[key];
    draft.loaded = false;
    draft.slot = planningSlot(row, key);
    draft.uncertain = planningAttempts(row, key).length > 0;
    draft.needsReview = stored?.review === true;
    draft.authored = stored?.authored ?? (stored ? undefined : []);
    if (stored) {
      draft.replacementBase = stored.replacementBase;
      draft.original = copy(stored.request.expected.planning);
      draft.parentId = stored.request.expected.parentId;
      draft.entries = copy(stored.request.value?.entries ?? []);
      draft.attributionBase = stored.attributionBase;
    }
    draft.loaded = true;
  };

  /** Queues each actual edit with the generation last owned by this form. */
  const stage = (draft: PlanningDraft): void => {
    if (!draft.loaded || !draft.slot || draft.restricted || !dirty(draft)) return;
    const target = identity(draft);
    let partitionScope: PlanningScope;
    try { partitionScope = scope(); } catch (error) { draft.error = failureText(error); return; }
    const desired = value(draft);
    const request: PlanningRequest = { expected: { parentId: draft.parentId, planning: copy(draft.original) },
      operation: desired ? 'set' : 'clear', ...(desired ? { value: desired } : {}) };
    const attributionBase = draft.attributionBase;
    const authored = attributionBase === undefined ? undefined : authoredPlanning(attributionBase, desired);
    draft.authored = authored;
    draft.comparison = undefined;
    const replacementBase = draft.replacementBase;
    const captured = draft.slot;
    const queue = (queues.get(draft) ?? Promise.resolve(null)).then(previous =>
      persistPlanning(partitionScope, previous ? planningSlot(previous, keyOf(draft)) : captured,
        { target, request, authored, attributionBase, replacementBase }));
    queues.set(draft, queue);
    void queue.then(row => {
      if (!partitionScope.current()) return;
      draft.slot = planningSlot(row, keyOf(draft));
      draft.needsReview = row.planning?.drafts[keyOf(draft)]?.review === true;
      notify();
    }).catch(error => {
      if (partitionScope.current()) draft.error = failureText(error);
    });
  };

  /** Clean snapshots can refresh; dirty originals and unknown attempts cannot be exchanged by props. */
  const open = (target: EditorTarget): PlanningDraft | null => {
    const next = current(target);
    if (!next || !Object.hasOwn(next.entity, 'planning')) return null;
    const key = `${next.kind}/${next.entity.id}`;
    const existing = drafts[key];
    if (existing) {
      return existing;
    }
    drafts[key] = { replacementBase: state.value?.replacementBase, kind: next.kind, id: next.entity.id, parentId: next.parent,
      original: copy(next.entity.planning ?? null), entries: copy(next.entity.planning?.entries ?? []),
      attributionBase: copy(next.entity.planning ?? null), loaded: false,
      pending: false, uncertain: false, error: null, confirmed: false };
    const draft = drafts[key];
    try {
      const partitionScope = scope();
      monitoring.set(key, watch(() => draft.entries, () => stage(draft), { deep: true, flush: 'sync' }));
      void readCustody(partitionScope.account, partitionScope.tripId).then(row => {
        if (partitionScope.current()) hydrate(draft, row);
      }).catch(error => { if (partitionScope.current()) draft.error = failureText(error); });
    } catch (error) { draft.error = failureText(error); }
    return draft;
  };

  /** Checks stored history first and only publishes a qualified owner comparison. */
  const review = async (draft: PlanningDraft, active: () => boolean = () => true): Promise<void> => {
    const staged = queues.get(draft);
    const deleted = draft.deleted;
    const invocation = scope(() => active() && queues.get(draft) === staged && draft.deleted === deleted);
    draft.comparison = undefined;
    const key = keyOf(draft);
    const captured = await (staged ?? readCustody(invocation.account, invocation.tripId));
    const current = planningSlot(captured, key);
    if (!draft.slot || draft.slot.generation !== current.generation ||
        current.generation === undefined && draft.slot.emptyRevision !== current.emptyRevision) throw new CustodyRefusal('stale');
    const recovered = await recoverPlanning(invocation, identity(draft), captured);
    if (!invocation.current()) return;
    const { row, comparison } = recovered;
    const stored = row.planning?.drafts[key];
    hydrate(draft, row);
    queues.delete(draft);
    draft.error = null;
    draft.restricted = !comparison;
    draft.needsReview = stored?.review === true;
    draft.comparison = comparison ?? undefined;
    if (comparison && !stored && !planningAttempts(row, key).length) {
      draft.loaded = false;
      draft.replacementBase = comparison.replacementBase;
      draft.original = copy(comparison.base.planning);
      draft.parentId = comparison.base.parentId;
      draft.entries = copy(comparison.base.planning?.entries ?? []);
      draft.attributionBase = copy(comparison.base.planning);
      const graph = state.value;
      const owner = graph && ownerPlanningBase(graph, identity(draft));
      if (owner && graph) {
        const entity = draft.kind === 'trip' ? graph.metadata : draft.kind === 'region' ? graph.regionsById[draft.id]
          : draft.kind === 'place' ? graph.placesById[draft.id] : draft.kind === 'area' ? graph.areasById[draft.id] : graph.segmentsById[draft.id];
        entity.planning = copy(comparison.base.planning);
      }
      planningPositions.set(key, ++publicationPosition);
      draft.loaded = true;
    }
    notify();
  };

  /** Reserves the frozen saved generation; newer edits remain editable while fetch is pending. */
  const save = async (draft: PlanningDraft, active: () => boolean = () => true): Promise<void> => {
    if (!draft.loaded || draft.deleted || draft.pending || draft.uncertain || draft.restricted || draft.needsReview || !dirty(draft)) return;
    draft.pending = true;
    draft.error = null;
    draft.confirmed = false;
    try {
      const invocation = scope(active);
      const captured = await (queues.get(draft) ?? readCustody(invocation.account, invocation.tripId));
      if (!draft.slot || !draft.slot.generation || captured.planning?.drafts[keyOf(draft)]?.generation !== draft.slot.generation)
        throw new CustodyRefusal('stale');
      await submitPlanning(invocation, captured, identity(draft), antiforgery);
      if (!invocation.current()) return;
      await review(draft, active);
      if (invocation.current()) draft.confirmed = !draft.uncertain && !draft.restricted && draft.slot?.generation === undefined;
    } catch (error) {
      if (error instanceof CustodyRefusal && error.reason === 'held') draft.uncertain = true;
      if (error instanceof CustodyRefusal && error.reason === 'review') await review(draft, active).catch(() => null);
      draft.error = failureText(error);
    } finally { draft.pending = false; notify(); }
  };

  /** Adopts only the comparison published by the latest qualified review. */
  const adopt = async (draft: PlanningDraft, active: () => boolean): Promise<void> => {
    if (!draft.comparison) return;
    const invocation = scope(active);
    try {
      const row = await adoptPlanning(invocation, identity(draft), draft.comparison);
      if (!invocation.current()) return;
      hydrate(draft, row);
      queues.delete(draft);
      draft.comparison = undefined;
      draft.restricted = false;
      draft.error = null;
      notify();
    } catch (error) {
      draft.comparison = undefined;
      draft.error = failureText(error);
    }
  };
  /** Authoritative deletion keeps authored intent reachable; it never settles an in-flight or unknown attempt. */
  const reconcileDeleted = (ids: { regions: string[]; places: string[]; areas: string[]; segments: string[] }, graph?: EditorTripState): void => {
    // Only a fresh authorized graph can readmit a previously missing identity.
    if (graph) {
      for (const key of deletedTargets) {
        const [type, id] = key.split('/') as [Target['type'], string];
        if (!ownerPlanningBase(graph, { type, id })) continue;
        deletedTargets.delete(key);
        const draft = drafts[key];
        if (draft?.deleted) {
          draft.deleted = false;
          draft.needsReview = true;
          queues.delete(draft);
        }
      }
    }
    for (const [kind, values] of [['region', ids.regions], ['place', ids.places], ['area', ids.areas], ['segment', ids.segments]] as const) {
      for (const id of values) deletedTargets.add(`${kind}/${id}`);
    }
    for (const draft of Object.values(drafts)) {
      const deleted = draft.kind === 'region' ? ids.regions : draft.kind === 'place' ? ids.places
        : draft.kind === 'area' ? ids.areas : draft.kind === 'segment' ? ids.segments : [];
      if (deleted.includes(draft.id)) {
        if (dirty(draft)) {
          draft.deleted = true;
          draft.restricted = true;
          draft.comparison = undefined;
        }
        else delete drafts[`${draft.kind}/${draft.id}`];
      }
    }
  };
  /** Discards only the currently displayed draft generation, independently of historical attempts. */
  const discard = async (draft: PlanningDraft, active: () => boolean = () => true): Promise<void> => {
    try {
      const invocation = scope(active);
      await queues.get(draft);
      if (!draft.slot) return;
      const row = await discardPlanning(invocation, identity(draft), draft.slot);
      if (!invocation.current()) return;
      const base = state.value && ownerPlanningBase(state.value, identity(draft));
      hydrate(draft, row);
      queues.delete(draft);
      draft.loaded = false;
      draft.original = base?.planning ?? null;
      draft.entries = copy(draft.original?.entries ?? []);
      draft.attributionBase = copy(draft.original);
      draft.comparison = undefined;
      draft.loaded = true;
      notify();
    } catch (error) { draft.error = failureText(error); }
  };

  /** Separate Planning status participates in shared Saved labels and exit decisions. */
  const status = (): string | null => {
    const items = Object.values(drafts);
    if (items.some(d => d.uncertain)) return 'Planning save not confirmed';
    if (items.some(d => d.pending)) return 'Planning save pending';
    if (items.some(d => d.deleted)) return 'Deleted target Planning retained';
    return items.some(dirty) ? 'Planning unsaved' : null;
  };
  const dispose = () => { mounted = false; monitoring.forEach(stop => stop()); monitoring.clear(); };
  return { open, save, review, adopt, discard, dirty, drafts, diagnostics, reconcileDeleted, status, capturePublication, publishPlanning, isDeleted,
    dispose, partition, hasChanges: computed(() => Object.values(drafts).some(dirty)) };
};

/** Component injection stays scoped to the mounted owner/Trip workspace. */
export const planningWorkspaceKey: InjectionKey<ReturnType<typeof createPlanningWorkspace>> = Symbol('owner planning');

/** Installs the private workspace and its existing browser unload convention at the App boundary. */
export const providePlanningWorkspace = (state: Ref<EditorTripState | null>, endpoint: string, token: string) => {
  const workspace = createPlanningWorkspace(state, endpoint, token);
  provide(planningWorkspaceKey, workspace);
  const stopObserving = observeMutationDispatch(endpoint, workspace.capturePublication);
  const unregisterLanguageDraft = registerLanguageDraft(() => workspace.hasChanges.value);
  // An unresolved save owns the language hold across all targets for the life of this workspace.
  const stopLanguageHold = watch(() => Object.values(workspace.drafts).some(draft => draft.pending || draft.uncertain),
    (held, _, cleanup) => {
      if (held) cleanup(holdLanguageNavigation());
    }, { immediate: true, flush: 'sync' });
  const beforeUnload = (event: BeforeUnloadEvent): void => {
    if (!isLanguageUnload(event) && workspace.hasChanges.value) { event.preventDefault(); event.returnValue = ''; }
  };
  onMounted(() => window.addEventListener?.('beforeunload', beforeUnload));
  onUnmounted(() => {
    workspace.dispose();
    stopObserving();
    stopLanguageHold();
    unregisterLanguageDraft();
    window.removeEventListener?.('beforeunload', beforeUnload);
  });
  return workspace;
};

/** Keeps failure messages local and never presents submitted input from a server error. */
function failureText(error: unknown): string {
  if (error instanceof CustodyRefusal) {
    if (error.reason === 'stale') return message('Editor.PlanningLocalStale', 'This draft or workspace changed. Check server for current Planning.');
    if (error.reason === 'held') return message('Editor.PlanningHeld', 'Planning save unconfirmed. Check server before sending overlapping changes.');
    return message('Editor.PlanningComparisonRequired', 'Check server and review current Planning before saving.');
  }
  return message('Editor.ReceiptStorage', 'The draft could not be stored. Keep this page open and retry.');
}
