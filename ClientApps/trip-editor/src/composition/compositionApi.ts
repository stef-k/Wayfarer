import { readCloneJson } from '../../../../wwwroot/js/Areas/User/Trip/cloneEvidence.js';
import { replacementHeaders } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { photoLossMessage } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleClient.js';
import { lifecycleMessage, submitLifecycle } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleClient.js';
import { lifecycleJson } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleWire.js';
import { message as tr, number } from '../../../../wwwroot/js/localization/messages.js';
import { tripKind } from './compositionPresentation';
import type { Action, Content, SavedComparison, Snapshot, SourceOption, Workspace } from './compositionTypes';
import { fieldValue, parentId } from './compositionModel';
import { placeDeletionMessage, validatePlaceDeletionPreview, type PlaceDeletionPreview } from '../components/placeDeletion';
import type { RegionDeletionPreview } from '../components/regionDeletionState';
import type { EditorTripState } from '../types';

/** Presentation follows stable response status and code without changing domain decisions or API bodies. */
function refusal(status: number, code?: string): string {
  if (code === 'composition-route-incompatible' || code === 'composition-route-review-required' || code === 'composition-route-stale')
    return tr('Editor.CompositionReviewTheCurrentRouteAndIts', 'Review the current route and its dependencies before applying this selection.');
  if (status === 409 && code !== 'composition-closed')
    return tr('Editor.CompositionTheSavedContentChangedKeepYour', 'The saved content changed. Keep your choices and review the current source or destination before another attempt.');
  if (status === 404 || code === 'composition-closed')
    return tr('Editor.CompositionTheTripOrComparisonIsUnavailable', 'The Trip or comparison is unavailable. Check your access and refresh your Trips.');
  if (status >= 500)
    return tr('Editor.CompositionTheActionCouldNotBeConfirmed', 'The action could not be confirmed. Inspect or refresh the saved Trip before trying again.');
  if (status === 400)
    return tr('Editor.CompositionReviewTheSelectedFieldsDependenciesAnd', 'Review the selected fields, dependencies and originals.');
  return tr('Editor.CompositionRequestFailed0KeepYourChoices', 'Request failed ({0}). Keep your choices and review current C.', status);
}

