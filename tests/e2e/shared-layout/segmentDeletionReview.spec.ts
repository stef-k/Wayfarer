import { expect, test } from '@playwright/test';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';
/** Cancelling a preview sends no mutation and allows fresh review of the same saved Segment. */
test('Segment deletion obtains a fresh preview after Keep segment', async ({ page, context }) => {
  test.setTimeout(45_000);
  const config = loadSharedLayoutConfig();
  const trip = process.env.WAYFARER_E2E_TRIP_ID!;
  const endpoint = `/api/trips/${trip}/editor`;
  await context.route(`**${endpoint}`, route => route.fallback({ headers: {
    ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '4'
  } }));
  await context.route('**/tiles/**', route => route.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);
  const owner = page.waitForResponse(response => new URL(response.url()).pathname === endpoint);
  await page.goto(`/User/Trip/Edit/${trip}`);
  expect((await owner).headers()['x-wayfarer-trip-dispatch']).toBe('4');
  await page.getByRole('button', { name: 'Add Segment', exact: true }).click();
  await page.locator('[data-segment-field="title"]').fill('Keep this Segment');
  const save = page.getByRole('button', { name: 'Save Segment', exact: true });
  const saved = page.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/segments/receipt'));
  await save.click();
  const response = await saved;
  expect(response.status(), await response.text()).toBe(200);
  const id = (await response.json()).result.segment.id as string;
  await expect(save).toBeEnabled();
  const remove = page.locator(`[data-segment-id="${id}"]`).getByRole('button', { name: 'Delete segment', exact: true }).first();
  const dialog = page.getByRole('dialog', { name: 'Delete segment?' });
  const requests: string[] = [];
  const preview = `${endpoint}/segments/${id}/deletion-preview`;
  const deletion = `${endpoint}/segments/${id}/deletion/receipt`;
  page.on('request', request => {
    const path = new URL(request.url()).pathname;
    if (path === preview) requests.push('preview');
    if (path === deletion + '/operations' && request.method() === 'POST') requests.push('permit');
    if (path === deletion && request.method() === 'DELETE') requests.push('delete');
  });
  await remove.click();
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Keep segment', exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(save).toBeEnabled();
  expect(requests).toEqual(['preview']);

  await remove.click();
  await expect(dialog).toBeVisible();
  expect(requests).toEqual(['preview', 'preview']);
  const deleted = page.waitForResponse(response => response.request().method() === 'DELETE' &&
    new URL(response.url()).pathname === deletion);
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  const outcome = await deleted;
  expect(outcome.status(), await outcome.text()).toBe(200);
  await expect(page.locator(`[data-segment-id="${id}"]`)).toHaveCount(0);
  expect(requests).toEqual(['preview', 'preview', 'permit', 'delete']);
});
