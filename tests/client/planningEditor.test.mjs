import { privateAccount } from '../../wwwroot/js/Areas/User/Trip/replacementCustody.js';
import { selectionEffects } from '../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { persistLifecycleDraft, captureLifecycleScopes, reserveLifecycle, settleLifecycle } from '../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { parse, compileScript } from '@vue/compiler-sfc';
import { build } from 'esbuild';
import { createRenderer, h, provide, proxyRefs, ref } from 'vue';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';

// Mount production draft/control owners; only DOM rendering and the existing confirmation dialog are substituted.
const result = await build({ stdin: { contents: `export { default as Editor } from './PlanningEditor.vue';
  export { default as Value } from './PlanningValueInput.vue'; export * from './planningState';
  export { default as Recovery } from '../recovery/PlanningRecoveryPanel.vue';
  export { acceptDispatchVersion, structureRoute } from '../recovery/structureRoutes';
  export { recoverPlanning, adoptPlanning, persistPlanning, discardPlanning, planningSlot } from '../recovery/planningCustody';
  export { readCustody, saveDraft, heldFields, authorize, remember, reconcile, absentMetadata, adoptBases } from '../recovery/custody';
  export { openAlternative, retainedLinks, discardSelectionNote } from '../recovery/retainedWork';
  export { privateNotes } from '../recovery/privateNotes';
  export { approved, reviewStructure } from '../recovery/structureReview';
  export { persistStructure, releaseUnsentStructure, retireEarlierDispatch } from '../recovery/structureCustody';
  export { touchPlanning } from '../recovery/planningOverlap';`, loader: 'ts',
  resolveDir: 'ClientApps/trip-editor/src/planning' }, bundle: true, write: false, format: 'esm', platform: 'node', external: ['vue'],
  plugins: [{ name: 'planning-components', setup(builder) {
    builder.onLoad({ filter: /\.vue$/ }, async args => {
      const { descriptor } = parse(await readFile(args.path, 'utf8'), { filename: args.path });
      return { loader: 'ts', contents: compileScript(descriptor, { id: args.path }).content };
    });
    // Routed and Chromium evidence qualify the complete owner GET. This fixture controls its completion.
    builder.onLoad({ filter: /structureOwner\.ts$/ }, () => ({
      contents: 'export class StructureOwnerUnavailable extends Error {} export const readStructureOwner = () => globalThis.readPlanningOwner();'
    }));
    builder.onLoad({ filter: /useConfirmDialog\.ts$/ }, () => ({ contents: 'export const confirm = async () => true;' }));
  } }] });
const code = result.outputFiles[0].text.replaceAll('from "vue"', `from "${import.meta.resolve('vue')}"`);
const { Editor, Value, Recovery, createPlanningWorkspace, planningWorkspaceKey, acceptDispatchVersion, structureRoute,
  openAlternative, retainedLinks, discardSelectionNote, privateNotes, approved, reviewStructure, persistStructure, retireEarlierDispatch, readCustody, saveDraft, heldFields, authorize, remember, reconcile, absentMetadata, adoptBases,
  recoverPlanning, adoptPlanning, persistPlanning, discardPlanning, planningSlot, touchPlanning } = await import(`data:text/javascript;base64,${Buffer.from(code).toString('base64')}`);
