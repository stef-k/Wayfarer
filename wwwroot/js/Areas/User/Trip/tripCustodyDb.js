import { privateAccount } from './replacementCustody.js';

/** Keep existing records intact. A blocked upgrade never authorizes a write. */
export function openCustody() {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('wayfarer-trip-metadata', 5);
    let blocked = false;
    request.onupgradeneeded = event => {
      const db = request.result;
      if (event.oldVersion === 0) {
        const drafts = db.createObjectStore('drafts', { keyPath: ['account', 'tripId'] });
        drafts.createIndex('account', 'account');
      }
      const lifecycle = db.createObjectStore('lifecycle', { keyPath: ['account', 'operationId'] });
      lifecycle.createIndex('account', 'account');
      db.createObjectStore('lifecycleViews', { keyPath: ['account', 'slot'] });
    };
    request.onsuccess = () => {
      request.result.onversionchange = () => request.result.close();
      if (blocked) request.result.close();
      else resolve(request.result);
    };
    request.onerror = () => reject(request.error);
    request.onblocked = () => {
      blocked = true;
      reject(new Error('Trip draft storage is blocked'));
    };
  });
}

/** Keep the deployment key local to IndexedDB. Run dependent requests in the active
 * request callback and publish the result only once every write has committed.
 * @param {(requests: {
 *   get: <T>(store: string, id: string, apply: (row?: T) => void) => void,
 *   list: <T>(store: string, apply: (rows: T[]) => void) => void,
 *   put: (store: string, row: object) => void,
 *   remove: (store: string, id: string) => void,
 *   result: (value: unknown) => void
 * }) => void} run
 */
export async function custodyTransaction(account, stores, mode, run) {
    if (!account) throw new Error('Trip account unavailable');
    const key = privateAccount(account);
    const db = await openCustody();
    try {
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(stores, mode, { durability: 'strict' });
            let value;
            let failure;
            tx.onabort = () => reject(failure ?? tx.error ?? new Error('Trip draft storage aborted'));
            tx.oncomplete = () => resolve(value);
            const checked = apply => {
                try {
                    if (privateAccount(account)[1] !== key[1]) throw new Error('Trip deployment changed');
                    apply();
                } catch (error) {
                    failure = error;
                    tx.abort();
                }
            };
            const unpack = row => row && { ...row, account };
            checked(() => run({
                get(name, id, apply) {
                    const request = tx.objectStore(name).get([key, id]);
                    request.onsuccess = () => checked(() => apply(unpack(request.result)));
                },
                list(name, apply) {
                    const store = tx.objectStore(name);
                    const request = name === 'lifecycleViews'
                        ? store.getAll(IDBKeyRange.bound([key], [key, []], false, true))
                        : store.index('account').getAll(key);
                    request.onsuccess = () => checked(() => apply(request.result.map(unpack)));
                },
                put: (name, row) => tx.objectStore(name).put({ ...row, account: key }),
                remove: (name, id) => tx.objectStore(name).delete([key, id]),
                result: data => { value = data; }
            }));
        });
    } finally { db.close(); }
}

/** Enumerate one account in one store for recovery lists. */
export const listRows = (account, store) => custodyTransaction(account, store, 'readonly',
    ({ list, result }) => list(store, result));
