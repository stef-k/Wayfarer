import { expect, test, type Route } from '@playwright/test';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

test('Active Trip retains a timed-out Set across reload and surfaces pending changes across tabs', async ({ context, page }) => {
  const config = loadSharedLayoutConfig();
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
  const path = '/api/web/trips/active';
  const live = await page.request.get(path);
  expect(live.status()).toBe(200);
  const headers = { 'X-Wayfarer-Account': live.headers()['x-wayfarer-account'] };
  const makeTrip = (name: string) => ({ id: crypto.randomUUID(), tripInstanceId: crypto.randomUUID(), name });
  const a = { revision: 'r-a', trip: makeTrip('Coast A') };
  const c = { revision: 'r-c', trip: makeTrip('Coast C') };
  let current = a;
  let settled = false;
  let permit: { operationId: string; requestDigest: string };
  let atCommit: typeof a;
  let puts = 0;
  let lookups = 0;
  const held = new Set<string>();
  const network = Promise.withResolvers<void>();
  let holdFirstTab = false;
  // Keep both recovery responses unresolved so only the storage event can explain the display.
  const hold = async (route: Route, kind: string) => {
    if (!holdFirstTab || route.request().frame().page() !== page) return;
    held.add(kind);
    await network.promise;
  };
  // Route the delayed transport at the real mounted My Trips control. Issuance and picker remain live.
  await context.route('**' + path + '/operations', async route => {
    const reply = await route.fetch();
    permit = await reply.json();
    await route.fulfill({ response: reply });
  });
  await context.route('**' + path, async route => {
    if (route.request().method() === 'GET') {
      await hold(route, 'current');
      return route.fulfill({ headers, json: current });
    }
    const body = route.request().postDataJSON();
    atCommit = { revision: 'r-b', trip: { ...body.trip, name: 'Historic B' } };
    puts++;
    return route.abort('timedout');
  });
  await context.route('**' + path + '/operations/*', async route => {
    await hold(route, 'lookup');
    lookups++;
    return route.fulfill({ json: { operationId: permit.operationId, requestDigest: permit.requestDigest,
      state: settled ? 'applied' : 'unobserved', code: null, selectionAtCommit: settled ? atCommit : null } });
  });
  await page.goto('/User/Trip');
  const panel = page.locator('#active-trip');
  await expect(panel.locator('[data-current]')).toHaveText('Coast A');
  const pick = page.locator('[data-select-active-trip]').first();
  const b = await pick.getAttribute('data-name');
  await pick.click();
  await expect(panel.locator('[data-pending]')).toContainText('Change pending: ' + b);
  await expect(panel.locator('[data-current]')).toHaveText('Last checked: Coast A');
  await page.reload();
  await expect(panel.locator('[data-pending]')).toContainText('Change pending: ' + b);
  await expect(panel.getByRole('button', { name: 'Retry this change' })).toBeVisible();
  await expect(panel.locator('[data-current]')).toHaveText('Last checked: Coast A');
  expect(lookups).toBeGreaterThan(0);
  current = c;
  await panel.locator('[data-refresh]').click();
  await expect(panel.locator('[data-current]')).toHaveText('Last checked: Coast C');
  settled = true;
  await panel.locator('[data-refresh]').click();
  await expect(panel.locator('[data-pending]')).toBeEmpty();
  await expect(panel.locator('[data-current]')).toHaveText('Coast C');
  expect(puts).toBe(1);

  const other = await context.newPage();
  await other.goto('/User/Trip');
  await expect(other.locator('#active-trip [data-current]')).toHaveText('Coast C');
  settled = false;
  holdFirstTab = true;
  try {
    await other.locator('[data-select-active-trip]').first().click();
    await expect.poll(() => held.size).toBe(2);
    expect(await panel.locator('[data-current]').textContent()).toBe('Last checked: Coast C');
    expect(await panel.locator('[data-pending]').textContent()).toContain('Change pending: ' + b);
  } finally { network.resolve(); }
});