const target = { key: 'metadata', identity: 'metadata', kind: 'metadata', mode: 'edit' };
const renderer = createRenderer({ createComment: () => ({}), insert() {}, remove() {}, parentNode: () => ({}), nextSibling: () => null });
const mount = (component, props, workspace) => {
  let controls;
  const child = { ...component, setup(values, context) { controls = proxyRefs(component.setup(values, context)); return () => null; } };
  const app = renderer.createApp({ setup() { if (workspace) provide(planningWorkspaceKey, workspace); return () => h(child, props); } });
  app.mount({});
  return { get controls() { return controls; }, dispose: () => app.unmount() };
};
const account = 'owner';
const trip = '22222222-2222-4222-8222-222222222222';
const place = '33333333-3333-8333-8333-333333333333';
const parent = '44444444-4444-8444-8444-444444444444';
const endpoint = `/api/trips/${trip}/editor`;
const contract = 'trip-planning-receipt-1';
const digest = 'sha256:' + 'a'.repeat(64);
const waitFor = async condition => {
  for (let turn = 0; turn < 75; turn++) {
    if (condition()) return;
    await new Promise(resolve => setImmediate(resolve));
  }
  assert.fail('Expected Planning state did not settle');
};
const floor = () => new Response('wayfarer-trip-dispatch-5-planning', { headers: { 'Cache-Control': 'no-store' } });
const newFixture = () => {
  const db = tripCustodyFixture();
  globalThis.indexedDB = db.indexedDB;
  globalThis.window = Object.assign(new EventTarget(), { location: new URL('https://example.test') });
  const root = { dataset: { accountId: account, tripId: trip } };
  globalThis.document = { getElementById: () => root };
  acceptDispatchVersion(endpoint, account, trip, '4');
  return db;
};
const open = async (graph, selected = target) => {
  const workspace = createPlanningWorkspace(graph, endpoint, 'anti');
  const editor = mount(Editor, { target: selected }, workspace);
  const draft = editor.controls.draft;
  await waitFor(() => draft.loaded);
  return { workspace, editor, draft, dispose() { editor.dispose(); workspace.dispose(); } };
};
const graphWith = (planning = null) => ref({ replacementBase: 'r1.' + 'a'.repeat(64) + '.' + trip, tripId: trip, ownerId: account,
  segmentsById: {}, areasById: {}, metadata: { id: trip, planning }, regionsById: { [parent]: { id: parent } }, placesById: { [place]: { id: place, regionId: parent, planning } } });
const receipt = (permit, request, overrides = {}) => {
  const { proof, replacementCheck, ...identity } = permit;
  return { ...identity, state: 'applied', historicalOutcome: 'applied', futureEffects: false,
    completedAtUtc: '2026-11-30T10:00:00Z', receiptRetainUntilUtc: '2027-01-01T10:00:00Z',
    result: { parentId: request.expected.parentId, planningDigest: request.operation === 'set' ? digest : null }, ...overrides };
};
const tripTarget = { type: 'trip', id: trip };
const placeTarget = { type: 'place', id: place };
const permit = (body, target = tripTarget) => ({ ...body, adapter: 'web', subjectId: account, tripId: trip,
  kind: 'planning-save', target, operationId: crypto.randomUUID(), executeBeforeUtc: '2026-11-30T10:15:00Z', proof: 'opaque-proof' });

/** Calls real controls and saves through the receipt client, using independently returned owner values. */
test('rough date and later time refinement save through the mounted Planning form', async () => {
  const db = newFixture();
  const graph = graphWith();
  const { workspace, editor, draft, dispose } = await open(graph);
  let issued;
  let request;
  let saved = null;
  globalThis.readPlanningOwner = async () => ({ ...graph.value, metadata: { id: trip, planning: saved } });
  globalThis.fetch = async (url, init) => {
    if (url.startsWith('/.well-known/')) return floor();
    if (init.method === 'POST') {
      issued = permit(JSON.parse(init.body));
      return Response.json(issued);
    }
    request = JSON.parse(init.body);
    saved = request.value ?? null;
    return Response.json(receipt(issued, request));
  };
  try {
    // Changing Trip Notes after opening Planning must not invalidate an empty Planning slot.
    await saveDraft(await readCustody(account, trip), {
      notesHtml: { desired: { notesHtml: 'Keep my note' }, baseline: { notesHtml: '' }, original: null }
    }, { ...graph.value.metadata, replacementBase: graph.value.replacementBase, originalValues: { notesHtml: null } });
    editor.controls.add();
    draft.entries[0].when.value.local = '2027-03-02';
    const id = draft.entries[0].id;
    await workspace.save(draft);
    assert.equal(draft.error, null);
    assert.equal(issued.replacementCheck, 1);
    assert.equal(request.replacementBase, graph.value.replacementBase);
    assert.equal(request.receiptContract, contract);
    assert.equal(request.expected.planning, null);
    assert.equal(db.read(account, trip).fields.notesHtml.desired.notesHtml, 'Keep my note');
    assert.equal(draft.restricted, false);
    assert.equal(graph.value.metadata.planning.entries[0].id, id);
    assert.equal(workspace.hasChanges.value, false);
    const value = mount(Value, { value: draft.entries[0].when.value, label: 'At' });
    await value.controls.precision('dateTime');
    value.controls.timePart = '10:15';
    await workspace.save(draft);
    assert.equal(graph.value.metadata.planning.entries[0].when.value.local, '2027-03-02T10:15');
    assert.equal(graph.value.metadata.planning.entries[0].id, id);
    assert.equal(db.read(account, trip).structure.attempts.length, 0);
    value.dispose();
  } finally { dispose(); }
});

