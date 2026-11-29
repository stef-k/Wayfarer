import type { EditorTripState } from '../types';
import { keysAre } from './receiptV2';
import { digest, object } from './receiptStructureResults';
import { validDurationOriginal, validSegmentOrder } from './segmentReceiptResults';
import { isId } from './structureRoutes';

export type AnchorOriginal = { placeId: string; regionId: string; location: null | [number, number] |
  { kind: 'unusable'; digest: string } };
export type DurationOriginal = {
  estimatedDurationTicks: string | null;
  estimatedDurationSource: 'Automatic' | 'Manual';
  durationToken: string;
  savedInputs: 'profileDerivable' | 'providerRetained' | 'providerUnavailable' | 'insufficient';
  canSetManual: boolean;
  canResetAutomatic: boolean;
};
export type SegmentReceiptOriginals = {
  segmentOrder: { id: string; displayOrder: number }[];
  anchors: AnchorOriginal[];
  materialTokens: Record<string, string>;
  durations: Record<string, DurationOriginal>;
};

/** A complete owner anchor carries exact stored comparison even when no coordinate is usable for presentation. */
function validAnchor(value: unknown): value is AnchorOriginal {
  if (!object(value) || !keysAre(value, ['placeId', 'regionId', 'location']) || !isId(value.placeId) || !isId(value.regionId))
    return false;
  const { location } = value;
  if (location === null) return true;
  if (object(location)) return keysAre(location, ['kind', 'digest']) && location.kind === 'unusable' && digest(location.digest);
  return Array.isArray(location) && location.length === 2 && location.every((value, index) =>
    typeof value === 'number' && Math.abs(value) <= (index === 0 ? 180 : 90));
}

/** Checks complete Segment and Place membership before enabling new saves or retiring legacy holds. */
export function validSegmentOwner(graph: EditorTripState): boolean {
  const value = graph.segmentReceiptOriginals;
  if (!object(value) || !keysAre(value, ['segmentOrder', 'anchors', 'materialTokens', 'durations']) ||
    !validSegmentOrder(value.segmentOrder) || !Array.isArray(value.anchors) || !value.anchors.every(validAnchor) ||
    !object(value.materialTokens) || !object(value.durations)) return false;
  const { segmentOrder, anchors, materialTokens, durations } = value;
  const ids = Object.keys(graph.segmentsById);
  return segmentOrder.length === ids.length && Object.keys(materialTokens).length === ids.length &&
    Object.keys(durations).length === ids.length && segmentOrder.every((row, i) =>
      graph.segmentOrder[i] === row.id && graph.segmentsById[row.id]?.displayOrder === row.displayOrder &&
      typeof materialTokens[row.id] === 'string' && /^[A-Za-z0-9_-]+$/u.test(materialTokens[row.id]) &&
      validDurationOriginal(durations[row.id])) &&
    anchors.length === Object.keys(graph.placesById).length && anchors.every((anchor, i) =>
      (!i || anchor.placeId > anchors[i - 1].placeId) && graph.placesById[anchor.placeId]?.regionId === anchor.regionId);
}
