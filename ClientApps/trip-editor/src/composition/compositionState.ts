import { message as tr } from '../../../../wwwroot/js/localization/messages.js';
import { reactive } from 'vue';
import { CompositionError } from './compositionApi';
import { unavailable } from './compositionPlanning';
import { copy } from './compositionModel';
import type { Action, ReviewDraft, Selection, Snapshot, Workspace } from './compositionTypes';

/** Account-scoped local view/draft only. Source snapshots, auth/consent tokens and request outcomes are never retained. */
export const draftKey = (server: string, account: string, composition: string): string => `wayfarer:composition:v1:${server}:${account}:${composition}`;
export interface RetainedView { excluded?: ReviewDraft[]; selection: Selection | null; drafts: Record<string, ReviewDraft>; expanded: string[]; drawer: number; collapsed: boolean; tab: string;
  block: ReviewDraft | null; blockMode: boolean }
/** Keeps preview consent separate from the save while sharing pending and draft ownership. */
interface SubmissionOptions {
  preparation?: { review: (frozen: Action) => Promise<boolean>; cancelledMessage: string };
  ownsAttempt?: () => boolean;
  settled?: () => boolean;
}
export const viewKey = (selection: Selection): string => `${selection.side}/${selection.kind}/${selection.id}`;
/** Incomplete transport never replaces the usable comparison or earns a Saved label. Domain values remain server-owned. */
const completeSnapshot = (value: Snapshot | undefined): boolean => Boolean(value?.graph && typeof value.graph.id === 'string'
  && Array.isArray(value.graph.regions) && Array.isArray(value.graph.segments) && Array.isArray(value.graph.credits)
  && Array.isArray(value.regionOrder) && value.placeOrder && value.areaOrder);
