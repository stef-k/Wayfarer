import type { Page } from '@playwright/test';
import type { Custody } from '../../../ClientApps/trip-editor/src/recovery/custody';

/** Observe both exact account keys without running any application migration or reconciliation. */
export async function savedTrip(page: Page, tripId: string, subject?: string): Promise<Custody | null> {
  return page.evaluate(({ tripId, subject }) => new Promise<Custody | null>((resolve, reject) => {
    const open = indexedDB.open('wayfarer-trip-metadata');
    open.onerror = () => reject(open.error);
    open.onsuccess = () => {
      const db = open.result;
      const account = subject ?? document.querySelector<HTMLElement>('#trip-editor-app')!.dataset.accountId!;
      const app = new URL(document.documentElement.dataset.applicationRoot!, location.origin).href;
      const tx = db.transaction('drafts');
      const store = tx.objectStore('drafts');
      const older = store.get([account, tripId]);
      const current = store.get([['replacement-1', app, account], tripId]);
      tx.onabort = () => { db.close(); reject(tx.error); };
      tx.oncomplete = () => {
        db.close();
        const a = older.result;
        const b = current.result;
        if (!a || !b) return resolve(b ?? a ?? null);
        const structure = b.structure ?? a.structure;
        resolve({ ...b, account, fields: { ...a.fields, ...b.fields }, review: [...a.review, ...b.review],
          attempts: [...a.attempts.filter((entry: { localHold?: boolean }) => !entry.localHold), ...b.attempts],
          outcomes: { ...a.outcomes, ...b.outcomes },
          structure: structure && { ...structure, drafts: { ...a.structure?.drafts, ...b.structure?.drafts },
            attempts: [...a.structure?.attempts ?? [], ...b.structure?.attempts ?? []] } });
      };
    };
  }), { tripId, subject });
}
