import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { parse, compileScript } from '@vue/compiler-sfc';
import { build } from 'esbuild';
import { createRenderer, h, proxyRefs, ref } from 'vue';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';

// Mount the recovery panel alongside the reorder owner, retaining real receipt correlation and custody.
const bundled = await build({ stdin: { contents: `
  export { useRegionEditorActions } from './components/regionEditorActions';
  export { acceptDispatchVersion } from './recovery/structureRoutes';
  export { default as Recovery } from './recovery/StructureRecoveryPanel.vue';
`, resolveDir: 'ClientApps/trip-editor/src', loader: 'ts' },
  bundle: true, write: false, format: 'esm', platform: 'node', external: ['vue'],
  plugins: [{ name: 'region-order-panel', setup(builder) {
    builder.onLoad({ filter: /(?:PrivateNotes|NotesComparison|StructureRecoveryPanel)\.vue$/ }, async ({ path }) => {
      const { descriptor } = parse(await readFile(path, 'utf8'), { filename: path });
      return { contents: compileScript(descriptor, { id: 'region-order-recovery' }).content, loader: 'ts' };
    });
    builder.onLoad({ filter: /useConfirmDialog\.ts$/ }, () => ({
      contents: 'export const confirm = () => globalThis.reviewRegionOrder();'
    }));
  } }] });
const code = bundled.outputFiles[0].text.replaceAll('from "vue"', `from "${import.meta.resolve('vue')}"`);
const { useRegionEditorActions, acceptDispatchVersion, Recovery } =
  await import(`data:text/javascript;base64,${Buffer.from(code).toString('base64')}`);