/** B commits with a lost response; the later C keeps A across reload, restricted recovery and deliberate adoption. */
test('lost Planning reply preserves newer authored intent and restricts recovery when the graph is denied', async () => {
  const db = newFixture();
  const original = { format: 1, entries: [
    { id: crypto.randomUUID(), label: 'SERVER-OLD-LABEL', when: { form: 'at', value: { precision: 'month', local: 'SERVER-TIMING' } } },
    { id: crypto.randomUUID(), label: 'SERVER-OTHER', when: { form: 'unknown' } }
  ] };
  const selected = { kind: 'place', entityId: place, mode: 'edit', identity: 'place', key: 'place' };
  const graph = graphWith(original);
  globalThis.readPlanningOwner = async () => graph.value;
  const first = await open(graph, selected);
  const waiting = Promise.withResolvers();
  const lost = Promise.withResolvers();
  let issued;
  let request;
  let patches = 0;
  globalThis.fetch = async (url, init) => {
    if (url.startsWith('/.well-known/')) return floor();
    if (init.method === 'POST') { issued = permit(JSON.parse(init.body), placeTarget); return Response.json(issued); }
    if (init.method === 'PATCH') {
      patches++;
      request = JSON.parse(init.body);
      waiting.resolve();
      return lost.promise;
    }
    return Response.json(receipt(issued, request));
  };
  first.draft.entries[0].label = 'Committed B';
  const send = first.workspace.save(first.draft);
  await waiting.promise;
  first.draft.entries[0].label = 'Authored C';
  const key = `place/${place}`;
  await waitFor(() => db.read(account, trip)?.planning.drafts[key]?.request.value.entries[0].label === 'Authored C');
  lost.reject(new Error('lost'));
  await send;
  assert.equal(first.draft.uncertain, true);
  const previous = db.read(account, trip).planning.drafts[key];
  first.dispose();

  const second = await open(graph, selected);
  try {
    globalThis.readPlanningOwner = async () => { throw new Error('denied'); };
    await second.workspace.review(second.draft);
    const unavailable = db.read(account, trip);
    // Historical success settles the earlier generation but retains the refresh barrier until a qualified read.
    assert.equal(unavailable.structure.attempts.length, 1);
    assert.equal(unavailable.structure.attempts[0].permit.operationId, issued.operationId);
    assert.deepEqual(unavailable.structure.outcomes, {});
    assert.equal(unavailable.planning.outcomes[issued.operationId].state, 'applied');
    assert.equal(second.draft.restricted, true);
    assert.equal(second.draft.comparison, undefined);
    assert.deepEqual(second.draft.authored, [{ action: 'change', entry: 1, field: 'label', value: 'Authored C' }]);
    assert.equal(unavailable.planning.drafts[key].generation, previous.generation);
    assert.deepEqual(unavailable.planning.drafts[key].request.expected.planning, original);

    const d = structuredClone(original);
    d.entries[0].label = 'Current D';
    globalThis.readPlanningOwner = async () => graphWith(d).value;
    await second.workspace.review(second.draft);
    assert.equal(second.draft.comparison.base.planning.entries[0].label, 'Current D');
    assert.equal(second.draft.original.entries[0].label, 'SERVER-OLD-LABEL');
    await second.workspace.adopt(second.draft);
    assert.equal(second.draft.original.entries[0].label, 'Current D');
    assert.equal(second.draft.entries[0].label, 'Authored C');
    assert.equal(patches, 1);
  } finally { second.dispose(); }
});

