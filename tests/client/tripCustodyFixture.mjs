/** IndexedDB fixture for mounted owners, staging writes until the entire transaction succeeds. */
export function tripCustodyFixture() {
  const records = new Map();
  const keyOf = key => JSON.stringify(key);
  const keyFor = (name, row) => [row.account, name === 'drafts' ? row.tripId : name === 'lifecycle' ? row.operationId : row.slot];
  const getStore = name => {
    if (!records.has(name)) records.set(name, new Map());
    return records.get(name);
  };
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
            get: key => read(() => rows.get(keyOf(key))),
            index: () => ({ getAll: account => read(() => [...rows.values()].filter(row => row.account === account)) }),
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
        for (const write of staged) { write(); writes++; }
        tx.oncomplete?.();
      });
      return tx;
    }
  };

  return {
    indexedDB: { open() {
      const request = { result: connection };
      queueMicrotask(() => request.onsuccess());
      return request;
    } },
    seed: row => getStore('drafts').set(keyOf([row.account, row.tripId]), structuredClone(row)),
    read: (account, trip) => structuredClone(getStore('drafts').get(keyOf([account, trip]))),
    attempts: () => structuredClone([...getStore('lifecycle').values()]),
    get writes() { return writes; },
    get transactions() { return transactions; }
  };
}
