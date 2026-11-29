import type { SegmentReceiptOriginals } from '../recovery/segmentOwner';
import type { EditorArea, EditorOptions, EditorPlace, EditorRegion, EditorSegment, EditorTag, EditorTripMetadata,
  EditorVisitProgress, Guid } from '../types';

/** Result and affected owner slices projected for an Editor mutation. */
export interface EditorMutationResult<TData> {
  contract?: string | null;
  segmentReceiptOriginals?: SegmentReceiptOriginals;
  success: true;
  data: TData;
  affected: EditorAffectedSlices;
  deletedIds: EditorDeletedIds;
  warnings: EditorWarning[];
}

export interface EditorAffectedSlices {
  metadata: EditorTripMetadata | null;
  regions: EditorRegion[];
  regionOrder: Guid[] | null;
  places: EditorPlace[];
  placeOrdersByRegionId: Record<Guid, Guid[]>;
  areas: EditorArea[];
  areaOrdersByRegionId: Record<Guid, Guid[]>;
  segments: EditorSegment[];
  segmentOrder: Guid[] | null;
  tags: EditorTag[];
  tagOrder: string[] | null;
  visitProgress: EditorVisitProgress | null;
  options: EditorOptions | null;
}

export interface EditorDeletedIds {
  regions: Guid[];
  places: Guid[];
  areas: Guid[];
  segments: Guid[];
  tags: string[];
}

export interface EditorWarning {
  code: string;
  message: string;
  entityType: string | null;
  entityId: string | null;
}
