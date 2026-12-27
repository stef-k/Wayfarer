import { adoptedDraft } from '../components/metadataDraft';
import type { EditorTripMetadata } from '../types';
import { absentMetadata, adoptBases, heldFields, notesGroup, ownerOriginal, CustodyRefusal, type Custody, type SettingsField } from './custody';
import { OwnerScopeUnavailable, readOwnerMetadata } from './receiptApi';

/** Match a comparison button to its submission, including siblings with unchanged originals. */
function participants(view: Custody, field: SettingsField): SettingsField[] {
  const group = notesGroup(view.fields);
  return group.includes(field) ? group : [field];
}

/** Re-read the exact mixed save before adoption. Tags and sharing have their own submission and comparison. */
export async function adoptMetadata(view: Custody, current: EditorTripMetadata, endpoint: string,
  field: SettingsField, active: () => boolean, displayed = view): Promise<Custody> {
  const keys = participants(view, field);
  // Draining local writes must never transfer a click to a different proposal.
  if (keys.length !== participants(displayed, field).length ||
      keys.some(key => view.fields[key]?.generation !== displayed.fields[key]?.generation))
    throw new CustodyRefusal('review');
  if (!keys.some(key => view.review.includes(key))) throw new CustodyRefusal('stale');
  const fresh = await readOwnerMetadata(endpoint, view.account, view.tripId).catch(async error => {
    if (error instanceof OwnerScopeUnavailable && error.missing && active()) await absentMetadata(view.account, view.tripId);
    throw error;
  });
  if (!active() || fresh.name !== current.name || keys.includes('notesHtml') && current.replacementBase !== fresh.replacementBase ||
      keys.some(key => JSON.stringify(ownerOriginal(current, key)) !== JSON.stringify(ownerOriginal(fresh, key))) ||
      keys.includes('isPublic') && fresh.contributionPolicy !== current.contributionPolicy)
    throw new CustodyRefusal('stale');
  if (keys.some(key => heldFields(view).includes(key))) throw new CustodyRefusal('held');
  const accepted = keys.map(key => {
    const value = view.fields[key];
    if (!value) throw new CustodyRefusal('stale');
    return [key, adoptedDraft(key, value, fresh)];
  });
  return adoptBases(view, Object.fromEntries(accepted), active);
}
