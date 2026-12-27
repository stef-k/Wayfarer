import { workingSet } from '../../wwwroot/js/Areas/User/Trip/replacementCustody.js';

/** IndexedDB fixture for mounted owners, staging writes until the entire transaction succeeds. */
export function tripCustodyFixture() {
  // Compound account keys use IndexedDB value equality, including the bounded view prefix.
  globalThis.IDBKeyRange ??= { bound: lower => ({ lower }) };
  const records = new Map();
  const keyOf = key => JSON.stringify(key);
  const keyFor = (name, row) => [row.account, name === 'drafts' ? row.tripId : name === 'lifecycle' ? row.operationId : row.slot];
  const getStore = name => {
    if (!records.has(name)) records.set(name, new Map());
    return records.get(name);
  };
  let failCommit = false;
  let transactions = 0;
  let writes = 0;
  const connection = {
    close() {},
    transaction(_store, mode) {
      let aborted = false;
      const pending = [];
      const staged = [];
      const read = select => {
        const request = {};
        pending.push(() => { request.result = structuredClone(select()); request.onsuccess?.(); });
        return request;
      };
      const change = apply => {
        if (mode !== 'readwrite') throw new Error('Readonly custody was written');
        staged.push(apply);
      };
      const tx = {
        abort() {
          if (aborted) return;
          aborted = true;
          queueMicrotask(() => tx.onabort?.());
        },
        objectStore(name = 'drafts') {
          const rows = getStore(name);
          const put = row => change(() => rows.set(keyOf(keyFor(name, row)), structuredClone(row)));
          return {
            getAll: range => read(() => [...rows.values()].filter(row => keyOf(row.account) === keyOf(range.lower[0]))),
            get: key => read(() => rows.get(keyOf(key))),
            index: () => ({ getAll: account => read(() => [...rows.values()].filter(row => keyOf(row.account) === keyOf(account))) }),
            add: put, put,
            delete: key => change(() => rows.delete(keyOf(key)))
          };
        }
      };
      transactions++;
      queueMicrotask(() => {
        for (const work of pending) {
          if (aborted) return;
          work();
        }
        if (aborted) return;
        if (failCommit) { failCommit = false; tx.abort(); return; }
        for (const write of staged) { write(); writes++; }
        tx.oncomplete?.();
      });
      return tx;
    }
  };

  return {
    abortNext: () => { failCommit = true; },
    indexedDB: { open() {
      const request = { result: connection };
      queueMicrotask(() => request.onsuccess());
      return request;
    } },
    // Complete partial overlap fixtures with the persisted row shape read by migration.
    seed: row => {
      const current = structuredClone({ generation: 0, fields: {}, review: [], attempts: [], outcomes: {}, ...row });
      if (current.structure) {
        current.structure.drafts ??= {};
        current.structure.outcomes ??= {};
        for (const attempt of current.structure.attempts) {
          attempt.permit ??= { kind: 'region-order', operationId: crypto.randomUUID() };
          attempt.body ??= '{}';
        }
      }
      getStore('drafts').set(keyOf([row.account, row.tripId]), current);
    },
    // Unassigned data is intentionally inaccessible to ordinary recovery queries.
    unassigned: account => structuredClone([...getStore('drafts').values()]
      .filter(row => keyOf(row.account) === keyOf(['unassigned-1', account]))),
    legacy: (account, trip) => structuredClone(getStore('drafts').get(keyOf([account, trip]))),
    read: (account, trip) => {
      const partition = match => ({ lifecycle: [], lifecycleViews: [],
        drafts: structuredClone([...getStore('drafts').values()].filter(row => row.tripId === trip && match(row.account))) });
      return workingSet(account, partition(key => Array.isArray(key) && key[2] === account),
        partition(key => key === account)).trips.get(trip);
    },
    attempts: () => structuredClone([...getStore('lifecycle').values()]),
    get writes() { return writes; },
    get transactions() { return transactions; }
  };
}
