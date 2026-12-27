import { mergeProjections, originApplication, withholdUnknown } from './legacyCustody.js';
/** Upgrades the existing store in one transaction. Existing v1 and v2 records keep their frozen wire identities and generations. */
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

import { partitions, privateAccount, workingSet } from './replacementCustody.js';

const stores = { drafts: 'tripId', lifecycle: 'operationId', lifecycleViews: 'slot' };

/** Read the exact account index, or the bounded compound prefix for unindexed view slots. */
function readRows(tx, name, account) {
    const store = tx.objectStore(name);
    return name === 'lifecycleViews'
        ? store.getAll(IDBKeyRange.bound([account], [account, []], false, true))
        : store.index('account').getAll(account);
}

/** Write only changed records. In particular a read of an unchanged generation has no storage side effects. */
function reconcile(tx, before, after) {
    for (const [name, field] of Object.entries(stores)) {
        const previous = new Map(before[name].map(row => [row[field], row]));
        const store = tx.objectStore(name);
        for (const row of after[name]) {
            if (JSON.stringify(previous.get(row[field])) !== JSON.stringify(row)) store.put(row);
            previous.delete(row[field]);
        }
        for (const row of previous.values()) store.delete([row.account, row[field]]);
    }
}

/** Migration, late legacy writes, revision checks and hold transfer commit together or all abort. */
export async function custodyTransaction(account, change) {
    if (!account) throw new Error('Trip account unavailable');
    const key = privateAccount(account);
    const origin = key[1] === originApplication();
    const db = await openCustody();
    try {
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(Object.keys(stores), 'readwrite', { durability: 'strict' });
            const keys = [key, account];
            const rows = [{}, {}];
            let pending = keys.length * Object.keys(stores).length;
            let result;
            let failure;
            tx.onabort = () => reject(failure ?? tx.error ?? new Error('Trip draft storage aborted'));
            tx.oncomplete = () => resolve(result);
            const finish = () => {
                const before = structuredClone(rows);
                if (privateAccount(account)[1] !== key[1]) throw new Error('Trip deployment changed');
                withholdUnknown(tx, account, rows[1]);
                const prior = origin ? rows[1] : { drafts: [], lifecycle: [], lifecycleViews: [] };
                const work = workingSet(account, rows[0], prior);
                result = change(work);
                const next = partitions(account, work, rows[1].lifecycleViews, key, origin);
                mergeProjections(account, before[0], origin ? before[1] : rows[1], next[1], origin);
                next.forEach((values, i) => reconcile(tx, before[i], values));
            };
            for (const [i, key] of keys.entries()) {
                for (const name of Object.keys(stores)) {
                    const request = readRows(tx, name, key);
                    request.onsuccess = () => {
                        rows[i][name] = request.result;
                        if (--pending) return;
                        try { finish(); }
                        catch (error) { failure = error; tx.abort(); }
                    };
                }
            }
        });
    } finally { db.close(); }
}

/** Older localStorage keys record an origin but no application path. Serialize competing
 * imports for this slot, retaining a changed version separately after an interrupted move.
 */
export async function withholdLocalView(account, slot, legacyKey) {
    const body = localStorage.getItem(legacyKey);
    if (!body) return;
    const db = await openCustody();
    try {
        await new Promise((resolve, reject) => {
            const tx = db.transaction('drafts', 'readwrite', { durability: 'strict' });
            tx.oncomplete = () => resolve();
            tx.onabort = () => reject(tx.error);
            const store = tx.objectStore('drafts');
            const key = [['unassigned-1', account], slot];
            const request = store.get(key);
            request.onsuccess = () => {
                const prior = request.result;
                if (prior?.body !== body) store.put({ account: key[0], tripId: slot, body,
                    earlier: prior ? [...prior.earlier, prior.body] : [] });
            };
        });
        if (localStorage.getItem(legacyKey) === body) localStorage.removeItem(legacyKey);
    } finally { db.close(); }
}
