import { adoptedDraft } from '../components/metadataDraft';
import type { EditorTripMetadata } from '../types';
import { absentMetadata, adoptBases, heldFields, notesGroup, ownerOriginal, CustodyRefusal, type Custody, type SettingsField } from './custody';
import { OwnerScopeUnavailable, readOwnerMetadata } from './receiptApi';

/** Re-read the exact mixed save before adoption. Tags and sharing have their own submission and comparison. */
export async function adoptMetadata(view: Custody, current: EditorTripMetadata, endpoint: string,
  field: SettingsField, active: () => boolean): Promise<Custody> {
  const group = notesGroup(view.fields);
  const mixed = group.includes(field);
  const keys = mixed ? group : [field];
  if (!keys.some(key => view.review.includes(key))) throw new CustodyRefusal('stale');
  const fresh = await readOwnerMetadata(endpoint, view.account, view.tripId).catch(async error => {
    if (error instanceof OwnerScopeUnavailable && error.missing && active()) await absentMetadata(view.account, view.tripId);
    throw error;
  });
  if (!active() || fresh.name !== current.name || mixed && current.replacementBase !== fresh.replacementBase ||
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
