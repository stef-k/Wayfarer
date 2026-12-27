import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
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
      const app = new URL(document.documentElement.dataset.applicationRoot!, location.origin).href;
      const read = db.transaction('drafts').objectStore('drafts').get([['replacement-1', app, root?.dataset.accountId], id]);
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
  const notes = page.locator('#trip-editor-metadata-form').getByRole('textbox', { name: 'Notes', exact: true });
  await notes.fill('Keep this second draft');
  const form = page.locator('[data-planning]');
  await form.locator('summary').first().click();
  await form.getByRole('button', { name: 'Add date', exact: true }).click();
  await form.locator('input[type=date]').fill('2027-03-02');
  await form.getByText('More', { exact: true }).click();
  const label = form.getByLabel('Label (optional)');
  await label.fill('Committed B');
  await form.getByRole('button', { name: 'Add another date' }).click();
  await form.locator('input[type=date]').last().fill('2027-03-05');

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
  const issued = await issuance.catch(async error => {
    throw new Error(await form.getByRole('alert').allTextContents().then(messages => messages.join(' ')), { cause: error });
  });
  expect(issued.status()).toBe(200);
  await committed.promise;
  const submitted = await planningCustody(page, trip);
  expect(submitted.attempts).toBe(1);
  await form.getByRole('button', { name: 'Remove entry' }).last().click();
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
  const review = page.getByRole('button', { name: 'Review changes', exact: true });
  await review.click();
  await expect(page.getByText('Keep this second draft', { exact: false }).first()).toBeVisible();
  await page.getByRole('button', { name: 'Later', exact: true }).click();
  await page.reload();
  await review.click();
  const panel = page.getByRole('region', { name: 'Planning recovery', exact: true });
  await panel.getByRole('button', { name: 'Check server', exact: true }).click();
  await expect(panel.getByText('The earlier Trip save was confirmed.', { exact: false })).toBeVisible();
  await expect(panel.getByRole('textbox')).toHaveValue(/Date 1 · Authored C/);
  await expect(panel.getByRole('textbox')).not.toHaveValue(/[{[]/);
  await expect(panel.getByRole('textbox')).not.toHaveValue(/Committed B/);
  const comparison = panel.locator('[data-planning-comparison]');
  await expect(comparison).toContainText('Committed B');
  await expect(comparison).toContainText('Saving will remove this entry.');
  const evidence = process.env.WAYFARER_REPLACEMENT_EVIDENCE;
  if (evidence) {
    await comparison.scrollIntoViewIfNeeded();
    const layout = await comparison.evaluate(el => ({ width: el.clientWidth, height: el.clientHeight,
      font: getComputedStyle(el).fontFamily, language: document.documentElement.lang,
      viewport: [innerWidth, innerHeight], route: location.pathname, overflow: el.scrollWidth > el.clientWidth }));
    expect(layout.width).toBeGreaterThan(240);
    expect(layout.overflow).toBe(false);
    writeFileSync(join(evidence, 'layout.json'), JSON.stringify(layout));
    await page.screenshot({ path: join(evidence, 'planning.png') });
  }
  const retained = await planningCustody(page, trip);
  expect(retained).toMatchObject({ attempts: 0, original: null, desired: { entries: [{ label: 'Authored C' }] } });
  expect(retained.generation).toBeGreaterThan(submitted.generation);
  await panel.getByRole('button', { name: 'Use this comparison', exact: true }).click();
  await expect.poll(() => planningCustody(page, trip)).toMatchObject({
    attempts: 0, original: { entries: [{ label: 'Committed B' }, { when: { form: 'at' } }] }, desired: { entries: [{ label: 'Authored C' }] }
  });
  expect(writes).toEqual([]);
  if (evidence) {
    rotateManagedFixture(trip);
    const save = panel.getByRole('button', { name: 'Save', exact: true });
    const adopt = panel.getByRole('button', { name: 'Use this comparison', exact: true });
    await save.click();
    await expect(adopt).toBeVisible();
    await expect(panel).toContainText('This Trip was replaced.');
    await adopt.click();
    await expect(save).toBeVisible();
    expect(writes).toEqual([]);
    await save.click();
    await expect.poll(async () => (await planningCustody(page, trip)).generation).toBe(0);
    expect(writes).toEqual(['POST', 'PATCH']);
    const persisted = await page.evaluate(async url => (await (await fetch(url)).json()).metadata, editor);
    expect(persisted.planning.entries.map((entry: { label: string }) => entry.label)).toEqual(['Authored C']);
    writeFileSync(join(evidence, 'save.json'), JSON.stringify({ writes, planning: persisted.planning, notes: persisted.notesHtml }));
    expect(persisted.notesHtml ?? '').not.toContain('Keep this second draft');
    await expect(page.getByText('Keep this second draft', { exact: false }).first()).toBeVisible();
  }
});

