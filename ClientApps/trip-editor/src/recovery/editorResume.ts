import type { EditorSurfaceController } from '../composables/useEditorSurface';
import type { EditorTripState } from '../types';
import { disposeConfirmDialogHost } from '../composables/useConfirmDialog';
import { readStructureOwner } from './structureOwner';
import { observeMissingTargets, targetRow } from './structureCustody';
import { structureCustodyChanged } from './structureMutation';

/** A return is an access and membership check. It never grants a new dispatch base to an open form. */
export async function resumeGraph(before: EditorTripState, endpoint: string, surface: EditorSurfaceController,
  current: () => boolean) {
  const root = document.getElementById('trip-editor-app');
  if (!before.ownerId || before.ownerId !== root?.dataset.accountId || before.tripId !== root.dataset.tripId || !current())
    throw new Error('Trip owner unavailable');
  const graph = await readStructureOwner(endpoint, before.ownerId, before.tripId, false, false);
  if (!current()) return;
  const missing = (old: object, next: object) => Object.keys(old).filter(id => !Object.hasOwn(next, id));
  const removed = {
    regions: missing(before.regionsById, graph.regionsById), places: missing(before.placesById, graph.placesById),
    areas: missing(before.areasById, graph.areasById), segments: missing(before.segmentsById, graph.segmentsById)
  };
  const lost = Object.values(removed).some(ids => ids.length);
  // A routine focus change must not interrupt temporary map work or refresh open form originals.
  if (!lost && before.regionOrder.length === graph.regionOrder.length && before.segmentOrder.length === graph.segmentOrder.length &&
      Object.keys(before.placesById).length === Object.keys(graph.placesById).length &&
      Object.keys(before.areasById).length === Object.keys(graph.areasById).length) return { graph: before, removed };
  if (lost) {
    await observeMissingTargets(before.ownerId, graph, current);
    if (!current()) return;
    window.dispatchEvent(new Event(structureCustodyChanged));
    disposeConfirmDialogHost();
    const target = surface.activeTarget.value;
    if (target && target.kind !== 'metadata' &&
        (target.entityId && !targetRow(graph, target.kind, target.entityId) ||
          target.parentRegionId && !graph.regionsById[target.parentRegionId])) {
      await surface.invalidateMapWork();
      if (!current()) return;
      surface.clearActiveTarget(target);
    }
  }
  return { graph, removed };
}
