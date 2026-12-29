import type { Mapping } from '../../../ClientApps/trip-editor/src/composition/compositionTypes';
import { expect, type Page, type Response } from '@playwright/test';
import type { EditorTripState, EditorSegmentSaveRequest } from '../../../ClientApps/trip-editor/src/types';

/** Advertise protected editor writes through the supervisor's trusted loopback peer. */
export async function editorIngress(page: Page) {
  await page.context().route(url => /^\/api\/trips\/[0-9a-f-]+\/editor(\/|$)/.test(url.pathname), route =>
    route.fallback({ headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '4' } }));
}

/** Web construction and the mounted comparison both use lifecycle ingress, including issuance. */
export async function compositionIngress(page: Page) {
  await editorIngress(page);
  await page.context().route('**/api/trip-lifecycle/web/**', route =>
    route.fallback({ headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '6' } }));
}

/** Prepare an owned version or comparison through the production receipt and settlement owner. */
export async function construct(page: Page, sourceA: string, name: string, sourceB?: string) {
  return page.evaluate(async ({ sourceA, sourceB, name }) => {
    const entry = document.querySelector<HTMLScriptElement>('script[src$="/trip-editor/src/main.ts"]')!;
    const { compositionApi } = await import(new URL('composition/compositionApi.ts', entry.src).href);
    const token = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input')!.value;
    const account = document.querySelector<HTMLElement>('#trip-editor-app')!.dataset.accountId!;
    const scope = sourceB ? [sourceA, sourceB] : [sourceA];
    return compositionApi(token).write(account, sourceB ? 'compose-start' : 'version', scope,
      { sourceA, sourceB, name, changeNote: null, keepOwnBasePlanning: true }, () => true, crypto.randomUUID());
  }, { sourceA, sourceB, name });
}

/** Construction receipts and comparison workspaces both map A into the new Trip. */
export function clonedId(mappings: Mapping[], kind: Mapping['kind'], sourceId: string): string {
  const matches = mappings.filter(m => m.source === 'a' && m.kind === kind && m.sourceId === sourceId);
  expect(matches, `Unique clone of ${kind} ${sourceId}`).toHaveLength(1);
  return matches[0].destinationId;
}

/** Resolve the supervisor's seed, including on versions whose IDs have all changed. */
export function browserAnchor(graph: EditorTripState, mappings?: Mapping[]) {
  let region = process.env.WAYFARER_E2E_REGION_ID;
  let place = process.env.WAYFARER_E2E_PLACE_ID;
  if (!region || !place) throw new Error('Missing shared-layout seed identities');
  if (graph.tripId !== process.env.WAYFARER_E2E_TRIP_ID) {
    if (!mappings) throw new Error('Missing fixture clone mappings');
    region = clonedId(mappings, 'region', region);
    place = clonedId(mappings, 'place', place);
  }
  expect(graph.regionOrder).toContain(region);
  expect(graph.regionsById[region]).toMatchObject({ id: region });
  expect(graph.placeOrderByRegionId[region]).toContain(place);
  expect(graph.placesById[place]).toMatchObject({ id: place, regionId: region });
  return { region, place };
}

type Creation = { kind: 'region-create'; value: object }
  | { kind: 'place-create' | 'area-create'; region: string; value: object }
  | { kind: 'segment-create'; value: EditorSegmentSaveRequest };

/** Read the complete owner again before every dependent create, including on newly constructed Trips. */
export async function create(page: Page, trip: string, input: Creation): Promise<{ id: string }> {
  return page.evaluate(async ({ trip, input }) => {
    const endpoint = `/api/trips/${trip}/editor`;
    const entry = document.querySelector<HTMLScriptElement>('script[src$="/trip-editor/src/main.ts"]')!;
    const load = (path: string) => import(new URL(path, entry.src).href);
    const { structureRoute } = await load('recovery/structureRoutes.ts');
    const { issueStructure, sendStructure } = await load('recovery/receiptStructure.ts');
    const token = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input')!.value;
    const account = document.querySelector<HTMLElement>('#trip-editor-app')!.dataset.accountId!;
    const read = await fetch(endpoint, { cache: 'no-store', headers: { 'X-Wayfarer-Trip-Replacement': '1' } });
    if (!read.ok || read.headers.get('X-Wayfarer-Trip-Dispatch') !== '4') throw new Error('Protected editor unavailable');
    const graph: EditorTripState = await read.json();
    if (graph.ownerId !== account || graph.tripId !== trip) throw new Error('Unexpected Trip owner');

    const target = 'region' in input ? { type: 'region', id: input.region } : { type: 'trip', id: trip };
    const route = structureRoute(endpoint, trip, input.kind, target);
    const { regionCreationOriginals, placeCreationOriginals } = await load('api/creationTypes.ts');
    let expected: object;
    if (input.kind === 'segment-create') {
      const { segmentDraftOriginals } = await load('recovery/segmentDispatch.ts');
      const originals = segmentDraftOriginals(graph, null);
      expected = { anchors: originals.anchors(input.value, graph.segmentReceiptOriginals), segmentOrder: originals.order };
    } else if (input.kind === 'area-create') {
      const { areaMaterials } = await load('recovery/structureOwner.ts');
      expected = { areas: areaMaterials(graph, input.region).map(({ id, displayOrder }: { id: string; displayOrder: number | null }) =>
        ({ id, displayOrder })) };
    } else if (input.kind === 'place-create') {
      expected = { regionId: input.region, places: placeCreationOriginals(graph)[input.region] };
    } else {
      expected = { regions: regionCreationOriginals(graph) };
    }
    const dispatch = await issueStructure(route, account, trip, token, { expected, value: input.value });
    const receipt = await sendStructure(endpoint, token, dispatch);
    if (receipt.state !== 'applied') throw new Error(`${input.kind}: ${receipt.code ?? receipt.state}`);
    return { id: input.kind === 'segment-create' ? receipt.result.segment.id : receipt.result.id };
  }, { trip, input });
}

/** Keep the real reply before navigation or an unread refusal can discard its body. */
export async function capturePost(page: Page, path: string, ingress: '4' | '6') {
  let observed: { status: number; input: unknown; body: unknown } | undefined;
  await page.route(url => url.pathname === path, async route => {
    const request = route.request();
    expect(request.method()).toBe('POST');
    // Page routes precede context routes, so forward the same verified peer marker here.
    const response = await route.fetch({ maxRedirects: 0,
      headers: { ...request.headers(), 'x-wayfarer-verified-trip-ingress': ingress } });
    observed = { status: response.status(), input: request.postDataJSON(), body: await response.json() };
    await route.fulfill({ response });
  }, { times: 1 });
  return () => observed;
}

/** Match only the final Web action, including its ordered Trip pair or comparison identity. */
export function lifecycleWrite(page: Page, kind: string, scope: string[]) {
  return page.waitForResponse(response => {
    const request = response.request();
    if (request.method() !== 'POST' || new URL(response.url()).pathname !== `/api/trip-lifecycle/web/${kind}/write`) return false;
    const body = request.postDataJSON();
    if (kind === 'copy') return body.sourceTripId === scope[0] && body.destinationTripId === scope[1];
    return body.compositionId === scope[0];
  });
}

/** Check the terminal outcome and the destination before inspecting the current graph. */
export async function applied(response: Response, kind: string, result: object) {
  expect(response.status()).toBe(200);
  expect(await response.json()).toMatchObject({ kind, state: 'applied', result });
}
