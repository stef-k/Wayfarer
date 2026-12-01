import { expect, test, type Page } from '@playwright/test';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';
import { planningIngress } from './planningIngress';

/** Observes the shared durable reservation and its exact newer generation in Chromium. */
function planningCustody(page: Page, tripId: string) {
  return page.evaluate(id => new Promise<{
    attempts: number; generation: number; original: unknown; desired: { entries?: { label?: string }[] } | null;
  }>((resolve, reject) => {
    const root = document.querySelector<HTMLElement>('#trip-editor-app, #trip-metadata-recovery');
    const opened = indexedDB.open('wayfarer-trip-metadata');
    opened.onerror = () => reject(opened.error);
    opened.onsuccess = () => {
      const db = opened.result;
      const read = db.transaction('drafts').objectStore('drafts').get([root?.dataset.accountId, id]);
      read.onerror = () => { db.close(); reject(read.error); };
      read.onsuccess = () => {
        const row = read.result;
        const draft = row?.planning?.drafts[`trip/${id}`];
        resolve({ attempts: row?.structure?.attempts.length ?? 0,
          generation: draft?.generation ?? 0, original: draft?.request.expected.planning ?? null,
          desired: draft?.request.value ?? null });
        db.close();
      };
    };
  }), tripId);
}

test('Planning lost reply keeps newer intent through My Trips and adopts only a fresh comparison', async ({ page, context }) => {
  const { username, password } = loadSharedLayoutConfig();
  const trip = process.env.WAYFARER_E2E_TRIP_ID!;
  const editor = `/api/trips/${trip}/editor`;
  const route = `${editor}/planning/trip/${trip}/receipt`;
  await planningIngress(context, trip);
  await context.route('**/tiles/**', request => request.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);
  await page.goto(`/User/Trip/Edit/${trip}`);
  const form = page.locator('[data-planning]');
  await form.locator('summary').first().click();
  await form.getByRole('button', { name: 'Add date', exact: true }).click();
  await form.locator('input[type=date]').fill('2027-03-02');
  await form.getByText('More', { exact: true }).click();
  const label = form.getByLabel('Label (optional)');
  await label.fill('Committed B');

  const committed = Promise.withResolvers<void>();
  const release = Promise.withResolvers<void>();
  await page.route(`**${route}`, async request => {
    // Preserve the trusted fixture peer on the intercepted first send itself.
    const reply = await request.fetch({ headers: { ...request.request().headers(), 'x-wayfarer-verified-trip-ingress': '5' } });
    expect(reply.status(), await reply.text()).toBe(200);
    expect((await reply.json()).state).toBe('applied');
    committed.resolve();
    await release.promise;
    await request.abort();
  }, { times: 1 });
  const issuance = page.waitForResponse(response => response.url().endsWith(route + '/operations'), { timeout: 10_000 });
  await form.getByRole('button', { name: 'Save planning', exact: true }).click();
  expect((await issuance).status()).toBe(200);
  await committed.promise;
  const submitted = await planningCustody(page, trip);
  expect(submitted.attempts).toBe(1);
  await label.fill('Authored C');
  await expect.poll(() => planningCustody(page, trip)).toMatchObject({
    attempts: 1, original: null, desired: { entries: [{ label: 'Authored C' }] }
  });
  release.resolve();
  await expect(form.getByRole('alert').filter({ hasText: 'Planning save unconfirmed' }).first()).toBeVisible();

  const writes: string[] = [];
  context.on('request', request => {
    if (request.url().includes(editor) && !['GET', 'HEAD'].includes(request.method())) writes.push(request.method());
  });
  await page.goto('/User/Trip');
  const panel = page.getByRole('region', { name: 'Planning recovery', exact: true });
  await panel.getByRole('button', { name: 'Check server', exact: true }).click();
  await expect(panel.getByText('The earlier Trip save was confirmed.', { exact: false })).toBeVisible();
  await expect(panel.getByRole('textbox')).toHaveValue(/Authored C/);
  await expect(panel.getByRole('textbox')).not.toHaveValue(/Committed B/);
  await expect(panel.locator('pre')).toContainText('Committed B');
  const retained = await planningCustody(page, trip);
  expect(retained).toMatchObject({ attempts: 0, original: null, desired: { entries: [{ label: 'Authored C' }] } });
  expect(retained.generation).toBeGreaterThan(submitted.generation);
  await panel.getByRole('button', { name: 'Use current comparison', exact: true }).click();
  await expect.poll(() => planningCustody(page, trip)).toMatchObject({
    attempts: 0, original: { entries: [{ label: 'Committed B' }] }, desired: { entries: [{ label: 'Authored C' }] }
  });
  expect(writes).toEqual([]);
});