/** Opt-in local qualification rotates only the run-owned fixture. Routed Upsert is covered in PostgreSQL tests. */
function rotateManagedFixture(trip: string): void {
  const run = process.env.WAYFARER_E2E_RUN_ID!;
  if (process.env.PGDATABASE !== 'wayfarer_import_tests' || !process.env.PGHOST?.startsWith('/tmp/') ||
      ![trip, run].every(value => /^[a-f0-9-]{32,36}$/i.test(value))) throw new Error('Expected private managed fixture');
  const query = `UPDATE "Trips" SET "ReplacementId"=gen_random_uuid()
    WHERE "Id"='${trip}' AND "UserId"='browser-layout-${run}' RETURNING "Id"`;
  expect(execFileSync('psql', ['-XAtq', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()).toBe(trip);
}

/** Use the actual preceding production My Trips entry and its relative Vite chunks in the same profile. */
test('Retained My Trips cannot display new protected content after a session change', async ({ context, page }) => {
  const previous = process.env.WAYFARER_PREVIOUS_VITE;
  test.skip(!previous, 'Requires the preserved previous production bundle');
  const { username, password } = loadSharedLayoutConfig();
  const trip = process.env.WAYFARER_E2E_TRIP_ID!;
  await planningIngress(context, trip);
  await context.route('**/tiles/**', route => route.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
    page.getByRole('button', { name: 'Log in' }).click()]);
  const old = await context.newPage();
  const entry = 'ClientApps/trip-editor/src/recovery/myTrips.ts';
  const manifest = JSON.parse(readFileSync(join(previous!, 'manifest.json'), 'utf8'));
  const headers = { 'Access-Control-Allow-Origin': '*' };
  await old.route('**/' + entry, route => route.fulfill({ headers, contentType: 'text/javascript',
    body: `import "/vite/trip-editor/${manifest[entry].file}"` }));
  await old.route('**/vite/trip-editor/assets/*', route => route.fulfill({ headers, contentType: 'text/javascript',
    path: join(previous!, 'assets', new URL(route.request().url()).pathname.split('/').at(-1)!) }));
  // Use the preceding writer and its actual dependencies, with the same profile as both bundles.
  const scripts = join(previous!, '../../js');
  await old.route('**/__previous/js/**', route => {
    const file = join(scripts, new URL(route.request().url()).pathname.split('/__previous/js/')[1]);
    return file.startsWith(scripts + '/') && file.endsWith('.js')
      ? route.fulfill({ contentType: 'text/javascript', path: file }) : route.abort();
  });
  await old.bringToFront();
  await old.goto('/User/Trip');
  await expect(old.locator('#trip-metadata-recovery')).toHaveAttribute('data-v-app', '');
  const source = '11111111-2222-4333-8444-555555555555';
  expect(await previousCopy(old, source, trip, true)).toEqual({ permits: 1, writes: 1, outcome: 'unknown' });
  await page.bringToFront();
  await page.goto(`/User/Trip/Edit/${trip}`);
  const notes = page.locator('#trip-editor-metadata-form').getByRole('textbox', { name: 'Notes', exact: true });
  // Wait for durable recovery to finish before entering text into the mounted rich editor.
  await expect(page.locator('#trip-editor-metadata-form')).toHaveJSProperty('inert', false);
  await notes.fill('Private harbour draft');
  await expect(notes).toContainText('Private harbour draft');
  await expect.poll(() => page.evaluate(async id => {
    const db = await new Promise<IDBDatabase>(resolve => {
      const open = indexedDB.open('wayfarer-trip-metadata');
      open.onsuccess = () => resolve(open.result);
    });
    const rows = await new Promise<unknown[]>(resolve => {
      const read = db.transaction('drafts').objectStore('drafts').getAll();
      read.onsuccess = () => resolve(read.result.filter(row => row.tripId === id));
    });
    db.close();
    return rows.filter(row => JSON.stringify(row).includes('Private harbour draft'))
      .map(row => Array.isArray((row as { account: unknown }).account));
  }, trip)).toEqual([true]);
  await old.bringToFront();
  await old.reload();
  await expect(old.locator('#trip-metadata-recovery')).toHaveAttribute('data-v-app', '');
  await expect(old.locator('body')).not.toContainText('Private harbour draft');
  expect(await previousCopy(old, source, trip, false)).toEqual({ permits: 1, writes: 0, outcome: 'attempt-held' });
  expect(await previousCopy(old, '11111111-2222-4333-8444-555555555556', trip, false))
    .toEqual({ permits: 1, writes: 1, outcome: 'unknown' });
  await page.bringToFront();
  await page.goto('/User/Trip');
  await page.getByRole('button', { name: 'Review changes', exact: true }).click();
  await expect(page.locator('#trip-metadata-recovery')).toContainText('Private harbour draft');
  const session = await context.cookies();
  await context.clearCookies();
  await page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await expect(page.locator('#trip-metadata-recovery')).toBeHidden();
  const other = process.env.SECOND_LAYOUT;
  if (other) {
    expect(other).not.toBe(username);
    const second = await context.newPage();
    await second.goto('/Identity/Account/Login');
    await second.getByLabel('Username').fill(other);
    await second.getByLabel('Password').fill(password);
    await Promise.all([second.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
      second.getByRole('button', { name: 'Log in' }).click()]);
    await second.goto('/User/Trip');
    const root = '#trip-metadata-recovery';
    await expect(second.locator(root)).toHaveAttribute('data-account-id', other);
    await expect(second.locator(root)).toHaveAttribute('data-v-app', '');
    await expect(second.locator('body')).not.toContainText('Private harbour draft');
    await page.bringToFront();
    const check = page.waitForResponse(response => response.url().endsWith('/User/Trip') && response.status() === 200);
    await page.evaluate(() => window.dispatchEvent(new Event('focus')));
    expect(await (await check).text()).toContain(other);
    await expect(page.locator(root)).toBeHidden();
    await expect(page.locator('body')).not.toContainText('Private harbour draft');
    await expect(old.locator('body')).not.toContainText('Private harbour draft');
    await second.close();
    await context.clearCookies();
  }
  await context.addCookies(session);
  await page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await page.getByRole('button', { name: 'Review changes', exact: true }).click();
  await expect(page.locator('#trip-metadata-recovery')).toContainText('Private harbour draft');
  const evidence = process.env.WAYFARER_REPLACEMENT_EVIDENCE;
  if (evidence) {
    writeFileSync(join(evidence, 'sessions.json'), JSON.stringify({ username, other, returned: true }));
    await renderRecovery(page, source, trip, evidence);
  }
});

/** Exercise real legacy reservation and dispatch. Synthetic issuance and lost responses never reach the server. */
function previousCopy(page: Page, source: string, trip: string, mixed: boolean) {
  return page.evaluate(async ({ source, trip, mixed }) => {
    const path = '/__previous/js/Areas/User/Trip/';
    const { submitLifecycle } = await import(path + 'lifecycleClient.js');
    const { lifecycleJson } = await import(path + 'lifecycleWire.js');
    const { persistLifecycleDraft } = await import(path + 'lifecycleCustody.js');
    const account = document.querySelector<HTMLElement>('#trip-metadata-recovery')!.dataset.accountId;
    const draftSlot = 'copy/' + crypto.randomUUID() + '/' + trip;
    const items = [{ kind: 'region', sourceId: crypto.randomUUID(), decision: 'copy', children: mixed ?
      [{ kind: 'place', decision: 'reuse', sourceId: crypto.randomUUID(), destinationId: crypto.randomUUID(),
        fields: { notes: { operation: 'edit', value: 'Unconfirmed earlier note' } } }] : [] }];
    const body = JSON.stringify({ reviewed: { source, destination: trip },
      view: { block: { baseline: { graph: { id: trip } }, items } } });
    const generation = await persistLifecycleDraft(account, draftSlot, undefined, body);
    const input = lifecycleJson('copy', [source, trip], { sourceTripId: source, destinationTripId: trip, items });
    let permits = 0, writes = 0;
    const send = async (url: string, options: { body: string }) => {
      if (url.endsWith('/operations')) {
        permits++;
        return Response.json({ ...JSON.parse(options.body), subjectId: account, adapter: 'web', kind: 'copy',
          operationId: crypto.randomUUID(), executeBeforeUtc: '2099-01-01T00:00:00Z', proof: 'fixture' });
      }
      if (url.endsWith('/write')) writes++;
      throw new Error('Simulate lost reply');
    };
    try {
      await submitLifecycle({ account, token: 'fixture', input, current: () => true,
        generation, draftSlot, resultTripId: trip, send });
    } catch (error) { return { permits, writes, outcome: (error as Error).message }; }
    throw new Error('Unexpected successful transport');
  }, { source, trip, mixed });
}


/** Supply a retained view through the current storage owner without needing an accessible source. */
async function renderRecovery(page: Page, source: string, trip: string, evidence: string) {
  await page.evaluate(async ({ source, trip }) => {
    const path = '/js/Areas/User/Trip/lifecycleCustody.js';
    const { persistLifecycleDraft } = await import(path);
    const account = document.querySelector<HTMLElement>('#trip-metadata-recovery')!.dataset.accountId;
    const items = [{ operation: 'edit', value: '<p>My ferry time is 10:30</p>', fromEmpty: true },
      { operation: 'clear' }, { operation: 'edit', value: 'Withheld inherited material' }]
      .map(notes => ({ kind: 'place', sourceId: crypto.randomUUID(), fields: { notes }, children: [] }));
    const saved = { source, destination: trip, reviewed: { source, destination: trip }, view: {
      block: null, excluded: [{ side: 'b', baseline: { graph: { id: trip } }, items }] } };
    await persistLifecycleDraft(account, 'copy/' + source + '/' + trip, undefined, JSON.stringify(saved));
  }, { source, trip });
  await page.reload();
  await page.getByRole('button', { name: 'Review changes', exact: true }).click();
  const privateText = page.locator('#trip-metadata-recovery textarea[readonly]').filter({ visible: true });
  await expect.poll(() => privateText.evaluateAll(nodes => nodes.map(node => (node as HTMLTextAreaElement).value)))
    .toContain('My ferry time is 10:30');
  await expect(page.getByText('Your draft clears the Notes.', { exact: true })).toBeVisible();
  await expect(page.locator('body')).not.toContainText('Withheld inherited material');
  await expect(page.locator('body')).not.toContainText('Unconfirmed earlier note');
  await expect(page.locator('#trip-metadata-recovery')).toContainText('The Trip save is unconfirmed.');
  await expect(page.locator('#trip-metadata-recovery')).not.toContainText('/api/trip-lifecycle/');
  await captureRecovery(page, '#trip-metadata-recovery', evidence, 'private');
  await page.goto('/User/Trip/Copy?' + new URLSearchParams({ source, destination: trip }));
  await expect(page.getByText('The comparison is unavailable.', { exact: false })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Apply reviewed copy to destination' })).toHaveCount(0);
  await captureRecovery(page, '#trip-composition-app', evidence, 'unavailable');
}

/** Record the real application route, viewport, font and available inline space. */
async function captureRecovery(page: Page, selector: string, evidence: string, name: string) {
  const panel = page.locator(selector);
  await panel.evaluate(element => element.scrollIntoView({ block: 'start' }));
  const layout = await panel.evaluate(el => ({ width: el.clientWidth, height: el.clientHeight,
    font: getComputedStyle(el).fontFamily, language: document.documentElement.lang,
    viewport: [innerWidth, innerHeight], route: location.pathname, overflow: el.scrollWidth > el.clientWidth }));
  expect(layout.width).toBeGreaterThan(240);
  expect(layout.overflow).toBe(false);
  writeFileSync(join(evidence, name + '.json'), JSON.stringify(layout));
  await panel.screenshot({ path: join(evidence, name + '.png') });
}
