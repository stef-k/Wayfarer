import { expect, test, type Page } from '@playwright/test';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Reads the real shared IndexedDB slot without changing the submitted generation. */
async function segmentCustody(page: Page, tripId: string, id: string) {
  return page.evaluate(({ tripId, id }) => new Promise<{
    generation: number; payload: unknown; attempts: number;
  }>((resolve, reject) => {
    const request = indexedDB.open('wayfarer-trip-metadata', 4);
    request.onerror = () => reject(request.error);
    request.onsuccess = () => {
      const db = request.result;
      const account = document.querySelector<HTMLElement>('#trip-editor-app')?.dataset.accountId;
      const read = db.transaction('drafts').objectStore('drafts').get([account!, tripId]);
      read.onerror = () => { db.close(); reject(read.error); };
      read.onsuccess = () => {
        const structure = read.result?.structure;
        const draft = structure?.drafts[JSON.stringify(['segment-edit', 'segment', id])];
        resolve({ generation: draft?.generation ?? 0, payload: draft?.payload ?? null, attempts: structure?.attempts.length ?? 0 });
        db.close();
      };
    };
  }), { tripId, id });
}

test('Segment reload shows the committed combined receipt and keeps a newer scalar draft', async ({ page, context }, info) => {
  test.setTimeout(75_000);
  const config = loadSharedLayoutConfig();
  const trip = process.env.WAYFARER_E2E_TRIP_ID!;
  const endpoint = `/api/trips/${trip}/editor`;
  // The normal app only trusts the designated loopback peer for this authenticated browser fixture.
  await context.route(`**${endpoint}`, route => route.fallback({
    headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '4' }
  }));
  await context.route('**/tiles/**', route => route.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);
  const owner = page.waitForResponse(response => new URL(response.url()).pathname === endpoint);
  await page.goto(`/User/Trip/Edit/${trip}`);
  expect((await owner).headers()['x-wayfarer-trip-dispatch']).toBe('4');
  const title = page.locator('[data-segment-field="title"]');
  const mode = page.locator('[data-segment-field="mode"]');
  const save = page.getByRole('button', { name: 'Save Segment', exact: true });
  await page.getByRole('button', { name: 'Add Segment', exact: true }).click();
  await title.fill('Receipt test Segment');
  const creation = page.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/segments/receipt'), { timeout: 10_000 });
  await save.click();
  const created = await creation.catch(async () => {
    throw new Error(await page.locator('#segment-route-work-error').textContent({ timeout: 2_000 }) ?? 'Missing Segment creation request.');
  });
  expect(created.status(), await created.text()).toBe(200);
  const id = (await created.json()).result.segment.id as string;
  await expect(save).toBeEnabled();
  const other = await context.newPage();
  await other.goto(`/User/Trip/Edit/${trip}`);
  await other.locator(`[data-segment-id="${id}"] .trip-editor-list-button`).click();
  await expect(other.locator('[data-segment-field="title"]')).toHaveValue('Receipt test Segment');
  await page.bringToFront();
  await mode.selectOption('walk');
  await title.fill('Committed combined edit');

  const committed = Promise.withResolvers<void>();
  const release = Promise.withResolvers<void>();
  const path = `${endpoint}/segments/${id}/receipt`;
  await page.route(`**${path}`, async route => {
    const response = await route.fetch();
    expect(response.status(), await response.text()).toBe(200);
    expect((await response.json()).state).toBe('applied');
    committed.resolve();
    await release.promise;
    await route.abort();
  }, { times: 1 });
  await save.click();
  await committed.promise;
  const submitted = await segmentCustody(page, trip, id);
  expect(submitted.attempts).toBe(1);
  await other.bringToFront();
  const otherRecovery = other.getByRole('region', { name: 'Trip save recovery' });
  await otherRecovery.getByText('Retained draft', { exact: false }).click();
  // Frees only the old local draft slot. The committed invocation remains held until receipt recovery.
  await otherRecovery.getByRole('button', { name: 'Discard local draft', exact: true }).click();
  await other.locator('[data-segment-field="title"]').fill('Newer scalar intent');
  await expect.poll(() => segmentCustody(page, trip, id)).toMatchObject({
    payload: { expected: { title: 'Receipt test Segment' }, changes: { title: 'Newer scalar intent' } }, attempts: 1
  });
  release.resolve();

  await page.reload();
  const recovery = page.getByRole('region', { name: 'Trip save recovery' });
  const writes: string[] = [];
  context.on('request', request => {
    if (new URL(request.url()).pathname.startsWith(endpoint) && !['GET', 'HEAD'].includes(request.method()))
      writes.push(request.method());
  });
  await recovery.getByRole('button', { name: 'Check server', exact: true }).click();
  await expect(recovery.getByText('The earlier Trip save was confirmed.', { exact: false })).toBeVisible();
  // History is displayed first. The fresh owner read and its IndexedDB settlement are separate asynchronous steps.
  await expect.poll(async () => (await segmentCustody(page, trip, id)).attempts).toBe(0);
  const recovered = await segmentCustody(page, trip, id);
  expect(recovered).toMatchObject({ payload: { expected: { title: 'Receipt test Segment' }, changes: { title: 'Newer scalar intent' } }, attempts: 0 });
  expect(recovered.generation).toBeGreaterThan(submitted.generation);
  await recovery.getByText('Retained draft', { exact: false }).click();
  await expect(recovery.locator('pre')).toContainText('Newer scalar intent');
  await expect(recovery.locator('[data-structure-current-segment]').filter({ hasText: 'Committed combined edit' }).first()).toBeVisible();
  expect(writes).toEqual([]);
  expect(await recovery.evaluate(element => getComputedStyle(element).borderTopStyle)).toBe('solid');
  await page.screenshot({ path: process.env.WAYFARER_SEGMENT_SCREENSHOT ?? info.outputPath('segment-recovery.png'), fullPage: true });
});
