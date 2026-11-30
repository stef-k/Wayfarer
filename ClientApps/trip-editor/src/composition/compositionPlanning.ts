import { planningPreflightMessage, requirePlanningPreflight } from '../../../../wwwroot/js/Areas/User/Trip/planningPreflight.js';
import type { Action, ActionItem } from './compositionTypes';

/** A local refusal never changes the composition's unknown-outcome state. */
export class CompositionPlanningHeld extends Error {
  constructor() { super(planningPreflightMessage()); }
}

/** Checks the frozen destination effects and, for live copy, selected owned source material. */
export async function checkCompositionPlanning(account: string, destination: string, action: Action,
  current: () => boolean, ownedSource?: string): Promise<void> {
  const destinationEffects = new Set<string>();
  const sourceEffects = new Set<string>();
  const items = action.items.flatMap(item => [item, ...(item.children ?? [])]);
  for (const item of items) {
    for (const effect of destinationPlanning(item)) destinationEffects.add(effect);
    if (ownedSource) {
      sourceEffects.add(`planning-${item.kind}/${item.sourceId}`);
      for (const anchor of item.anchors ?? []) sourceEffects.add(`planning-place/${anchor.sourceId}`);
    }
  }
  const scopes: [string, string[]][] = [[destination, [...destinationEffects]]];
  if (ownedSource) scopes.push([ownedSource, [...sourceEffects]]);
  try { await requirePlanningPreflight(account, scopes, current); }
  catch { throw new CompositionPlanningHeld(); }
}

/** Deletion previews can include moved children and touched Segments not named in the item. */
function destinationPlanning(item: ActionItem): string[] {
  const id = item.destinationId;
  if (!id || item.decision === 'skip') return [];
  if (item.decision !== 'remove') return item.fields?.planning && item.fields.planning.operation !== 'keep'
    ? [`planning-${item.kind}/${id}`] : [];
  switch (item.kind) {
    case 'region': return [`planning-region/${id}`, 'planning-place/*', 'planning-area/*', 'planning-segment/*'];
    case 'place': return [`planning-place/${id}`, 'planning-region/*', 'planning-segment/*'];
    default: return [`planning-${item.kind}/${id}`];
  }
}
