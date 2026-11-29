import { keysAre, validDigests } from './receiptV2';
import { digest, object } from './receiptStructureResults';
import { isId, type StructureRoute } from './structureRoutes';

type Wire = Record<string, unknown>;
const provenance = ['routeInstructionsJson', 'routeProvider', 'routeProviderConfigurationId', 'routeProviderConfigurationVersion',
  'routeTransportProfileId', 'routeMappingMode', 'routeGeneratedAt', 'routeAttribution', 'routeStorageMode'];
const nullableDigest = (value: unknown) => value === null || digest(value);
const nullableId = (value: unknown) => value === null || isId(value);
const opaque = (value: unknown) => typeof value === 'string' && /^[A-Za-z0-9_-]+$/u.test(value);
const int = (value: unknown): value is number => typeof value === 'number' && Number.isInteger(value) &&
  value >= -2147483648 && value <= 2147483647;

/** PostgreSQL stores intervals at microsecond precision within the TimeSpan range. */
function ticks(value: unknown): boolean {
  return typeof value === 'string' && /^(?:0|[1-9]\d{0,18})$/u.test(value) &&
    BigInt(value) <= 9223372036854775807n && BigInt(value) % 10n === 0n;
}

const nullableTicks = (value: unknown) => value === null || ticks(value);
const active = (row: Wire) => nullableTicks(row.estimatedDurationTicks) &&
  (row.estimatedDurationSource === 'Automatic' || row.estimatedDurationSource === 'Manual' && row.estimatedDurationTicks !== null);

/** Checks the four owner eligibility states and their exact control flags. */
export function validDurationOriginal(value: unknown): value is Wire {
  if (!object(value) || !keysAre(value, ['estimatedDurationTicks', 'estimatedDurationSource', 'durationToken',
    'savedInputs', 'canSetManual', 'canResetAutomatic']) || !active(value) || !opaque(value.durationToken)) return false;
  const supported = value.savedInputs === 'profileDerivable' || value.savedInputs === 'providerRetained';
  return (supported || ['providerUnavailable', 'insufficient'].includes(String(value.savedInputs))) &&
    value.canSetManual === supported && value.canResetAutomatic === supported;
}

/** Verifies a complete, ordered vector including sparse values when requested. */
export function validSegmentOrder(value: unknown, normalized = false): value is { id: string; displayOrder: number }[] {
  if (!Array.isArray(value) || !value.every(row => object(row) && keysAre(row, ['id', 'displayOrder']) &&
    isId(row.id) && int(row.displayOrder)) || new Set(value.map(row => row.id)).size !== value.length) return false;
  return value.every((row, i) => normalized ? row.displayOrder === i + 1
    : i === 0 || row.displayOrder > value[i - 1].displayOrder ||
        row.displayOrder === value[i - 1].displayOrder && row.id > value[i - 1].id);
}

/** Verifies one exact stored geometry, its independently retained basis and the complete anchor membership. */
function aggregate(value: unknown): value is Wire {
  if (!object(value) || !keysAre(value, ['id', 'displayOrder', 'fromPlaceId', 'toPlaceId', 'anchors', 'waypoints',
    'route', 'mode', 'transportProfileId', 'estimatedDistanceKm', 'estimatedDurationTicks', 'estimatedDurationSource',
    'provenanceDigests', 'durationBasis']) || !isId(value.id) || !int(value.displayOrder)
    || !nullableId(value.fromPlaceId) || !nullableId(value.toPlaceId) || !nullableId(value.transportProfileId)
    || typeof value.mode !== 'string' || !active(value) || !validDigests(value.provenanceDigests, provenance)
    || value.estimatedDistanceKm !== null && (typeof value.estimatedDistanceKm !== 'number' ||
      !Number.isFinite(value.estimatedDistanceKm) || value.estimatedDistanceKm < 0)) return false;
  const { route, durationBasis: basis } = value;
  if (!object(route) || !keysAre(route, ['storedDigest', 'effectiveDigest']) || !nullableDigest(route.storedDigest)
    || !nullableDigest(route.effectiveDigest) || route.storedDigest !== null && route.storedDigest !== route.effectiveDigest
    || !object(basis) || !keysAre(basis, ['providerAutomaticTicks', 'providerRouteDigest'])
    || !(basis.providerAutomaticTicks === null && basis.providerRouteDigest === null ||
      ticks(basis.providerAutomaticTicks) && digest(basis.providerRouteDigest) && route.storedDigest !== null)) return false;
  return aggregateAnchors(value);
}

/** Matches every persisted anchor with its endpoint/Via role and preserves ordered saved indices. */
function aggregateAnchors(value: Wire): boolean {
  const { anchors, waypoints } = value;
  if (!Array.isArray(anchors) || !Array.isArray(waypoints) ||
    !anchors.every((row, i) => object(row) && keysAre(row, ['placeId', 'regionId', 'locationDigest']) &&
      isId(row.placeId) && isId(row.regionId) && nullableDigest(row.locationDigest) && (!i || row.placeId > anchors[i - 1].placeId)) ||
    !waypoints.every((row, i) => object(row) && keysAre(row, ['placeId', 'position', 'routeVertexIndex']) &&
      isId(row.placeId) && row.position === i && (row.routeVertexIndex === null || int(row.routeVertexIndex) && row.routeVertexIndex > 0)) ||
    new Set(waypoints.map(row => row.placeId)).size !== waypoints.length) return false;
  const ids = new Set([value.fromPlaceId, value.toPlaceId, ...waypoints.map(row => row.placeId)].filter(isId));
  return anchors.length === ids.size && anchors.every(row => ids.has(row.placeId));
}