/** Ordinary HTTP errors retain choices; transport failures explicitly leave the saved outcome unconfirmed. */
export class CompositionError extends Error {
  constructor(message: string, readonly status = 0, readonly code = '') { super(message); }
}
export const compositionApi = (token: string, send: typeof fetch = fetch) => {
  const request = async <T>(url: string, body?: unknown, method = body === undefined ? 'GET' : 'POST'): Promise<T> => {
    let response: Response;
    try {
      response = await send(url, { method, credentials: 'same-origin', cache: 'no-store', redirect: 'error',
        headers: { Accept: 'application/json', ...(body === undefined ? replacementHeaders : { 'Content-Type': 'application/json', RequestVerificationToken: token }) },
        ...(body === undefined ? {} : { body: JSON.stringify(body) }) });
    } catch { throw new CompositionError(tr('Editor.CompositionTheActionCouldNotBeConfirmed', 'The action could not be confirmed. Inspect or refresh the saved Trip before trying again.')); }
    if (response.status === 401 || response.status === 403) throw new CompositionError(tr('Editor.CompositionYourSessionIsUnavailableSignIn', 'Your session is unavailable. Sign in again; your choices remain in this account’s draft.'), response.status);
    const value = await readCloneJson(response).catch(() => null);
    if (!response.ok) throw new CompositionError(refusal(response.status, value?.code), response.status, value?.code);
    if (value === null) throw new CompositionError(tr('Editor.CompositionTheResponseCouldNotBeRead', 'The response could not be read. Inspect or refresh your saved Trip before trying again.'));
    return value as T;
  };
  const root = '/api/trip-compositions';
  const editor = (trip: string): string => `/api/trips/${encodeURIComponent(trip)}/editor`;
  return {
    request,
    read: (id: string) => request<Workspace>(`${root}/${encodeURIComponent(id)}`),
    /** Acknowledgement reads only saved C and its mappings, without reconciling the comparison. */
    readCurrent: (id: string) => request<Pick<Workspace, 'replacementBase' | 'compositionId' | 'tripId' | 'current' | 'mappings'>>(`${root}/${encodeURIComponent(id)}/current`),
    list: (a?: string, b?: string) => request<SavedComparison[]>(`${root}?${new URLSearchParams({ ...(a ? { sourceA: a } : {}), ...(b ? { sourceB: b } : {}) })}`),
    sources: (search: string, ownedOnly: boolean) => request<SourceOption[]>(`${root}/sources?${new URLSearchParams({ search, ownedOnly: String(ownedOnly) })}`),
    /** Returns the correlated historical result. Current content is read by the caller separately. */
    write: async (account: string, kind: string, scope: string[], body: object, current: () => boolean,
      generation: string, scopes: [string, string[]][] = [], resultTripId?: string, draftSlot?: string, retireDraft = true, reviewed?: Record<string, string>) => {
      try { return await submitLifecycle({ account, token, input: lifecycleJson(kind, scope, body), current, generation, scopes, resultTripId, draftSlot, retireDraft, reviewed, send }); }
      catch (error) {
        const failure = error as { sent?: boolean; code?: string };
        throw new CompositionError(lifecycleMessage(failure), failure.sent ? 0 : 409, failure.sent ? 'attempt-held' : failure.code);
      }
    },
    editorState: (trip: string) => request<EditorTripState>(editor(trip)),
    /** Previews only. No copying, coordinate mutation or automatic retry occurs during preparation. */
    prepare: async (workspace: Workspace, action: Action, approve: (message: string) => Promise<boolean>): Promise<boolean> => {
      const prepareItem = async (item: Action['items'][number]): Promise<boolean> => {
        const target = item.destinationId;
        if (item.decision === 'remove' && target && item.kind === 'place') {
          const preview = await request<PlaceDeletionPreview>(`${editor(workspace.tripId)}/places/${target}/deletion-preview`, {});
          validatePlaceDeletionPreview(preview, workspace.tripId, target, parentId(workspace.current, 'place', target) ?? '');
          if (!await approve(placeDeletionMessage(preview))) return false;
          item.conditionToken = preview.confirmation.token;
        } else if (item.decision === 'remove' && target && item.kind === 'region') {
          const p = await request<RegionDeletionPreview>(`${editor(workspace.tripId)}/regions/${target}/deletion-preview`, { places: item.places, areas: item.areas });
          if (p.tripId !== workspace.tripId || p.sourceRegionId !== target || p.places !== item.places || p.areas !== item.areas
            || !p.confirmation?.token || Date.parse(p.confirmation.expiresAt) <= Date.now()) throw new Error(tr('Editor.CompositionRemovalPreviewIsUnavailableReviewAgain', 'Removal preview is unavailable. Review again.'));
          const counts = p.consequences;
          if (!await approve(tr('Editor.CompositionDeleteRegion0AndItsNotes', 'Delete Region “{0}” and its Notes, cover, centre and planning. {1} Places and {2} Areas move to {3}. Delete {4} Places, {5} Areas and {6} endpoint Segments. Update {7} routes and detach {8} Via associations. Sources A/B remain unchanged. This cannot be undone.', p.sourceRegionName, counts.movedPlaces.count, counts.movedAreas.count, p.destination.name ?? tr('Editor.CompositionTheReviewedDestination', 'the reviewed destination'), counts.deletedPlaces.count, counts.deletedAreas.count, counts.deletedSegments.count, counts.updatedSegments.count, counts.detachedWaypoints.count) + photoLossMessage(p.photoLoss))) return false;
          item.conditionToken = p.confirmation.token;
        } else if (item.decision === 'remove') {
          if (!await approve(tr('Editor.CompositionPermanentlyRemoveThis0AndIts', 'Permanently remove this {0} and its saved Notes and planning from C? Sources and retained credits stay. This cannot be undone.', tripKind(item.kind)))) return false;
        }
        const location = item.fields?.location;
        if (target && location && item.kind === 'place') {
          const before = location.expected as number[] | null;
          const desired = location.operation === 'useSource'
            ? fieldValue(action.source === 'a' ? workspace.sourceA : workspace.sourceB, 'place', item.sourceId, 'location') : location.value;
          const coordinate = (pair: number[] | null) => pair ? { latitude: pair[1], longitude: pair[0] } : null;
          const preview = await request<{ tripId: string; targetId: string; operation: string; conditionToken: string; affectedSegmentIds: string[] }>(
            `${editor(workspace.tripId)}/places/${target}/coordinates/prepare`,
            { expected: { regionId: item.expectedParentId, location: coordinate(before) }, location: coordinate(desired as number[] | null) });
          if (preview.tripId !== workspace.tripId || preview.targetId !== target || preview.operation !== 'coordinates' || !preview.conditionToken
            || !Array.isArray(preview.affectedSegmentIds)) throw new Error(tr('Editor.CompositionCoordinateReviewIsUnavailable', 'Coordinate review is unavailable.'));
          if (!await approve(tr('Editor.CompositionUseTheSelectedCoordinatesReview0', 'Use the selected coordinates? Review {0} affected route(s). Route anchors/measurements and detected enrichment are reconciled by ordinary Place rules; Address stays. No provider route will regenerate.', number(preview.affectedSegmentIds.length)))) return false;
          item.conditionToken = preview.conditionToken;
        }
        if (target && item.fields?.route) {
          const state = await request<EditorTripState>(editor(workspace.tripId));
          const segment = state.segmentsById[target];
          if (!segment?.originalRouteToken) throw new Error(tr('Editor.CompositionCurrentRouteEvidenceIsUnavailableOpen', 'Current route evidence is unavailable. Open ordinary route editing and review again.'));
          item.conditionToken = segment.originalRouteToken;
        }
        for (const child of item.children ?? []) if (!await prepareItem(child)) return false;
        return true;
      };
      for (const item of action.items) if (!await prepareItem(item)) return false;
      return true;
    }
  };
};

/** Return context is validated by the shell; source IDs and private content never enter these URLs. */
export const editorUrl = (trip: string, composition: string): string => `/User/Trip/Edit/${encodeURIComponent(trip)}?composition=${encodeURIComponent(composition)}`;
