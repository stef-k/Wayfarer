import { captureLifecycleScopes } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';
import { selectedReuse, validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { message } from '../../../../wwwroot/js/localization/messages.js';
import { buildAction, copy, reviewAgainstCurrent } from './compositionModel';
import type { ReviewDraft, Workspace } from './compositionTypes';
import { selectionEffects } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import type { Action, ActionItem } from './compositionTypes';

/** Checks the frozen destination effects and, for live copy, selected owned source material. */
export function compositionPlanningScopes(destination: string, action: Action, ownedSource?: string): [string, string[]][] {
  const destinationEffects = new Set<string>(selectionEffects(action));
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
  if (ownedSource === destination) scopes[0][1] = [...new Set([...destinationEffects, ...sourceEffects])];
  else if (ownedSource) scopes.push([ownedSource, [...sourceEffects]]);
  return scopes.filter(([, effects]) => effects.length > 0);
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

/** Bind only effective destination choices, including selected children and their parents. */
export async function selectionRevision(account: string, workspace: Workspace, draft: ReviewDraft, refreshing = false) {
  const local = copy(draft);
  if (refreshing) reviewAgainstCurrent(workspace, local);
  const action = buildAction(workspace, local);
  if (!selectedReuse(action).length) return undefined;
  if (!validBase(action.replacementBase) || workspace.replacementBase !== action.replacementBase) throw changedSelection();
  const scopes = compositionPlanningScopes(workspace.tripId, action);
  const stamp = await captureLifecycleScopes(account, scopes).catch(() => { throw changedSelection(); });
  return { stamp, intent: JSON.stringify(action) };
}

/** A comparison is invalid after input, membership, overlapping operations or the destination changes. */
export function requireSelection(before: ReviewDraft['approval'], after: ReviewDraft['approval']): void {
  if (JSON.stringify(before) !== JSON.stringify(after)) throw changedSelection();
}

export function changedSelection() {
  return new Error(message('Editor.ReviewChanged', 'The Trip changed. Review your saved changes before saving.'));
}