/** Delayed owner values may neither publish nor settle a saved draft after the mounted panel observes access loss. */
test('owner loss invalidates a pending Planning recovery and preserves local custody', async () => {
  const db = newFixture();
  const key = `place/${place}`;
  const original = { format: 1, entries: [{ id: crypto.randomUUID(), label: 'Private label', when: { form: 'unknown' } }] };
  const owner = graphWith(original);
  const authored = [{ action: 'clear' }];
  const request = { expected: { parentId: parent, planning: original }, operation: 'clear' };
  const draft = { target: placeTarget, generation: 1, request, authored, review: true };
  const proof = permit({ contract, requestDigest: digest }, placeTarget);
  const history = { key, generation: 1, state: 'applied', time: '2026-11-30T10:00:00Z' };
  const attempt = { key, generation: 1, permit: proof, body: JSON.stringify(draft.request), authored,
    route: structureRoute(endpoint, trip, 'planning-save', placeTarget),
    footprint: { target: placeTarget, effects: [`planning-place/${place}`] } };
  db.seed({ account, tripId: trip, generation: 1, fields: {}, attempts: [], review: [], outcomes: {},
    planning: { drafts: { [key]: draft }, outcomes: { [proof.operationId]: history }, revisions: {}, revision: 0 },
    structure: { attempts: [attempt], outcomes: {}, dependents: [], drafts: {} } });

  const started = Promise.withResolvers();
  const release = Promise.withResolvers();
  globalThis.fetch = async () => floor();
  globalThis.readPlanningOwner = async () => { started.resolve(); await release.promise; return owner.value; };
  const panel = mount(Recovery, { account, tripId: trip, endpoint });
  try {
    await waitFor(() => panel.controls.row);
    const checking = panel.controls.check(placeTarget);
    await started.promise;
    window.dispatchEvent(new Event('trip-structure-owner-unavailable'));
    release.resolve();
    await checking;

    const current = db.read(account, trip);
    assert.deepEqual(current.planning.drafts[key], draft);
    assert.deepEqual(current.planning.outcomes, { [proof.operationId]: history });
    assert.equal(current.structure.attempts.length, 1);
    assert.equal(panel.controls.comparison, null);
    assert.equal(panel.controls.busy, false);
  } finally { panel.dispose(); }
});

/** A completed pinned-v4 move and a revised footprint revision each invalidate a materialized owner read. */
test('publication and adoption check the durable overlap after transient typed settlement', async () => {
  for (const revised of [false, true]) {
    const db = newFixture();
    const graph = graphWith();
    const scope = { account, tripId: trip, endpoint, current: () => true };
    const key = `place/${place}`;
    db.seed({ account: privateAccount(account), tripId: trip, generation: 1, fields: {}, attempts: [], review: [], outcomes: {},
      planning: { outcomes: {}, revisions: {}, revision: 0,
        drafts: { [key]: { target: placeTarget, generation: 1, request: { expected: { parentId: parent, planning: null }, operation: 'clear' } } } },
      structure: { attempts: [], outcomes: {}, dependents: [], drafts: {} } });
    globalThis.fetch = async () => floor();
    const started = Promise.withResolvers();
    const release = Promise.withResolvers();
    globalThis.readPlanningOwner = async () => { started.resolve(); await release.promise; return graph.value; };
    const reading = recoverPlanning(scope, placeTarget, db.read(account, trip));
    await started.promise;
    const row = db.read(account, trip);
    if (revised) touchPlanning(row, { target: placeTarget, effects: [`planning-place/${place}`] });
    else row.structure.outcomes[crypto.randomUUID()] = {
      contract: 'trip-region-place-area-receipt-1', kind: 'place-save', tripId: trip, target: placeTarget, state: 'applied'
    };
    db.seed({ ...row, account: privateAccount(account) });
    release.resolve();
    assert.equal((await reading).comparison, null);
    assert.equal(db.read(account, trip).planning.drafts[key].generation, 1);

    const fresh = await recoverPlanning(scope, placeTarget, db.read(account, trip));
    assert.equal(fresh.comparison.base.parentId, parent);
    const next = db.read(account, trip);
    touchPlanning(next, { target: placeTarget, effects: ['planning-place/*'] });
    db.seed({ ...next, account: privateAccount(account) });
    await assert.rejects(adoptPlanning(scope, placeTarget, fresh.comparison), { reason: 'stale' });
  }
});

