import type { BrowserContext } from '@playwright/test';

/** Drives the authenticated app lane behind the managed harness's trusted fixture peer. */
export async function planningIngress(context: BrowserContext, tripId: string): Promise<void> {
  await context.route('**/.well-known/wayfarer-trip-dispatch', route => route.fulfill({
    status: 200, headers: { 'Cache-Control': 'no-store', 'Content-Type': 'text/plain' },
    body: 'wayfarer-trip-dispatch-5-planning'
  }));
  await context.route(url => url.pathname.startsWith(`/api/trips/${tripId}/editor`), route => route.fallback({
    headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '5' }
  }));
}

/** Seeds the run-owned graph via the same marked route used by the Planning editor. */
export async function seedPlanning(page: import('@playwright/test').Page, input: {
  trip: string; target: { type: string; id: string }; parentId: string; value: unknown;
}): Promise<number> {
  return seedWrite(page, { ...input, createArea: false });
}

/** Create a real Area in the fixture's initially empty Region for repeated Planning entries. */
export async function seedArea(page: import('@playwright/test').Page, trip: string, region: string) {
  const value = { name: 'Garden', notesHtml: null, fillHex: '#123456',
    geometry: { type: 'Polygon', coordinates: [[[23,37],[24,37],[24,38],[23,38],[23,37]]] } };
  return seedWrite(page, { trip, target: { type: 'region', id: region }, parentId: trip, value, createArea: true });
}

/** Bind the exact run-owned request to its authenticated protected route. */
async function seedWrite(page: import('@playwright/test').Page, input: {
  trip: string; target: { type: string; id: string }; parentId: string; value: unknown; createArea: boolean;
}) {
  return page.evaluate(async ({ trip, target, parentId, value, createArea }) => {
    const token = document.querySelector<HTMLInputElement>('input[name=__RequestVerificationToken]')!.value;
    const account = document.querySelector<HTMLElement>('#trip-editor-app, #trip-metadata-recovery')!.dataset.accountId!;
    const contract = createArea ? 'trip-region-place-area-receipt-1' : 'trip-planning-receipt-1';
    const comparison = createArea ? null : await (await fetch(`/api/trips/${trip}/editor`,
      { headers: { 'X-Wayfarer-Trip-Replacement': '1' } })).json();
    const body = JSON.stringify(createArea ? { receiptContract: contract, expected: { areas: [] }, value }
      : { receiptContract: contract, replacementBase: comparison.replacementBase, expected: { parentId, planning: null }, operation: 'set', value });
    const frames = [contract, createArea ? 'area-create' : 'planning-save', 'web', account, trip, target.type, target.id, body]
      .map(frame => new TextEncoder().encode(frame));
    const bytes = new Uint8Array(frames.reduce((total, frame) => total + frame.length + 4, 0));
    let offset = 0;
    for (const frame of frames) {
      new DataView(bytes.buffer).setUint32(offset, frame.length);
      bytes.set(frame, offset + 4);
      offset += 4 + frame.length;
    }
    const hash = Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes)), byte => byte.toString(16).padStart(2, '0')).join('');
    const route = createArea ? `/api/trips/${trip}/editor/regions/${target.id}/areas/receipt`
      : `/api/trips/${trip}/editor/planning/${target.type}/${target.id}/receipt`;
    const headers = { 'Content-Type': 'application/json', RequestVerificationToken: token };
    const issuance = await fetch(route + '/operations', { method: 'POST', headers, body: JSON.stringify({ contract, requestDigest: 'sha256:' + hash, ...createArea ? {} : { replacementCheck: 1 } }) });
    if (issuance.status !== 200) return issuance.status;
    const permit = await issuance.json();
    if (!createArea && permit.replacementCheck !== 1) throw new Error('Missing replacement capability');
    return (await fetch(route, { method: createArea ? 'POST' : 'PATCH', headers: { ...headers, 'X-Wayfarer-Trip-Attempt': permit.proof }, body })).status;
  }, input);
}
