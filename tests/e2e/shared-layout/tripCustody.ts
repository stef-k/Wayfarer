import type { Page } from '@playwright/test';
import type { Custody } from '../../../ClientApps/trip-editor/src/recovery/custody';

/** Observe the current deployment and account without invoking application code. */
export async function savedTrip(page: Page, tripId: string, subject?: string): Promise<Custody | null> {
  return page.evaluate(({ tripId, subject }) => new Promise<Custody | null>((resolve, reject) => {
    const open = indexedDB.open('wayfarer-trip-metadata');
    open.onerror = () => reject(open.error);
    open.onsuccess = () => {
      const db = open.result;
      const account = subject ?? document.querySelector<HTMLElement>('#trip-editor-app, #trip-metadata-recovery')!.dataset.accountId!;
      const app = new URL(document.documentElement.dataset.applicationRoot!, location.origin).href;
      const tx = db.transaction('drafts');
      const current = tx.objectStore('drafts').get([['trip-custody-1', app, account], tripId]);
      tx.onabort = () => { db.close(); reject(tx.error); };
      tx.oncomplete = () => {
        db.close();
        resolve(current.result ? { ...current.result, account } : null);
      };
    };
  }), { tripId, subject });
}
