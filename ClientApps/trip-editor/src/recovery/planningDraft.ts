import type { PlanningAggregate, PlanningEntry, PlanningRequest } from '../planning/planningTypes';
import type { StructureAttempt } from './structureCustody';
import type { Target } from './structureRoutes';

export type PlanningBase = PlanningRequest['expected'];
export type AuthoredChange = { action: 'add' | 'remove' | 'reorder' | 'clear' | 'change'; entry?: number; field?: string; value?: unknown };
export type PlanningDraftRecord = {
  replacementBase?: string; destination?: string; authoredRevision?: number;
  target: Target; request: PlanningRequest; authored?: AuthoredChange[]; attributionBase?: PlanningAggregate | null; generation: number; review?: boolean;
};
export type PlanningHistory = {
  key: string; generation: number; state: 'applied' | 'checkedNoOp' | 'terminalUnapplied' | 'retired'; time: string; code?: string;
};
export type PlanningCustody = {
  drafts: Record<string, PlanningDraftRecord>;
  outcomes: Record<string, PlanningHistory>;
  revisions: Record<string, number>;
  revision: number;
};
export type PlanningAttempt = StructureAttempt & { authored?: AuthoredChange[] };
export const planningKey = (target: Target): string => `${target.type}/${target.id}`;
export const detached = <T>(value: T): T => JSON.parse(JSON.stringify(value)) as T;

/** Compares typed objects independent of property order and nullable optional members. */
export function equalPlanning(left: unknown, right: unknown): boolean {
  function canonical(value: unknown): unknown {
    if (Array.isArray(value)) return value.map(canonical);
    if (!value || typeof value !== 'object') return value;
    return Object.fromEntries(Object.entries(value).filter(([, child]) => child != null)
      .sort(([a], [b]) => a.localeCompare(b)).map(([key, child]) => [key, canonical(child)]));
  }
  return JSON.stringify(canonical(left)) === JSON.stringify(canonical(right));
}

/** Keeps only fields attributable to the mounted edit, including leaf differences in timing. */
export function authoredPlanning(original: PlanningAggregate | null, desired: PlanningAggregate | null): AuthoredChange[] {
  if (!desired) return original ? [{ action: 'clear' }] : [];
  const before = original?.entries ?? [];
  const after = desired.entries;
  const changes: AuthoredChange[] = [];
  for (const [index, entry] of before.entries()) {
    if (!after.some(value => value.id === entry.id)) changes.push({ action: 'remove', entry: index + 1 });
  }
  const retained = before.filter(entry => after.some(value => value.id === entry.id)).map(entry => entry.id);
  if (!equalPlanning(retained, after.filter(entry => retained.includes(entry.id)).map(entry => entry.id))) changes.push({ action: 'reorder' });
  for (const [index, entry] of after.entries()) {
    const prior = before.find(value => value.id === entry.id);
    const fields = (value: PlanningEntry) => ({ label: value.label, kind: value.kind, allocationMinutes: value.allocationMinutes, when: value.when });
    if (!prior) changes.push({ action: 'add', entry: index + 1, value: fields(entry) });
    else {
      const comparison = fields(prior);
      // The Add end date control carries At into Start without reauthoring the inherited endpoint.
      if (prior.when.form === 'at' && entry.when.form === 'period' && prior.when.value)
        comparison.when = { form: 'at', start: { state: 'known', value: prior.when.value } };
      for (const [field, value] of changedFields(comparison, fields(entry)))
        changes.push({ action: 'change', entry: index + 1, field, value });
    }
  }
  return detached(changes);
}

/** A changed compound field reveals only its changed leaves. */
function changedFields(before: unknown, after: unknown, path = ''): [string, unknown][] {
  if (equalPlanning(before, after)) return [];
  if (after && typeof after === 'object') {
    const previous = asFields(before);
    const next = asFields(after);
    return [...new Set([...Object.keys(previous), ...Object.keys(next)])].flatMap(key =>
      changedFields(previous[key], next[key], path ? `${path}.${key}` : key));
  }
  return [[path, after ?? null]];
}

/** Allows absent historical qualifiers to compare against explicit additions. */
function asFields(value: unknown): Record<string, unknown> {
  return value && typeof value === 'object' ? value as Record<string, unknown> : {};
}