export const createCompositionState = (account: string, composition: string, destination = 'C') => {
  let active = true;
  let readGeneration = 0;
  const state = reactive({ workspace: null as Workspace | null, pending: false, loading: false, error: '', status: '',
    needsInspection: false, view: { selection: null, drafts: {}, expanded: [], drawer: 45, collapsed: false, tab: 'a', block: null, blockMode: false } as RetainedView });
  let destinationId: string | undefined;
  /** A qualified graph can establish absence. Transport failures only withdraw presentation. */
  const observe = (workspace: Workspace) => {
    destinationId = workspace.tripId;
    for (const draft of [state.view.block, ...Object.values(state.view.drafts), ...state.view.excluded ?? []]) {
      if (draft && unavailable(workspace, draft)) draft.inspection ??= 'absent';
    }
  };
  const withdraw = () => {
    ++readGeneration;
    state.workspace = null;
    state.status = '';
    state.loading = false;
  };
  const current = (): boolean => active && Boolean(account && composition);
  /** Every full workspace ingress checks the same complete shape and bound destination before publication or preparation. */
  const validateWorkspace = (w: Workspace): void => {
    if (w?.compositionId !== composition || !completeSnapshot(w.current) || !completeSnapshot(w.sourceA)
      || !completeSnapshot(w.sourceB) || w.current.graph.id !== w.tripId || !Array.isArray(w.mappings))
      throw new Error(tr('Editor.CompositionComparisonResponseIsIncompleteOrBelongs', 'Comparison response is incomplete or belongs to another context. Refresh saved C.'));
    if (destinationId && w.tripId !== destinationId) throw new Error(tr('Editor.CompositionTheSavedDestinationDoesNotMatch', 'The saved destination does not match this comparison. Inspect or refresh saved C.'));
  };
  return {
    state, validateWorkspace, withdraw, observe,
    restore: (value: string | null): void => {
      try { const v = JSON.parse(value ?? 'null') as RetainedView | null;
        if (v && v.drafts && Array.isArray(v.expanded) && typeof v.drawer === 'number') state.view = v;
      } catch { /* A damaged local view never authorizes a write. */ }
    },
    retain: (): string => JSON.stringify(state.view),
    read: async (load: () => Promise<Workspace>): Promise<boolean> => {
      const generation = ++readGeneration; state.loading = true;
      try {
        const w = await load();
        if (!current() || generation !== readGeneration) return false;
        validateWorkspace(w);
        observe(w);
        state.workspace = w;
        if (!state.needsInspection) state.error = '';
        return true;
      } catch (error) {
        if (current() && generation === readGeneration) {
          withdraw();
          state.error = error instanceof Error ? error.message : tr('Editor.CompositionRefreshUnavailable', 'Refresh unavailable.');
        }
        return false;
      }
      finally { if (current() && generation === readGeneration) state.loading = false; }
    },
    /** Only an owner that completed its explicit current-content review may release this requirement. */
    completeInspection: (): void => { state.needsInspection = false; state.error = ''; },
    /** Freezes choices before preview, and only calls save after the required consent. */
    submit: async (draft: ReviewDraft, action: Action, save: (frozen: Action) => Promise<Pick<Workspace, 'replacementBase' | 'compositionId' | 'tripId' | 'current' | 'mappings'> | null>,
      accepted: () => void, { preparation, ownsAttempt = () => true, settled = () => false }: SubmissionOptions = {}): Promise<void> => {
      if (!current() || state.pending || state.needsInspection || !state.workspace) return;
      const inspector = (): string | null => state.view.blockMode ? `block/${draft.side}` : state.view.selection && viewKey(state.view.selection);
      const submitted = JSON.stringify(draft); const workspace = state.workspace; const selected = inspector();
      const frozen = copy(action); state.pending = true; state.error = ''; state.status = tr('Editor.CompositionSavingTheReviewedAction', 'Saving the reviewed action…');
      const submission = ++readGeneration; state.loading = false; // Retire both the generation and the superseded read's loading ownership.
      let saveSubmitted = false;
      try {
        if (preparation && !await preparation.review(frozen)) {
          if (current()) { state.error = preparation.cancelledMessage; state.status = ''; }
          return;
        }
        if (!current() || submission !== readGeneration) return;
        saveSubmitted = true;
        const result = await save(frozen);
        if (!current() || submission !== readGeneration) return;
        if (result === null && settled()) {
          state.status = tr('Editor.SavedEarlierUnavailable', 'Saved earlier. Current item unavailable.');
          return;
        }
        if (result === null) {
          state.status = tr('Editor.CompositionEarlierActionSavedTo0Newer', 'Earlier action saved to {0}. Newer choices remain unsaved; review current {1} before applying.', destination, destination);
          return;
        }
        if (result.compositionId !== composition || result.tripId !== workspace.tripId || !completeSnapshot(result.current)
          || result.current.graph.id !== workspace.tripId || !Array.isArray(result.mappings)) throw new Error(tr('Editor.CompositionTheReplyDoesNotMatchThis', 'The reply does not match this comparison or is incomplete. Refresh saved C before another action.'));
        state.workspace = { ...workspace, replacementBase: result.replacementBase, current: result.current, mappings: result.mappings };
        observe(state.workspace);
        const sameDraft = settled() || ownsAttempt() && selected === inspector() && submitted === JSON.stringify(draft);
        if (sameDraft) { accepted(); state.status = tr('Editor.CompositionSavedTo0', 'Saved to {0}.', destination); }
        else state.status = tr('Editor.CompositionEarlierActionSavedTo0Newer', 'Earlier action saved to {0}. Newer choices remain unsaved; review current {1} before applying.', destination, destination);
      } catch (error) {
        if (!current() || submission !== readGeneration) return;
        if (settled()) {
          state.status = tr('Editor.SavedEarlierUnavailable', 'Saved earlier. Current item unavailable.');
          state.workspace = null;
          return;
        }
        if (error instanceof CompositionError && ['held', 'stale', 'storage', 'unsupported', 'authority'].includes(error.code)) {
          state.error = error.message;
          state.status = '';
          return;
        }
        if (!saveSubmitted) {
          // Preview transport and server errors use the preview message. Keep specific validation and access feedback.
          const requestUnavailable = error instanceof CompositionError && (error.status === 0 || error.status >= 500);
          state.error = error instanceof Error && !requestUnavailable
            ? error.message : tr('Editor.CompositionPreviewUnavailable', 'Preview unavailable.');
          state.status = '';
          return;
        }
        state.error = error instanceof Error ? error.message : tr('Editor.CompositionTheSaveCouldNotBeConfirmed', 'The save could not be confirmed. Inspect or refresh C.');
        // The owning workspace must complete explicit inspection before another action.
        state.needsInspection = true; state.status = tr('Editor.CompositionChoicesRetainedRefreshAndReviewCurrent', 'Choices retained. Refresh and review current C.');
      } finally { if (current()) state.pending = false; }
    },
    dispose: (): void => { active = false; ++readGeneration; }
  };
};
