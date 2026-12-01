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