/** A failed no-operation comparison owns a distinct legacy Delete exclusion until exact adoption. */
test('a review with no attempted save survives restart, abort and transfer, then releases only on adoption', async () => {
  const db = newFixture();
  const key = 'place/' + place;
  const scope = { account, tripId: trip, endpoint, current: () => true };
  const draft = { target: placeTarget, generation: 1, request: { expected: { parentId: parent, planning: null }, operation: 'clear' } };
  db.seed({ account: privateAccount(account), tripId: trip, generation: 1,
    planning: { drafts: { [key]: draft }, outcomes: {}, revisions: {}, revision: 0 } });
  globalThis.fetch = async (_, options) => { assert.notEqual(options.method, 'POST'); return floor(); };
  globalThis.readPlanningOwner = async () => { throw new Error('unavailable'); };
  const held = await recoverPlanning(scope, placeTarget, db.read(account, trip));
  assert.equal(held.comparison, null);
  const old = () => db.legacy(account, trip);
  const first = old().structure.dependents[0];
  assert.match(first.id, /^review-/);
  assert.deepEqual(first.footprint, { target: placeTarget, effects: ['planning-' + key] });
  assert.equal(first.version, 5);
  assert.deepEqual(old().planning.drafts, {});
  assert.equal(old().structure.attempts.length, 0);
  const graph = graphWith();
  globalThis.readPlanningOwner = async () => graph.value;
  const reopened = await recoverPlanning(scope, placeTarget, db.read(account, trip));
  assert.equal(old().structure.dependents[0].id, first.id);
  const slot = planningSlot(reopened.row, key);
  db.abortNext();
  await assert.rejects(discardPlanning(scope, placeTarget, slot));
  assert.equal(old().structure.dependents[0].id, first.id);
  const updated = await persistPlanning(scope, slot, { ...draft, authored: [{ action: 'clear' }] });
  const second = old().structure.dependents[0];
  assert.notEqual(second.id, first.id);
  await assert.rejects(adoptPlanning(scope, placeTarget, reopened.comparison), { reason: 'stale' });
  await assert.rejects(discardPlanning(scope, placeTarget, slot), { reason: 'stale' });
  assert.equal(old().structure.dependents[0].id, second.id);
  const fresh = await recoverPlanning(scope, placeTarget, updated);
  await adoptPlanning(scope, placeTarget, fresh.comparison);
  assert.equal(old().structure.dependents.length, 0);
  assert.equal(db.read(account, trip).planning.drafts[key].replacementBase, graph.value.replacementBase);
});

