import { adoptedDraft } from '../components/metadataDraft';
import type { EditorTripMetadata } from '../types';
import { adoptBases, heldFields, ownerOriginal, CustodyRefusal, type Custody, type SettingsField } from './custody';
import { readOwnerMetadata } from './receiptApi';

/** Re-read the exact mixed save before adoption. Tags and sharing have their own submission and comparison. */
export async function adoptMetadata(view: Custody, current: EditorTripMetadata, endpoint: string,
  field: SettingsField, active: () => boolean): Promise<Custody> {
  const settings = (key: string) => key !== 'tags' && key !== 'shareProgressEnabled';
  const mixed = view.fields.notesHtml && settings(field);
  const keys = mixed ? Object.keys(view.fields).filter(settings) as SettingsField[] : [field];
  const fresh = await readOwnerMetadata(endpoint, view.account, view.tripId);
  if (!active() || fresh.name !== current.name || mixed && current.replacementBase !== fresh.replacementBase ||
      keys.some(key => JSON.stringify(ownerOriginal(current, key)) !== JSON.stringify(ownerOriginal(fresh, key))) ||
      keys.includes('isPublic') && fresh.contributionPolicy !== current.contributionPolicy)
    throw new CustodyRefusal('stale');
  if (keys.some(key => heldFields(view).includes(key))) throw new CustodyRefusal('held');
  const accepted = keys.filter(key => view.review.includes(key)).map(key => {
    const value = view.fields[key];
    if (!value) throw new CustodyRefusal('stale');
    return [key, adoptedDraft(key, value, fresh)];
  });
  if (!accepted.length) throw new CustodyRefusal('stale');
  return adoptBases(view, Object.fromEntries(accepted), active);
}
