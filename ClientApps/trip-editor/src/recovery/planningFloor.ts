import { access, type Custody } from './custody';
import { dependentFootprint, footprintsOverlap, structureFootprint } from './structureFootprint';
import { planningState, touchPlanning } from './planningOverlap';
import { isId, type Target } from './structureRoutes';
import type { DependentReservation } from './structureCustody';
import type { PlanningScope } from './planningCustody';

const modes = ['wayfarer-trip-dispatch-5-planning', 'wayfarer-trip-dispatch-5-segment-only', 'wayfarer-trip-dispatch-5-closed'] as const;

/** The origin-owned attestation proves the permanent refusal after close and drain. */
export async function verifiedPlanningFloor(): Promise<typeof modes[number] | null> {
  if (window.location.protocol !== 'https:') return null;
  try {
    const reply = await fetch('/.well-known/wayfarer-trip-dispatch', {
      cache: 'no-store', redirect: 'error', credentials: 'omit'
    });
    if (reply.status !== 200 || reply.redirected || reply.headers.get('Cache-Control') !== 'no-store')
      return null;
    const mode = await reply.text();
    return modes.find(value => mode === value) ?? null;
  } catch { return null; }
}

/** Identifies only the exact legacy Planning dispatch and effect recorded by v3/v4. */
export function legacyPlanning(attempt: DependentReservation, endpoint: string, tripId: string): boolean {
  const { target, effects } = attempt.footprint;
  const { type, id } = target as Target;
  return (attempt.version === undefined || attempt.version === 3 || attempt.version === 4) &&
    isId(attempt.id) && isId(id) && ['trip', 'region', 'place', 'area', 'segment'].includes(type) &&
    (type !== 'trip' || id === tripId) && attempt.method === 'PATCH' &&
    attempt.path === `${endpoint}/planning/${type}/${id}` &&
    effects.length === 1 && effects[0] === `planning-${type}/${id}`;
}

/** Moves exact legacy holds to durable unknown history once the origin has attested closure. */
export function retireLegacyPlanning(scope: PlanningScope): Promise<Custody> {
  return access(scope.account, scope.tripId, row => {
    const structure = row.structure;
    if (!scope.current() || !structure) return { next: row, value: row };
    const retiring = structure.dependents.filter(attempt => legacyPlanning(attempt, scope.endpoint, scope.tripId));
    if (!retiring.length) return { next: row, value: row };
    structure.dependents = structure.dependents.filter(attempt => !retiring.includes(attempt));
    structure.earlierUnconfirmed = [...(structure.earlierUnconfirmed ?? []), ...retiring];
    for (const attempt of retiring) touchPlanning(row, attempt.footprint);
    for (const draft of Object.values(planningState(row).drafts)) {
      if (!draft.review && retiring.some(attempt => footprintsOverlap(attempt.footprint, dependentFootprint(draft.target, true)))) {
        // The retiring hold already advanced the typed revision.
        draft.review = true;
        row.generation++;
      }
    }
    for (const draft of Object.values(structure.drafts)) {
      if (retiring.some(attempt => footprintsOverlap(attempt.footprint, structureFootprint(draft.route, draft.payload))))
        draft.review = true;
    }
    return { next: row, value: row };
  });
}
