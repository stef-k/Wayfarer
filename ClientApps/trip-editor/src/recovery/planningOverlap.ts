import { allPlanning, planningEffectsOverlap } from '../../../../wwwroot/js/Areas/User/Trip/planningPreflight.js';
import type { Custody } from './custody';
import { type PlanningCustody, type PlanningDraftRecord } from './planningDraft';
import { isId, planningContract, structureContract, segmentContract } from './structureRoutes';
import type { Footprint } from './structureFootprint';

/** Extends the existing row without changing its version or the v4 draft and outcome maps. */
export function planningState(row: Custody): PlanningCustody {
  return row.planning ??= { drafts: {}, outcomes: {}, revisions: {}, revision: 0 };
}

/** Records durable compensation for transient revised operations, even after their entries disappear. */
export function touchPlanning(row: Custody, footprint: Footprint): void {
  // Composition reads the same counters for scalar, structural and Planning effects.
  const relevant = footprint.effects;
  if (!relevant.length) return;
  const planning = planningState(row);
  const revision = ++planning.revision;
  for (const effect of relevant) planning.revisions[effect] = revision;
}

/** Checks only the affected Planning review slots for a dependent send. */
export function planningReviewHeld(row: Custody, footprint: Footprint): boolean {
  if (row.alternatives?.some(item => item.family === 'planning' && item.draft.review &&
      planningEffectsOverlap(footprint.effects, ['planning-' + item.key]))) return true;
  return Object.values(row.planning?.drafts ?? {}).some((draft: PlanningDraftRecord) => draft.review &&
    planningEffectsOverlap(footprint.effects, [`planning-${draft.target.type}/${draft.target.id}`]));
}

/** Records both live overlap and evidence of a v4 typed operation that fully settled during a read. */
export function planningOverlap(row: Custody, footprint: Footprint, selected: ReadonlySet<string>) {
  const structure = row.structure;
  const relevant = (candidate: Footprint) => planningEffectsOverlap(footprint.effects, candidate.effects);
  const attempts = (structure?.attempts ?? []).filter(attempt => relevant(attempt.footprint));
  const dependents = (structure?.dependents ?? []).filter(dependent => relevant(dependent.footprint));
  const old = Object.entries(structure?.outcomes ?? {}).filter(([, outcome]) =>
    planningEffectsOverlap(footprint.effects, historicalEffects(outcome, row.tripId)));
  const revisions = Object.entries(row.planning?.revisions ?? {}).filter(([effect]) => planningEffectsOverlap(footprint.effects, [effect]));
  return {
    blocked: attempts.some(attempt => !selected.has(attempt.permit.operationId)) || dependents.length > 0,
    signature: JSON.stringify({
      attempts: attempts.map(({ permit, footprint: effects }) => [permit.operationId, effects,
        permit.contract === planningContract ? row.planning?.outcomes[permit.operationId]?.state : structure?.outcomes[permit.operationId]?.state]),
      dependents: dependents.map(({ id, footprint: effects }) => [id, effects]),
      earlier: (structure?.earlierUnconfirmed ?? []).filter(item => relevant(item.footprint)).map(item => item.id),
      old: old.map(([id, outcome]) => [id, outcome.state]).sort(),
      revisions: revisions.sort()
    })
  };
}

/** Conservatively reconstructs the comparison families of validated v4 history once the attempt leaves the row. */
function historicalEffects(outcome: Record<string, unknown>, tripId: string): string[] {
  if (outcome.tripId !== tripId || ![structureContract, segmentContract].some(contract => outcome.contract === contract))
    return allPlanning;
  const target = outcome.target as { type?: string; id?: unknown } | undefined;
  if (!target || !isId(target.id)) return allPlanning;
  const { id, type } = target;
  switch (`${outcome.kind}/${type}`) {
    case 'place-save/place': return [`planning-place/${id}`];
    case 'area-delete/area': return [`planning-area/${id}`];
    case 'segment-save/segment': case 'segment-delete/segment': return [`planning-segment/${id}`];
    case 'region-order/trip': return ['planning-region/*'];
    case 'place-order/region': return ['planning-place/*'];
    case 'area-order/region': return ['planning-area/*'];
    case 'region-delete/region': return [`planning-region/${id}`, 'planning-place/*', 'planning-area/*', 'planning-segment/*'];
    case 'place-delete/place': return [`planning-place/${id}`, 'planning-region/*', 'planning-segment/*'];
    case 'region-fields/region': case 'region-create/trip': case 'place-fields/place': case 'place-create/region':
    case 'area-fields/area': case 'area-geometry/area': case 'area-create/region':
    case 'segment-fields/segment': case 'segment-order/trip': case 'segment-create/trip': return [];
    default: return allPlanning;
  }
}
