import type { EditorTripState } from '../types';
import type { Target } from './structureRoutes';

/** Describe the actual destination without substituting a similar or nearby object. */
export function destinationLabel(graph: EditorTripState, { type, id }: Target): string {
  const place = graph.placesById[id];
  const parent = type === 'area' ? graph.areasById[id]?.regionId : place?.regionId;
  const region = graph.regionsById[parent ?? id];
  const segment = graph.segmentsById[id];
  const location = place?.location;
  return [graph.metadata.name, type === 'segment' ? segment?.title : region?.name,
    type === 'area' ? graph.areasById[id]?.name : place?.name, place?.address,
    location && [location.latitude, location.longitude].join(', ')].filter(Boolean).join(' · ');
}