/** Exercise both orders using the production metadata and composition transaction owners. */
test('a mixed publication excludes sharing and root Apply in both tabs until its exact refresh', async () => {
  const db = newFixture();
  const owner = { replacementBase: graphWith().value.replacementBase, originalValues: { notesHtml: null, isPublic: true } };
  const fields = {
    notesHtml: { desired: { notesHtml: 'Private harbour' }, original: null, baseline: { notesHtml: '' } },
    isPublic: { desired: { isPublic: false }, original: true, baseline: { isPublic: true } }
  };
  const row = await saveDraft(await readCustody(account, trip), fields, owner);
  const action = { items: [{ kind: 'trip', decision: 'reuse', destinationId: trip, fields: {
    notes: { operation: 'clear' }, cover: { operation: 'clear' }, tags: { operation: 'edit' },
    viewport: { operation: 'useSource' }, name: { operation: 'keep' }
  } }] };
  const scopes = [[trip, selectionEffects(action)]];
  const permit = { operationId: crypto.randomUUID(), kind: 'compose-apply', scope: [place], proof: 'private' };
  const apply = { account, operationId: permit.operationId, resultTripId: trip, scopes, permit,
    scopeGenerations: await captureLifecycleScopes(account, scopes), slot: JSON.stringify([permit.kind, permit.scope]),
    input: { kind: permit.kind, body: JSON.stringify(action) } };
  const attempt = await authorize(row, Object.keys(fields), {
    body: JSON.stringify({ replacementBase: owner.replacementBase }), permit: { operationId: crypto.randomUUID(), proof: 'secret' }
  });
  const old = db.legacy(account, trip);
  assert.deepEqual(new Set(heldFields(old)), new Set(['isPublic', 'shareProgressEnabled', 'contributionPolicy', 'notesHtml']));
  assert.doesNotMatch(JSON.stringify(old), /Private harbour|secret|replacementBase/);
  assert.notEqual(old.attempts[0].permit.operationId, attempt.permit.operationId);
  await assert.rejects(captureLifecycleScopes(account, scopes), /held/);
  await authorize(row, ['tags']);
  const confirmed = await remember(row, attempt, { state: 'terminalUnapplied' });
  await assert.rejects(authorize(row, ['shareProgressEnabled']), { reason: 'held' });
  await reconcile(confirmed, owner);
  await assert.rejects(reserveLifecycle(apply, () => true), /stale/);
  apply.scopeGenerations = await captureLifecycleScopes(account, scopes);
  await reserveLifecycle(apply, () => true);
  // Owner refresh may retire earlier proofless sends, never the active Apply reservation.
  await retireEarlierDispatch({ account, tripId: trip });
  assert.equal((await readCustody(account, trip)).structure.earlierUnconfirmed?.length ?? 0, 0);
  await assert.rejects(authorize(await readCustody(account, trip), ['notesHtml']), { reason: 'held' });
  const keys = ['notesHtml', 'tags', 'coverImage', 'center', 'zoom'];
  assert.deepEqual(new Set(heldFields(db.legacy(account, trip))), new Set(keys));
  const pending = await readCustody(account, trip);
  await authorize(pending, ['name']);
  await authorize(await readCustody(account, place), keys);
  for (const key of keys.slice(1)) await assert.rejects(authorize(pending, [key]), { reason: 'held' });
  await settleLifecycle(apply);
  const released = await readCustody(account, trip);
  await authorize(released, keys);
  const cover = await saveDraft(released, { coverImage: { desired: { coverImageRawUrl: 'Photo' } } });
  await authorize(cover, ['coverImage'], { permit: { operationId: crypto.randomUUID() }, body: '{}' });
  await assert.rejects(captureLifecycleScopes(account, scopes), /held/);
});

test('Segment comparison survives newly protected tokens but expires on a changed saved route', async () => {
  newFixture();
  const graph = JSON.parse(JSON.stringify(graphWith().value));
  graph.segmentsById = { [place]: { id: place, title: 'Port', originalRouteToken: 'first', waypointPlaceIds: [],
    originalValues: { notesHtml: null }, route: null } };
  graph.segmentReceiptOriginals = { anchors: [], durations: { [place]: { durationToken: 'first', estimatedDurationTicks: null } } };
  const route = structureRoute(endpoint, trip, 'segment-save', { type: 'segment', id: place });
  const { row, key } = await persistStructure({ account, tripId: trip }, route, { value: {
    contract: 'segment-route-notes-1', waypointPlaceIds: [], durationChange: { kind: 'setManual', minutes: 45 },
    expected: { notesHtml: 'Old' }, changes: { notesHtml: 'Ferry' } } });
  const current = structuredClone(graph);
  current.segmentsById[place].originalRouteToken = current.segmentReceiptOriginals.durations[place].durationToken = 'second';
  globalThis.readPlanningOwner = () => current;
  await reviewStructure(row, key, graph, endpoint, () => true, false);
  const draft = (await readCustody(account, trip)).structure.drafts[key];
  assert.equal(approved(graph, draft), true);
  assert.equal(draft.payload.value.originalRouteToken, 'second');
  // The new empty comparison cannot turn an inherited document into entirely authored input.
  assert.equal(privateNotes(draft), undefined);
  const local = { ...draft, original: { payload: { expected: { notesHtml: null } } } };
  assert.equal(privateNotes(local), 'Ferry');
  assert.equal(privateNotes({ ...draft, payload: { changes: { notesHtml: '' } } }), '');
  graph.segmentsById[place].route = { type: 'LineString', coordinates: [[11, 12], [13, 14]] };
  assert.equal(approved(graph, draft), false);
});

