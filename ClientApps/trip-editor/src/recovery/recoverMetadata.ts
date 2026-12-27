import { adoptedDraft } from '../components/metadataDraft';
import type { InjectionKey, Ref } from 'vue';
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import type { EditorTripMetadata } from '../types';
import { adoptBases, heldFields, ownerOriginal, CustodyRefusal, readCustody, reconcile, remember, type Custody, type SettingsField } from './custody';
import { contract, lookupAttempt, OwnerScopeUnavailable, readOwnerMetadata, type TerminalState } from './receiptApi';

/** Identifies the authenticated Editor bootstrap independently of the Trip graph. */
export const metadataAccount: InjectionKey<string> = Symbol('trip-metadata-account');
/** Clears the mounted graph if a fresh recovery read confirms the owner scope is gone. */
export const metadataWorkspaceError: InjectionKey<Ref<string | null>> = Symbol('trip-metadata-workspace-error');
export type Recovery = { row: Custody; current: EditorTripMetadata | null; inaccessible?: boolean; settled?: TerminalState[] };
type CompleteRecovery = (settle: () => Promise<Recovery>, beforeSettlement?: number) => Promise<Recovery>;

/** Resolves through read-only routes, then lets the caller serialize final settlement and projection. */
export async function recoverMetadata(account: string, tripId: string, endpoint: string,
  complete: CompleteRecovery = settle => settle()): Promise<Recovery> {
  let row = await readCustody(account, tripId);
  for (const attempt of row.attempts) {
    if (row.outcomes[attempt.permit.operationId]) continue;
    const evidence = await lookupAttempt(endpoint, attempt).catch(() => null);
    if (evidence) row = await remember(row, attempt, evidence);
  }
  // A tab may publish a newer generation while the owner request is in flight.
  for (let read = 0; read < 3; read++) {
    row = await readCustody(account, tripId);
    if (!Object.keys(row.fields).length && !row.attempts.length)
      return complete(async () => ({ row, current: null }));
    let current: EditorTripMetadata;
    try {
      const legacy = row.attempts.length > 0 && row.attempts.every(attempt => attempt.permit.contract === contract)
        && Object.keys(row.fields).every(field => field === 'name' || field === 'notesHtml');
      current = await readOwnerMetadata(endpoint, account, tripId, legacy);
    } catch (error) {
      return complete(async () =>
        ({ row: await readCustody(account, tripId), current: null, inaccessible: error instanceof OwnerScopeUnavailable }));
    }
    try {
      return await complete(async () => ({ ...await reconcile(row, current), current }), row.generation);
    } catch (error) {
      if (!(error instanceof CustodyRefusal) || error.reason !== 'stale') throw error;
    }
  }
  return complete(async () => ({ row: await readCustody(account, tripId), current: null }));
}

/** Presents the historical result separately from the current comparison values. */
export function receiptStatus(state: TerminalState): string {
  switch (state) {
    case 'applied': return localize('Editor.ReceiptApplied', 'The earlier Trip save was confirmed.');
    case 'checkedNoOp': return localize('Editor.ReceiptNoOp', 'The earlier save confirmed those values were already saved.');
    case 'terminalUnapplied': return localize('Editor.ReceiptUnapplied', 'The earlier save was refused. Review the current values before saving again.');
    case 'retired': return localize('Editor.ReceiptRetired', 'The earlier save can no longer run. Its historical result is unavailable.');
  }
}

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
  return adoptBases(view, Object.fromEntries(accepted));
}
