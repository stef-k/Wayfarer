import { applied, capturePost, create, editorIngress } from './editorWrites';
import { expect, test } from '@playwright/test';
import { savedTrip } from './tripCustody';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** One real persistence journey covers #847 selection and the merged #848 preservation boundary. */
test('Unassigned Segment pickers persist endpoints and waypoints after Region preservation', async ({ page }, testInfo) => {
  const config = loadSharedLayoutConfig();
  const tripId = process.env.WAYFARER_E2E_TRIP_ID!;
  const endpoint = `/api/trips/${tripId}/editor`;
  await page.goto('/Identity/Account/Login');
  await page.getByLabel('Username').fill(config.username);
  await page.getByLabel('Password').fill(config.password);
  await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')), page.getByRole('button', { name: 'Log in' }).click()]);
  await editorIngress(page);
  await page.goto(`/User/Trip/Edit/${tripId}`);
  await expect(page.locator('.trip-editor-workspace')).toBeVisible();
  const state = async () => (await page.request.get(endpoint)).json();
  const source = await create(page, tripId, { kind: 'region-create',
    value: { name: 'Preserved route Places', notesHtml: null, center: null, coverImage: null } });
  const createPlace = (name: string, longitude: number) =>
    create(page, tripId, { kind: 'place-create', region: source.id, value: {
      name, notesHtml: null, address: '', location: { longitude, latitude: 38 }, iconName: 'marker', markerColor: 'bg-blue', reverseGeocode: false
    } });
  const from = await createPlace('Unassigned From', 23);
  const via = await createPlace('Unassigned Via', 23.1);
  const to = await createPlace('Unassigned To', 23.2);
  const alternate = await createPlace('Unassigned Alternate', 23.15);
  const mode = (await state()).options.transportModes.find((m: { speedKmh: number }) => m.speedKmh > 0).value;
  const route = { type: 'LineString' as const, coordinates: [[23,38],[23.05,38.01],[23.1,38],[23.2,38]] as [number, number][] };
  const existing = await create(page, tripId, { kind: 'segment-create', value: { fromPlaceId: from.id, toPlaceId: to.id, waypointPlaceIds: [via.id],
    waypointRouteVertexIndices: [2], mode, route, notesHtml: '<p>Preserved custom route</p>', estimatedDistanceKm: null,
    estimatedDurationMinutes: 42, estimatedDurationSource: 'Manual', durationChange: { kind: 'setManual', minutes: 42 }, aggregateConcurrencyToken: null } });
  const before = (await state()).segmentsById[existing.id];

  // Execute the shipped Keep/Keep workflow, then compare the full Segment projection after reload.
  await page.reload();
  const card = page.locator(`[data-region-id="${source.id}"]`);
  await card.locator('.trip-editor-region-card__header').getByRole('button', { name: 'Edit', exact: true }).click();
  await card.getByRole('button', { name: 'Delete', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Delete Region ‘Preserved route Places’?' });
  await dialog.getByRole('button', { name: 'Delete Region · keep Places and Areas', exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await page.reload();
  const moved = await state();
  const canonical = Object.values(moved.regionsById).find((region: any) => region.isShadow) as any;
  for (const place of [from, via, to, alternate]) expect(moved.placesById[place.id].regionId).toBe(canonical.id);
  // Data Protection issues randomized token ciphertext on each read; compare all actual Segment fields.
  expect({ ...moved.segmentsById[existing.id], aggregateConcurrencyToken: null, originalRouteToken: null }).toEqual({ ...before, aggregateConcurrencyToken: null, originalRouteToken: null });
  const form = page.locator('#trip-editor-segment-form');
  const open = async (id: string) => {
    await page.locator(`[data-segment-id="${id}"] .trip-editor-list-button`).click();
    await expect(form).toBeVisible();
  };
  await open(existing.id);
  await expect(form.getByLabel('From place')).toHaveValue(from.id);
  await expect(form.getByLabel('To place')).toHaveValue(to.id);
  await expect(form.getByLabel(/Intermediate place 1:/)).toHaveValue(via.id);
  await expect(form.getByLabel(/Intermediate place 1:/).locator(':checked')).toBeEnabled();
  await expect(form.getByLabel('From place').locator('optgroup[label="Unassigned Places"]')).toHaveCount(1);
  await expect(form.getByLabel('To place').locator('optgroup[label="Unassigned Places"]')).toHaveCount(1);
  await page.screenshot({ path: testInfo.outputPath('unassigned-segment-pickers.png') });

  // An ordinary metadata save retains custom geometry, anchor indices and manual measurements.
  await form.locator('.rich-notes-content').fill('Edited preserved route');
  const savedExisting = page.waitForResponse(r => r.request().method() === 'PATCH' &&
    new URL(r.url()).pathname === `${endpoint}/segments/${existing.id}/conditional/receipt`);
  const save = page.getByRole('button', { name: 'Save Segment', exact: true });
  await save.click();
  const patch = await savedExisting;
  await applied(patch, 'segment-fields', { id: existing.id });
  // A receipt precedes local settlement. Reloading with this reservation can block any Segment create.
  const settled = async (operationId: string) => {
    await expect.poll(async () => {
      const structure = (await savedTrip(page, tripId))?.structure;
      return { state: structure?.outcomes[operationId]?.state,
        reserved: structure?.attempts.some(attempt => attempt.permit.operationId === operationId) };
    }).toEqual({ state: 'applied', reserved: false });
    await expect(save).toBeEnabled();
  };
  await settled((await patch.json()).operationId);
  await page.reload();
  const edited = (await state()).segmentsById[existing.id];
  expect(edited.notesHtml).toContain('Edited preserved route');
  expect(edited).toMatchObject({ fromPlaceId: from.id, toPlaceId: to.id, waypointPlaceIds: [via.id],
    waypointRouteVertexIndices: [2], route, estimatedDurationSource: 'Manual', estimatedDurationMinutes: 42 });
  expect(edited.estimatedDistanceKm).toBe(before.estimatedDistanceKm);

  // Create a fallback Segment through all three live pickers, including replacement and reselection.
  await page.getByRole('button', { name: 'Add Segment', exact: true }).click();
  await form.getByLabel('From place').selectOption(from.id);
  await form.getByLabel('To place').selectOption(to.id);
  await form.getByLabel('Transport mode').selectOption(mode);
  await form.getByLabel('Place to add').selectOption(via.id);
  await form.getByRole('button', { name: 'Add intermediate place', exact: true }).click();
  const waypoint = form.getByLabel(/Intermediate place 1:/);
  await waypoint.selectOption(alternate.id);
  await waypoint.selectOption(via.id);
  for (const id of [from.id, to.id, via.id]) await expect(form.getByLabel('Place to add').locator(`option[value="${id}"]`)).toHaveCount(0);
  // Edit duration last so the first Via selection cannot satisfy the final durable draft check.
  await form.getByLabel('Enter manually', { exact: true }).check();
  await expect(form.getByLabel('Enter manually', { exact: true })).toBeChecked();
  await form.getByLabel('Estimated duration minutes', { exact: true }).fill('42');
  const intent = { fromPlaceId: from.id, toPlaceId: to.id, waypointPlaceIds: [via.id],
    waypointRouteVertexIndices: [null], mode, route: null, durationChange: { kind: 'setManual', minutes: 42 } };
  await expect.poll(async () => {
    const structure = (await savedTrip(page, tripId))?.structure;
    return Object.values(structure?.drafts ?? {}).filter(draft => draft.route.kind === 'segment-create')
      .map(draft => ({ generation: draft.generation, payload: draft.payload }));
  }).toMatchObject([{ generation: expect.any(Number), payload: { value: intent } }]);

  const path = endpoint + '/segments/receipt';
  const posts: string[] = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (request.method() === 'POST' && [path, path + '/operations'].includes(url.pathname)) posts.push(url.pathname);
  });
  const createdResponse = page.waitForResponse(r => r.request().method() === 'POST' && new URL(r.url()).pathname === path);
  await save.click();
  const response = await createdResponse;
  await applied(response, 'segment-create', { segment: { id: expect.any(String) } });
  expect(response.request().postDataJSON().value).toMatchObject(intent);
  const receipt = await response.json();
  const created = receipt.result.segment;
  await settled(receipt.operationId);
  await page.reload();
  await open(created.id);
  await expect(form.getByLabel('From place')).toHaveValue(from.id);
  await expect(form.getByLabel('To place')).toHaveValue(to.id);
  await expect(waypoint).toHaveValue(via.id);
  // Reopening retains the saved Manual estimate without staging a second duration change.
  await expect(form.getByLabel('Keep duration', { exact: true })).toBeChecked();
  await expect(form.getByLabel('Estimated duration minutes', { exact: true })).toHaveValue('42');
  const reloaded = await state();
  expect(posts).toEqual([path + '/operations', path]);
  expect(reloaded.segmentOrder).toEqual([...moved.segmentOrder, created.id]);
  const persisted = reloaded.segmentsById[created.id];
  expect(persisted).toMatchObject({ fromPlaceId: from.id, toPlaceId: to.id, waypointPlaceIds: [via.id],
    waypointRouteVertexIndices: [null], route: null, mode, estimatedDurationSource: 'Manual', estimatedDurationMinutes: 42 });
  expect(persisted.effectiveRoute.coordinates).toEqual([[23,38],[23.1,38],[23.2,38]]);

  // Picker eligibility grants no protected-Region edit/reorder/delete or direct Area creation authority.
  const protectedCard = page.locator(`[data-region-id="${canonical.id}"]`);
  expect(canonical.capabilities).toMatchObject({ canEdit: false, canDelete: false, canReorder: false, canAddChildren: false });
  await expect(protectedCard.locator('.trip-editor-region-card__header').getByRole('button', { name: 'Edit', exact: true })).toHaveCount(0);
  await expect(protectedCard.getByRole('button', { name: 'Add Area', exact: true })).toHaveCount(0);
  // The protected owner checks canonical membership before issuing a permit.
  const denial = await capturePost(page, `${endpoint}/regions/${canonical.id}/areas/receipt/operations`, '4');
  await expect(create(page, tripId, { kind: 'area-create', region: canonical.id, value: {
    name: 'Forbidden Area', notesHtml: null, fillHex: '#123456', geometry: { type: 'Polygon', coordinates: [[[23,38],[24,38],[24,39],[23,38]]] }
  } })).rejects.toThrow('Protected Trip save is unavailable');
  expect(denial()).toMatchObject({ status: 403, body: { code: 'mutation-operation-forbidden' } });
  expect((await state()).areasById).toEqual(moved.areasById);
});