/** Checks exact selected scalar effects, preserving null Notes as an unselected key. */
function scalarFields(value: unknown): string[] {
  if (!object(value)) return [];
  return [...(Object.hasOwn(value, 'title') ? ['title'] : []), ...(typeof value.notesHtml === 'string' ? ['notes'] : [])];
}

/** Verifies that every removed association belongs to this target and no retained Via is described as removed. */
export function validSegmentRemovals(value: unknown, id: unknown, retained: unknown[] = [], sorted = true): value is Wire[] {
  return Array.isArray(value) && value.every((row, i) => object(row) && keysAre(row, ['segmentId', 'placeId']) &&
    row.segmentId === id && isId(row.placeId) && (!sorted || !i || row.placeId > value[i - 1].placeId) &&
    !retained.some(via => object(via) && via.placeId === row.placeId)) && new Set(value.map(row => row.placeId)).size === value.length;
}

/** Verifies the active effect against the frozen duration choice and accepted proposal outcome. */
function durationMatches(saved: Wire, change: unknown, hosted: boolean): boolean {
  const basis = (saved.durationBasis as Wire).providerAutomaticTicks;
  if (object(change)) {
    if (change.kind === 'setManual') return saved.estimatedDurationSource === 'Manual' && (!hosted || basis !== null);
    if (change.kind !== 'resetAutomatic' || saved.estimatedDurationSource !== 'Automatic' ||
      saved.estimatedDurationTicks === null || hosted && basis === null) return false;
  } else if (!hosted || saved.estimatedDurationSource === 'Manual') return true;
  return (basis === null && !hosted) || saved.estimatedDurationTicks === basis;
}

/** Checks the Segment-specific history grammar before any submitted generation can settle. */
export function validSegmentResult(result: Wire, route: StructureRoute, request: Wire, clear?: string): boolean {
  const draft = object(request.value) ? request.value : {};
  const expected = object(request.expected) ? request.expected : {};
  const id = route.target.id;
  switch (route.kind) {
    case 'segment-fields':
      return keysAre(result, ['id', 'fieldDigests']) && result.id === id && validDigests(result.fieldDigests, scalarFields(request.changes));
    case 'segment-order':
      return keysAre(result, ['segmentOrder']) && validSegmentOrder(result.segmentOrder, true) &&
        Array.isArray(request.segmentIds) && request.segmentIds.length === result.segmentOrder.length &&
        result.segmentOrder.every((row, i) => row.id === (request.segmentIds as unknown[])[i]);
    case 'segment-create':
      return keysAre(result, ['segment', 'fieldDigests', 'segmentOrder']) && aggregate(result.segment) &&
        validDigests(result.fieldDigests, ['title', 'notes']) && validSegmentOrder(result.segmentOrder) &&
        validSegmentOrder(expected.segmentOrder) && result.segmentOrder.length === expected.segmentOrder.length + 1 &&
        result.segmentOrder.at(-1)?.id === result.segment.id && result.segmentOrder.at(-1)?.displayOrder === result.segment.displayOrder &&
        result.segment.displayOrder === (expected.segmentOrder.at(-1)?.displayOrder ?? 0) + 1 &&
        expected.segmentOrder.every((row, i) => row.id === (result.segmentOrder as typeof expected.segmentOrder)[i].id &&
          row.displayOrder === (result.segmentOrder as typeof expected.segmentOrder)[i].displayOrder) &&
        durationMatches(result.segment, draft.durationChange, false);
    case 'segment-delete':
      return keysAre(result, ['id', 'removedWaypoints', 'planningDigest', 'segmentOrder']) && result.id === id &&
        nullableDigest(result.planningDigest) && validSegmentRemovals(result.removedWaypoints, id) &&
        validSegmentOrder(result.segmentOrder, true) && result.segmentOrder.every(row => row.id !== id);
    case 'segment-save': return savedRoute(result, id, draft, clear);
    default: return false;
  }
}

/** Separates exact submitted or hosted route applications from a confirmed clear. */
function savedRoute(result: Wire, id: string, draft: Wire, clear?: string): boolean {
  const { segment, routeApplication: application } = result;
  const proposal = object(draft.proposal) ? draft.proposal : null;
  const kind = proposal ? 'hostedProposal' : clear ? 'confirmedClear' : 'submitted';
  const fields = draft.contract ? scalarFields(draft.changes) : ['notes', ...scalarFields({ title: draft.title })
    .filter(() => Object.hasOwn(draft, 'title'))];
  return keysAre(result, ['segment', 'fieldDigests', 'removedWaypoints', 'routeApplication']) && aggregate(segment)
    && segment.id === id && validSegmentRemovals(result.removedWaypoints, id, segment.waypoints as unknown[])
    && validDigests(result.fieldDigests, fields) && object(application) && keysAre(application, ['kind', 'proposalId'])
    && application.kind === kind && application.proposalId === (proposal?.proposalId ?? null)
    && (!clear || (segment.route as Wire).storedDigest === null &&
      (segment.waypoints as Wire[]).every(row => row.routeVertexIndex === null))
    && durationMatches(segment, draft.durationChange, Boolean(proposal));
}