test('a late legacy edit survives independently and Copy is indexed under its reviewed destination', async () => {
  const db = newFixture();
  const note = text => ({ desired: { notesHtml: text }, original: null, baseline: { notesHtml: '' } });
  const first = await saveDraft(await readCustody(account, trip), { notesHtml: note('Current') }, graphWith().value);
  // A submitted predecessor generation has a prior Web issuer, unlike an unbound local edit.
  const legacy = { permit: { operationId: crypto.randomUUID(), proof: 'existing', adapter: 'web', subjectId: account, tripId: trip },
    submitted: { notesHtml: 2 }, body: '{}' };
  db.seed({ account, tripId: trip, generation: 2, attempts: [legacy], fields: { notesHtml: { ...note('Other'), generation: 2 } } });
  const both = await readCustody(account, trip);
  assert.equal(both.fields.notesHtml.desired.notesHtml, 'Current');
  assert.equal(db.legacy(account, trip).fields.notesHtml, undefined);
  const id = both.alternatives[0].id;
  await assert.rejects(openAlternative(first, id, () => true));
  await assert.rejects(openAlternative(both, id, () => true));
  const free = await saveDraft(both, {});
  await openAlternative(free, id, () => true);
  const recovered = await readCustody(account, trip);
  assert.equal(recovered.fields.notesHtml.desired.notesHtml, 'Other');
  assert.equal(recovered.fields.notesHtml.replacementBase, undefined);
  const slot = 'copy/' + parent + '/' + place;
  await persistLifecycleDraft(account, slot, undefined, JSON.stringify({ view: {
    block: { baseline: { graph: { id: trip } }, items: [{ decision: 'reuse' }] },
    excluded: [{ baseline: { graph: { id: trip } }, items: [
      { fields: { notes: { operation: 'edit', value: 'Gate A', fromEmpty: true, revision: 'one' } } },
      { fields: { notes: { operation: 'edit', value: 'Protected original and edit' } } },
      { fields: { notes: { operation: 'clear' } } }
    ] }] } }));
  const [link] = await retainedLinks(account);
  assert.equal(link.trip, trip);
  assert.deepEqual(link.notes.map(note => note.text), ['Gate A', undefined, '']);
  assert.doesNotMatch(JSON.stringify(link), /Protected original/);
  await discardSelectionNote(account, link, 0, () => true);
  await assert.rejects(discardSelectionNote(account, link, 1, () => true), { reason: 'stale' });
  assert.deepEqual((await retainedLinks(account))[0].notes.map(note => note.text), [undefined, '']);
  assert.equal(link.href, '/User/Trip/Copy?source=' + parent + '&destination=' + place);
});

