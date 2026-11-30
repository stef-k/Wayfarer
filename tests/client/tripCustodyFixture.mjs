/** A narrow IndexedDB fixture for the mounted draft owner and readonly importer preflight. */
export function tripCustodyFixture() {
  const records = new Map();
  const storeKey = (key) => JSON.stringify(key);
  let transactions = 0;
  let writes = 0;
  const connection = {
    close() {},
    transaction(_store, mode) {
      let aborted = false;
      const pending = [];
      const tx = {
        abort() {
          if (aborted) return;
          aborted = true;
          queueMicrotask(() => tx.onabort?.());
        },
        objectStore() {
          return {
            get(key) {
              const request = {};
              pending.push(() => {
                request.result = structuredClone(records.get(storeKey(key)));
                request.onsuccess?.();
              });
              return request;
            },
            put(row) {
              if (mode !== 'readwrite') throw new Error('Readonly custody was written');
              writes++;
              records.set(storeKey([row.account, row.tripId]), structuredClone(row));
            }
          };
        }
      };
      transactions++;
      queueMicrotask(() => {
        for (const read of pending) {
          if (aborted) return;
          read();
        }
        if (!aborted) tx.oncomplete?.();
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
    seed: row => records.set(storeKey([row.account, row.tripId]), structuredClone(row)),
    read: (account, trip) => structuredClone(records.get(storeKey([account, trip]))),
    get writes() { return writes; },
    get transactions() { return transactions; }
  };
}