test('Check server releases only the refused Region order and requires a fresh review before writing', async t => {
  const tripId = crypto.randomUUID();
  const a = crypto.randomUUID();
  const b = crypto.randomUUID();
  const account = 'owner';
  const endpoint = `/api/trips/${tripId}/editor`;
  const preparePath = endpoint + '/regions/order/prepare';
  const writePath = endpoint + '/regions/order/receipt';
  const permitPath = writePath + '/operations';
  const desired = [b, a];
  const original = [a, b];
  const originals = name => ({ regions: [{ id: a, displayOrder: 1, name }, { id: b, displayOrder: 2, name: 'B' }], canonical: null });
  const fresh = originals('A now');
  const graph = { tripId, ownerId: account, metadata: { id: tripId },
    regionsById: { [a]: { id: a, tripId, name: 'A now' }, [b]: { id: b, tripId, name: 'B' } },
    regionOrder: original, placeOrderByRegionId: { [a]: [], [b]: [] }, areaOrderByRegionId: { [a]: [], [b]: [] },
    placesById: {}, areasById: {}, segmentsById: {}, segmentOrder: [], visitProgress: {}, options: {} };
  const db = tripCustodyFixture();
  let approve = true;
  let reviews = 0;
  Object.assign(globalThis, { document: { getElementById: () => ({ dataset: { accountId: account, tripId } }) },
    window: new EventTarget(), indexedDB: db.indexedDB, location: new URL('https://example.test'),
    localStorage: { getItem: () => null }, reviewRegionOrder: async () => { reviews++; return approve; } });
  acceptDispatchVersion(endpoint, account, tripId, '3');

  let permit;
  let lookupId = crypto.randomUUID();
  let applyWrite = false;
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (url, init = {}) => {
    const method = init.method ?? 'GET';
    requests.push([method, url]);
    if (url === endpoint) return Response.json(graph, { headers: { 'X-Wayfarer-Trip-Dispatch': '3' } });
    if (url === preparePath)
      return Response.json({ contract: 'bd2-1', operation: 'region-order', tripId, requiresReview: true,
        conditionToken: 'conditions', ...JSON.parse(init.body).expected });
    if (url === permitPath) {
      permit = { ...JSON.parse(init.body), subjectId: account, adapter: 'web', kind: 'region-order', tripId,
        target: { type: 'trip', id: tripId }, operationId: crypto.randomUUID(),
        executeBeforeUtc: new Date(Date.now() + 900_000).toISOString(), proof: 'opaque-proof' };
      return Response.json(permit);
    }
    const { proof, ...correlation } = permit;
    assert.equal(init.headers['X-Wayfarer-Trip-Attempt'], proof);
    const history = { ...correlation, futureEffects: false, completedAtUtc: new Date().toISOString(),
      receiptRetainUntilUtc: new Date(Date.now() + 31 * 86400000).toISOString() };
    if (method === 'GET' && url === `${permitPath}/${permit.operationId}`)
      return Response.json({ ...history, operationId: lookupId, state: 'terminalUnapplied',
        historicalOutcome: 'unapplied', code: 'mutation-base-stale' });
    assert.deepEqual([method, url], ['PUT', writePath]);
    if (!applyWrite) return new Response(null, { status: 503 });
    assert.deepEqual(JSON.parse(init.body).expected, fresh);
    graph.regionOrder = desired;
    return Response.json({ ...history, state: 'applied', historicalOutcome: 'applied', updatedAtUtc: history.completedAtUtc,
      result: { regionOrder: desired.map((id, index) => ({ id, displayOrder: index + 1, isCanonical: false })) } });
  });

  let actions;
  let panel;
  const applied = [];
  const owner = { session: () => 1, creationOriginals: ref(null), orderingPending: ref(false),
    orderUncertain: ref(false), orderIntent: ref(null), request: () => ({ changes: {} }) };
  const context = { props: { state: graph, editorEndpoint: endpoint, antiforgeryToken: 'anti' }, regionDraftState: owner,
    draft: {}, isDirty: ref(false), isOrdering: ref(false), restoreRegionOrder: async () => {},
    resetFeedback() {}, applyError() {}, markSaved() {}, emit(_event, result) { applied.push(result); } };
  const panelProbe = { ...Recovery, setup(props, ctx) { panel = proxyRefs(Recovery.setup(props, ctx)); return () => null; } };
  const renderer = createRenderer({ createComment: () => ({}), insert() {}, remove() {}, parentNode: () => ({}), nextSibling: () => null });
  const app = renderer.createApp({ setup() {
    actions = useRegionEditorActions(context);
    return () => h(panelProbe, { account, tripId, endpoint });
  } });
  app.mount({});
  t.after(() => app.unmount());

  const custody = () => db.read(account, tripId).structure;
  const reorder = base => actions.reorderRegions(desired, original, base);
  const initial = originals('A then');
  await reorder(initial);
  const earlier = permit.operationId;
  assert.equal(owner.orderUncertain.value, true);
  assert.equal(custody().attempts[0].permit.operationId, earlier);
  await panel.checkServer();
  assert.equal(owner.orderUncertain.value, true, 'an uncorrelated lookup leaves the attempt held');
  assert.equal(custody().outcomes[earlier], undefined);

  lookupId = earlier;
  const beforeLookup = requests.length;
  await panel.checkServer();
  assert.deepEqual(requests.slice(beforeLookup), [['GET', `${permitPath}/${earlier}`], ['GET', endpoint]]);
  assert.equal(custody().outcomes[earlier].state, 'terminalUnapplied');
  assert.equal(custody().attempts.length, 0);
  const retained = Object.values(custody().drafts)[0];
  assert.equal(retained.review, true);
  assert.deepEqual(retained.payload, { expected: initial, regionIds: desired });
  assert.equal(owner.orderUncertain.value, false, 'the correlated refusal releases the mounted hold');
  assert.equal(owner.orderIntent.value, null);

  approve = false;
  const beforeDecline = requests.length;
  const beforeDeclineWrites = db.writes;
  await reorder(fresh);
  assert.deepEqual(requests.slice(beforeDecline), [['POST', preparePath]], 'decline only reads the review preview');
  assert.equal(db.writes, beforeDeclineWrites);
  assert.deepEqual(Object.values(custody().drafts)[0], retained);
  approve = true;
  applyWrite = true;
  const beforeConfirm = requests.length;
  await reorder(fresh);
  assert.deepEqual(requests.slice(beforeConfirm), [['POST', preparePath], ['POST', permitPath], ['PUT', writePath], ['GET', endpoint]]);
  assert.notEqual(permit.operationId, earlier);
  assert.equal(reviews, 3);
  assert.deepEqual(applied.map(result => result.affected.regionOrder), [desired]);
  assert.equal(custody().outcomes[permit.operationId].state, 'applied');
  assert.deepEqual(custody().drafts, {});
});