/** The same originals are ordinary until qualified absence or an uncertain historical outcome. */
test('unchanged metadata requires deliberate review after absence and verified retirement', async () => {
  newFixture();
  const owner = { replacementBase: graphWith().value.replacementBase, originalValues: { notesHtml: null } };
  const fields = { notesHtml: { original: null, desired: { notesHtml: 'Ferry' }, baseline: { notesHtml: '' } } };
  const saved = await saveDraft(await readCustody(account, trip), fields, owner);
  await authorize((await reconcile(saved, owner)).row, ['notesHtml']);
  const missing = await absentMetadata(account, trip);
  const returned = (await reconcile(missing, owner)).row;
  await assert.rejects(authorize(returned, ['notesHtml']), { reason: 'review' });
  const adopted = await adoptBases(returned, { notesHtml: { ...fields.notesHtml, replacementBase: owner.replacementBase } });
  const attempt = await authorize(adopted, ['notesHtml'], {
    permit: { operationId: crypto.randomUUID() }, body: JSON.stringify({ replacementBase: owner.replacementBase })
  });
  const newer = await saveDraft(adopted, { notesHtml: { ...fields.notesHtml, desired: { notesHtml: 'Later ferry' } } }, owner);
  const retired = await remember(newer, attempt, { state: 'retired', futureEffects: false });
  const { row } = await reconcile(retired, owner);
  assert.equal(row.fields.notesHtml.desired.notesHtml, 'Later ferry');
  assert.equal(row.fields.notesHtml.reviewReason, 'retired');
  await assert.rejects(authorize((await reconcile(row, owner)).row, ['notesHtml']), { reason: 'review' });
});

/** A second installation cannot claim a string-account draft or remove the first installation's old-tab hold. */
test('a shared origin with two application roots withholds ambiguous legacy work and preserves foreign exclusions', async t => {
  const prior = globalThis.location;
  t.after(() => { globalThis.location = prior; });
  globalThis.location = new URL('https://example.test/alpha/');
  const db = newFixture();
  const dataset = { applicationRoot: '/alpha/' };
  document.documentElement = { dataset };
  const owner = { replacementBase: graphWith().value.replacementBase, originalValues: { notesHtml: null, isPublic: true } };
  const input = {
    notesHtml: { original: null, desired: { notesHtml: 'Alpha only' } },
    isPublic: { original: true, desired: { isPublic: false } }
  };
  const first = await saveDraft(await readCustody(account, trip), input, owner);
  const proof = { permit: { operationId: crypto.randomUUID(), proof: 'Alpha evidence' },
    body: JSON.stringify({ replacementBase: owner.replacementBase }) };
  const attempt = await authorize(first, Object.keys(input), proof);
  const old = db.legacy(account, trip);
  old.fields.notesHtml = { desired: { notesHtml: 'Unassigned' }, generation: ++old.generation };
  db.seed(old);
  dataset.applicationRoot = '/beta/';
  db.abortNext();
  await assert.rejects(readCustody(account, trip));
  assert.equal(db.legacy(account, trip).fields.notesHtml.desired.notesHtml, 'Unassigned');
  const second = await readCustody(account, trip);
  assert.deepEqual(second.fields, {});
  assert.equal(second.attempts.length, 0);
  assert.deepEqual(db.legacy(account, trip).attempts, old.attempts);
  assert.ok(heldFields(db.legacy(account, trip)).includes('shareProgressEnabled'));
  assert.equal(db.legacy(account, trip).fields.notesHtml, undefined);
  const beta = await saveDraft(second, input, owner);
  await authorize(beta, Object.keys(input), { ...proof, permit: { operationId: crypto.randomUUID(), proof: 'Beta' } });
  assert.equal(db.legacy(account, trip).attempts.length, 2);
  dataset.applicationRoot = '/alpha/';
  const restored = await readCustody(account, trip);
  assert.deepEqual(restored.attempts, [attempt]);
  assert.doesNotMatch(JSON.stringify(restored), /Unassigned|Beta/);
  assert.deepEqual((await readCustody('other', trip)).fields, {});
  await reconcile(await remember(restored, attempt, { state: 'applied' }), owner);
  const surviving = db.legacy(account, trip).attempts;
  assert.equal(surviving.length, 1);
  assert.notEqual(surviving[0].permit.operationId, old.attempts[0].permit.operationId);
  const withheld = db.unassigned(account);
  assert.equal(withheld.length, 1);
  assert.equal(withheld[0].entry.fields.notesHtml.desired.notesHtml, 'Unassigned');
});
