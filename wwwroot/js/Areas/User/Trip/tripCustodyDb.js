/** Upgrades the existing store in one transaction. Existing v1 and v2 records keep their frozen wire identities and generations. */
export function openCustody() {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('wayfarer-trip-metadata', 4);
    let blocked = false;
    request.onupgradeneeded = event => {
      if (event.oldVersion !== 0) return;
      const store = request.result.createObjectStore('drafts', { keyPath: ['account', 'tripId'] });
      store.createIndex('account', 'account');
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
