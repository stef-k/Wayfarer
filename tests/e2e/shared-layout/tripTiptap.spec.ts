import { applied, editorIngress } from './editorWrites';
import { expect, test } from '@playwright/test';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** One W2 Vue journey; native component/owner tests own synchronization and recovery permutations. */
test('Trip Tiptap Vue interaction retains formatting, dialogs and saved HTML', async ({ page }, testInfo) => {
  const config = loadSharedLayoutConfig();
  const tripId = process.env.WAYFARER_E2E_TRIP_ID!;
  await page.route('**/api/tiles/**', route => route.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
  await page.goto(`/User/Trip/Edit/${tripId}`);
  const form = page.locator('#trip-editor-metadata-form');
  const editor = form.getByRole('textbox', { name: 'Notes', exact: true });
  await expect(editor).toBeVisible();
  expect(await page.locator('script[src*="quill"]').count()).toBe(0);
  await editor.fill('W2 Native notes');
  await editor.press('Control+End');
  await form.getByRole('button', { name: 'Bold', exact: true }).click();
  await editor.pressSequentially(' bold');
  await expect(editor.locator('strong')).toHaveText(' bold');
  await editor.press('Control+A');
  await form.getByRole('combobox', { name: 'Font', exact: true }).selectOption('serif');
  await form.getByRole('combobox', { name: 'Alignment', exact: true }).selectOption('center');
  await form.getByRole('button', { name: 'Link', exact: true }).click();
  const link = page.getByRole('dialog', { name: 'Edit link', exact: true });
  await link.getByRole('textbox', { name: 'Link URL' }).fill('/Public/Trips');
  await link.getByRole('button', { name: 'Apply', exact: true }).click();
  await expect(editor.locator('a')).toContainText('W2 Native notes');
  await form.getByRole('button', { name: 'Image', exact: true }).click();
  const image = page.getByRole('dialog', { name: 'Insert image URL', exact: true });
  await image.getByRole('textbox', { name: 'Image URL' }).press('Escape');
  await expect(editor).toBeFocused();
  const save = page.waitForResponse(response => response.url().endsWith('/metadata/conditional') && response.request().method() === 'PATCH');
  await page.getByRole('button', { name: 'Save settings & Continue', exact: true }).click();
  expect((await save).ok()).toBeTruthy();
  await expect(page.locator('.trip-editor-save-state').filter({ hasText: /^Saved/ }).first()).toBeVisible();
  const state = await (await page.request.get(`/api/trips/${tripId}/editor`)).json();
  expect(state.metadata.notesHtml).toContain('font-family: serif;');
  expect(state.metadata.notesHtml).toContain('text-align: center;');
  expect(state.metadata.notesHtml).toContain('href="/Public/Trips"');
  await page.reload();
  await expect(form.getByRole('textbox', { name: 'Notes', exact: true }).locator('a')).toContainText('W2 Native notes');
  await form.locator('.trip-editor-rich-notes').screenshot({ path: process.env.WAYFARER_W2_SCREENSHOT || testInfo.outputPath('trip-tiptap.png') });
});

/** Batch 1 has one bounded real-browser author/public journey; lower seams own denial and race matrices. */
test('Batch 1 portable title and publication credits', async ({ page }, testInfo) => {
  const config = loadSharedLayoutConfig();
  const tripId = process.env.WAYFARER_E2E_TRIP_ID!;
  await page.route('**/api/tiles/**', route => route.abort());
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
  await editorIngress(page);
  await page.goto(`/User/Trip/Edit/${tripId}`);
  const form = page.locator('#trip-editor-metadata-form');
  const publication = form.getByLabel('Public trip', { exact: true });
  const save = page.getByRole('button', { name: 'Save settings & Continue', exact: true });
  const receipt = () => page.waitForResponse(r => new URL(r.url()).pathname === `/api/trips/${tripId}/editor/metadata/conditional` && r.request().method() === 'PATCH');
  // The shared recovery journey may already have made this fixture private.
  await expect(form).not.toHaveAttribute('inert', '');
  if (await publication.isChecked()) {
    await publication.uncheck();
    const privateSave = receipt();
    await save.click();
    expect(await (await privateSave).json()).toMatchObject({ state: 'applied' });
    await expect(save).toBeEnabled();
  }
  await publication.check();
  await expect(form.getByLabel('Publication policy', { exact: true })).toHaveValue('CC-BY-4.0');
  await expect(form.locator('details').filter({ hasText: 'Sources & credits' })).not.toHaveAttribute('open', '');
  await form.getByText('Sources & credits', { exact: true }).click();
  await form.getByRole('button', { name: 'Add credit', exact: true }).click();
  await form.getByLabel('Contributor', { exact: true }).fill('Bob');
  await form.getByLabel('Source description', { exact: true }).fill('Offline source');
  await form.getByLabel('Inherited licence / terms', { exact: true }).fill('CC-BY-4.0');
  await form.getByLabel('Notices', { exact: true }).fill('Keep this readable notice');
  await form.getByLabel('Publication policy', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: process.env.WAYFARER_911_AUTHOR_SCREENSHOT || testInfo.outputPath('911-author.png') });
  const saved = receipt();
  await save.click();
  await page.getByRole('dialog', { name: 'Publish Trip?', exact: true }).getByRole('button', { name: 'Publish', exact: true }).click();
  expect(await (await saved).json()).toMatchObject({ state: 'applied' });
  await page.getByRole('button', { name: 'Add Segment', exact: true }).click();
  await page.locator('[data-segment-field="title"]').fill('Morning walk');
  await page.locator('[data-segment-field="mode"]').selectOption('walk');
  const segmentSaved = page.waitForResponse(r => r.request().method() === 'POST' &&
    new URL(r.url()).pathname === `/api/trips/${tripId}/editor/segments/receipt` && r.request().postDataJSON().value.title === 'Morning walk');
  await page.getByRole('button', { name: 'Save Segment', exact: true }).click();
  const created = await segmentSaved;
  await applied(created, 'segment-create', { segment: { id: expect.any(String) } });
  const state = await (await page.request.get(`/api/trips/${tripId}/editor`)).json();
  expect(state.segmentsById[(await created.json()).result.segment.id].title).toBe('Morning walk');
  await page.goto(`/Public/Trips/${tripId}`);
  await expect(page.locator('.segment-list-item').filter({ hasText: 'Morning walk' }).first()).toBeVisible();
  await page.locator('details:visible').filter({ has: page.getByText('Credits', { exact: true }) }).first().locator('summary').click();
  await expect(page.getByText('Keep this readable notice', { exact: true }).first()).toBeVisible();
  await page.screenshot({ path: process.env.WAYFARER_911_PUBLIC_SCREENSHOT || testInfo.outputPath('911-public.png') });
});
