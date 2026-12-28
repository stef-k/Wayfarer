import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';
import { parse, compileScript, compileTemplate } from '@vue/compiler-sfc';
import { build } from 'esbuild';
import { createRenderer, nextTick, proxyRefs, toRaw } from 'vue';

// Qualify the actual App -> TripSidebar -> MetadataEditor using the existing mounted production-client seam.
const bundle = await build({ stdin: { contents: 'export { default } from "./App.vue"; export { metadataAccount } from "./recovery/recoverMetadata"; export { captureMutationPublication } from "./api/tripEditorApi";', loader: 'ts',
  resolveDir: 'ClientApps/trip-editor/src' }, bundle: true, write: false, format: 'esm', platform: 'node', external: ['vue'],
  plugins: [{ name: 'c3-sharing-parent-tree', setup(builder) {
    // Fixture-owned fetch responses exercise publication and draft protection behind the authenticated dispatch boundary.
    builder.onLoad({ filter: /dependentDispatch\.ts$/ }, () => ({ contents:
      'export const dependentRefusal = () => false; export const dependentSegmentSuccess = (_response, result) => result.success === true && !!result.affected && !!result.deletedIds && Object.hasOwn(result, "data") && Array.isArray(result.warnings); export const sendDependent = (_, url, init) => fetch(url, init).then(response => ({ response, complete: async () => {} }));'
    }));
    builder.onLoad({ filter: /structureOwner\.ts$/ }, () => ({
      contents: 'export class StructureOwnerUnavailable extends Error {} export const readStructureOwner = () => globalThis.c3ReadPlanningOwner(); export const areaMaterials = () => { throw Error("Unexpected Area material read"); }; export const prepareAreaDeletion = areaMaterials;'
    }));
    builder.onLoad({ filter: /\.vue$/ }, async args => {
      // The layout-only wrapper passes both slots through; browser tests own its DOM geometry.
      if (/TripSidebarLayout\.vue$/.test(args.path)) return { contents: `export default { props: ['surfaceMode'], setup(_, { slots }) {
        return () => [slots.default?.(), slots.map?.()];
      } };` };
      if (/SegmentEditorSurface\.vue$/.test(args.path)) return { contents: `export default { setup(_, context) {
        context.expose({ focusNotes() {}, focusRouteAction: () => false }); return () => null;
      } };` };
      if (!/(?:App|TripSidebar|TripCreditsEditor|MetadataEditor|EditorSurface|RegionManager|RegionEditorSurface|SegmentManager|PlanningEditor|PlanningValueInput)\.vue$/.test(args.path)) return { contents: 'export default { render: () => null };' };
      const { descriptor } = parse(await readFile(args.path, 'utf8'), { filename: args.path });
      const script = compileScript(descriptor, { id: args.path, genDefaultAs: '__component' });
      const template = compileTemplate({ source: descriptor.template.content, filename: args.path, id: args.path,
        compilerOptions: { bindingMetadata: script.bindings } });
      return { loader: 'ts', contents: `${script.content}\n${template.code}\n__component.render = render;
        const setup = __component.setup;
        __component.setup = (props, context) => {
          const bindings = setup(props, context);
          globalThis.captureC3Component(${JSON.stringify(args.path.split('/').at(-1))}, bindings);
          return bindings;
        }; export default __component;` };
    });
    builder.onLoad({ filter: /leafletAdapter\.ts$/ }, () => ({ contents: `export const createTripEditorMap = () => ({
      render() {}, dispose() {}, clearSearchPreview() {}, selectPlace() {}, selectSegment() {}, setSegmentPresentation() {}, setSegmentDraftPreview() {},
      setPlaceDraftPreview() {}, setSegmentRouteWorkState() {},
      getMapView: () => ({ center: { latitude: 10, longitude: 20 }, zoom: 5 }),
      startCoordinatePick: options => { globalThis.placeMapWork = options; return () => {}; } });
      export const hasAnyGeometry = () => true; export const hasSavedTripView = () => false;
      export const canFocusActiveEntity = () => true;` }));
    builder.onLoad({ filter: /notesHtml\.ts$/ }, () => ({ contents: 'export const normalizeNotesHtml = value => value ?? "";' }));
    builder.onLoad({ filter: /useConfirmDialog\.ts$/ }, () => ({ contents: `export const confirm = options => globalThis.c3Confirm(options);
      export const disposeConfirmDialogHost = () => {}; export const setConfirmDialogFocusFallback = () => {};` }));
  } }] });
const code = bundle.outputFiles[0].text.replaceAll('from "vue"', `from "${import.meta.resolve('vue')}"`);
const { default: actualApp, metadataAccount, captureMutationPublication } = await import(`data:text/javascript;base64,${Buffer.from(code).toString('base64')}`);

// Self-contained client fixtures mirror the routed contract; no local database/evidence directory is needed.
const account = 'owner';
const trip = '22222222-2222-4222-8222-222222222222';
const region = '33333333-3333-8333-8333-333333333333';
const place = '44444444-4444-8444-8444-444444444444';
const area = '55555555-5555-8555-8555-555555555555';
const segment = '66666666-6666-8666-8666-666666666666';
const endpoint = `/api/trips/${trip}/editor`;
const waitFor = async check => {
  for (let turn = 0; turn < 75; turn++) {
    if (check()) return;
    await new Promise(resolve => setImmediate(resolve));
  }
  assert.fail('Planning fixture did not reach its next state');
};

/** Returns correlated replies and a separately read owner graph to the production Planning workflow. */
const servePlanning = (parent, write = async () => 'applied') => {
  let permit;
  let saved;
  const copy = value => JSON.parse(JSON.stringify(value));
  globalThis.c3ReadPlanningOwner = async () => {
    const graph = copy(parent.state);
    if (saved) {
      const { type, id } = permit.target;
      const row = type === 'trip' ? graph.metadata : graph[`${type}sById`]?.[id];
      if (row) row.planning = saved.value ?? null;
    }
    return graph;
  };
  globalThis.fetch = async (url, init) => {
    if (url.startsWith('/.well-known/')) return new Response('wayfarer-trip-dispatch-5-planning', { headers: { 'Cache-Control': 'no-store' } });
    if (init.method === 'POST') {
      const [type, id] = url.split('/').slice(-4, -2);
      permit = { ...JSON.parse(init.body), subjectId: account, adapter: 'web', kind: 'planning-save',
        tripId: trip, target: { type, id }, operationId: crypto.randomUUID(), executeBeforeUtc: '2026-11-30T12:00:00Z', proof: 'proof' };
      return Response.json(permit);
    }
    const request = JSON.parse(init.body);
    const state = await write(request);
    if (state === 'unknown') return Response.json({});
    const { proof, replacementCheck, ...identity } = permit;
    saved = request;
    return Response.json({ ...identity, state, historicalOutcome: state, futureEffects: false,
      completedAtUtc: '2026-11-30T11:59:00Z', receiptRetainUntilUtc: '2027-01-01T12:00:00Z',
      result: { parentId: request.expected.parentId, planningDigest: 'sha256:' + 'a'.repeat(64) } });
  };
};
/** Runs the concurrent action only after the Planning write reaches the fixture. */
const whilePlanningSaveIsPending = async (parent, draft, outcome, action) => {
  const dispatched = Promise.withResolvers();
  const reply = Promise.withResolvers();
  servePlanning(parent, () => {
    dispatched.resolve();
    return reply.promise;
  });
  const saving = parent.planningWorkspace.save(draft);
  try {
    await Promise.race([dispatched.promise, saving.then(() => {
      assert.fail(draft.error ?? 'Planning save finished before dispatch');
    })]);
    await action();
  } finally {
    reply.resolve(outcome);
    await saving;
  }
};
const metadata = (enabled = false) => ({ contributionPolicy: 'CC-BY-4.0', credits: [], id: trip, planning: null, name: 'Trip', notesHtml: '', isPublic: true,
  shareProgressEnabled: enabled, center: null, zoom: null, coverImage: null,
  updatedAt: '2026-10-23T10:00:00Z', publicUrl: '/Public/Trips/trip', progressPublicUrl: enabled ? '/Public/Trips/trip?progress=1' : null,
  originalValues: { contributionPolicy: 'CC-BY-4.0', credits: [], name: 'Trip', notesHtml: null, isPublic: true, center: null, zoom: null, coverImage: null } });
const initial = { replacementBase: 'r1.' + 'a'.repeat(64) + '.' + trip, ownerId: account, tripId: trip, metadata: metadata(), regionsById: {}, regionOrder: [], placesById: {}, placeOrderByRegionId: {},
  areasById: {}, areaOrderByRegionId: {}, segmentsById: {}, segmentOrder: [], tagsBySlug: {}, tagOrder: [],
  visitProgress: { totalPlaces: 0, visitedPlaces: 0, percentVisited: 0, placeSummariesByPlaceId: {}, historyRows: [] },
  options: { iconNames: [], markerColorClasses: [], transportModes: [], areaDefaults: { fillHex: '#ff6600' }, tag: { maxTags: 10, suggestionTake: 5 } },
  permissions: { canEditMetadata: true } };
const reply = (enabled, saved = metadata(enabled)) => JSON.stringify({ contract: 'bd2-1', success: true, data: saved, affected: { metadata: saved,
  regions: [], places: [], areas: [], segments: [], tags: [], regionOrder: null, segmentOrder: null, tagOrder: null,
  placeOrdersByRegionId: {}, areaOrdersByRegionId: {}, visitProgress: null, options: null },
  deletedIds: { regions: [], places: [], areas: [], segments: [], tags: [] }, warnings: [] });
// Publish refresh fixtures through the same complete-result path used by production saves.
const publishMetadata = (parent, metadata) => parent.applyMutation(JSON.parse(reply(false, metadata)));
// Reuse the host renderer from placeConditionalEditing; production templates and parent event scheduling run unchanged.
const withApp = async (action, authenticated = false) => {
  const previous = { window: globalThis.window, document: globalThis.document, fetch: globalThis.fetch, CSS: globalThis.CSS,
    Document: globalThis.Document, ShadowRoot: globalThis.ShadowRoot,
    c3Confirm: globalThis.c3Confirm, captureC3Component: globalThis.captureC3Component,
    c3ReadPlanningOwner: globalThis.c3ReadPlanningOwner, indexedDB: globalThis.indexedDB };
  const captured = {};
  const navigations = [];
  const confirmations = [];
  let approved = false;
  globalThis.captureC3Component = (name, bindings) => { captured[name] = proxyRefs(bindings); };
  globalThis.c3Confirm = async options => { confirmations.push(options); return approved; };
  // Vue text-model directives inspect the input root even in this non-DOM host.
  globalThis.Document = class {};
  globalThis.ShadowRoot = class {};
  globalThis.CSS = { escape: value => value };
  const custody = tripCustodyFixture();
  globalThis.indexedDB = custody.indexedDB;
  const mountRoot = { dataset: { accountId: account, tripId: trip } };
  globalThis.document = { getElementById: id => id === 'trip-editor-app' ? mountRoot : null, querySelector: () => null };
  // The mounted shell uses window events to publish Planning language availability.
  globalThis.window = Object.assign(new EventTarget(), {
    Sortable: { create: () => ({ destroy() {} }) }, matchMedia: () => ({ matches: false, addEventListener() {}, removeEventListener() {} }),
    location: { origin: 'https://editor.test', protocol: 'https:', assign: url => navigations.push(url) }
  });
  globalThis.fetch = async () => Response.json(initial, { headers: { 'X-Wayfarer-Trip-Dispatch': '3' } });
  const remove = node => {
    if (node?.parent) node.parent.children.splice(node.parent.children.indexOf(node), 1);
    if (node) node.parent = null;
  };
  const teleportBody = { children: [] };
  const renderer = createRenderer({ createElement: tag => ({ tagName: tag.toUpperCase(), style: {}, children: [], options: [],
    addEventListener() {}, removeEventListener() {}, setAttribute() {}, removeAttribute() {},
    getRootNode: () => globalThis.document }), createText: text => ({ text }), createComment: () => ({}),
    insert(node, parent, anchor) {
      remove(node);
      parent.children ??= [];
      const index = anchor ? parent.children.indexOf(anchor) : -1;
      parent.children.splice(index < 0 ? parent.children.length : index, 0, node);
      node.parent = parent;
    }, remove, setText: (node, text) => { node.text = text; },
    setElementText: (node, text) => { node.text = text; node.children = []; },
    patchProp: (node, key, _old, value) => { (node.props ??= {})[key] = value; }, querySelector: () => teleportBody, parentNode: node => node?.parent,
    nextSibling: node => node?.parent?.children[node.parent.children.indexOf(node) + 1] ?? null });
  const app = renderer.createApp(actualApp, { config: { editorEndpoint: endpoint,
    antiforgeryToken: 'anti', tripIndexUrl: '/User/Trip' } });
  const root = { children: [] };
  const componentErrors = [];
  app.config.errorHandler = error => { componentErrors.push(error.message); };
  if (authenticated) app.provide(metadataAccount, account);
  app.mount(root);
  try {
    for (let tick = 0; tick < 20 && !captured['MetadataEditor.vue']; tick++) await new Promise(done => setImmediate(done));
    const parent = captured['App.vue'];
    const editor = captured['MetadataEditor.vue'];
    assert.ok(editor, 'actual production Metadata owner mounted through App and TripSidebar');
    assert.equal(parent.error, null);
    await nextTick();
    await waitFor(() => proxyRefs(captured['PlanningEditor.vue']).draft?.loaded);
    await action({ parent, custody, editor, regionEditor: captured['RegionManager.vue'], segmentEditor: captured['SegmentManager.vue'], planning: captured['PlanningEditor.vue'], surface: captured['EditorSurface.vue'], navigations, confirmations,
      approve: value => { approved = value; },
      visibleText: () => textOf(root),
      button: label => descendants(root).find(node => node.tagName === 'BUTTON' && textOf(node) === label) });
  } finally {
    captured['App.vue']?.editorSurface.clearActiveTarget();
    app.unmount();
    await nextTick();
    Object.assign(globalThis, previous);
    assert.deepEqual(componentErrors, [], 'component exceptions must fail the mounted test');
  }
};

// Inspect the rendered production templates as well as the state owner's safety contract.
const descendants = node => [node, ...(node.children ?? []).flatMap(descendants)];
const textOf = node => [node.text ?? '', ...(node.children ?? []).map(textOf)].join('');

// WB1: production publication and application-controlled exit include separate Planning saves.
test('Planning-only edits report unsaved and Save & Exit requests explicit separate-save consent', () => withApp(async owner => {
  const { editor, planning, navigations, confirmations } = owner;
  planning.add();
  planning.draft.entries[0].when.value.local = '2027-03-02';
  await nextTick();
  assert.match(owner.surface.displayedStatus, /Planning.*unsaved/i);
  assert.equal(planning.workspace.hasChanges.value, true);
  let requests = 0;
  globalThis.fetch = async () => { requests++; throw new Error('unexpected request'); };
  await editor.backToTrips();
  assert.equal(requests, 0);
  assert.equal(navigations.length, 0);
  assert.equal(confirmations.length, 1);
  assert.match(confirmations[0].message, /separately/i);
  owner.approve(true);
  await editor.backToTrips();
  assert.equal(navigations.length, 1);
  assert.equal(planning.workspace.hasChanges.value, true);
}));

test('all five independent affected slices preserve newer acknowledged Planning and later drafts', () => withApp(async ({ parent, custody }) => {
  const graph = parent.state;
  graph.regionsById[region] = { id: region, planning: null };
  graph.placesById[place] = { id: place, regionId: region, planning: null };
  graph.areasById[area] = { id: area, regionId: region, planning: null };
  graph.segmentsById[segment] = { id: segment, planning: null };
  const result = JSON.parse(reply(false));
  result.affected.regions = [JSON.parse(JSON.stringify(graph.regionsById[region]))];
  result.affected.places = [JSON.parse(JSON.stringify(graph.placesById[place]))];
  result.affected.areas = [JSON.parse(JSON.stringify(graph.areasById[area]))];
  result.affected.segments = [JSON.parse(JSON.stringify(graph.segmentsById[segment]))];
  // Capture the actual dispatch boundary before Planning acknowledgements advance it.
  const publish = captureMutationPublication(endpoint + '/metadata/conditional');
  const drafts = [];
  for (const [kind, id] of [['metadata', trip], ['region', region], ['place', place], ['area', area], ['segment', segment]]) {
    const draft = parent.planningWorkspace.open({ kind, entityId: id, mode: 'edit' });
    await waitFor(() => draft.loaded);
    draft.entries.push({ id: `entry-${kind}`, when: { form: 'at', value: { precision: 'date', local: '2027-03-02' } } });
    servePlanning(parent);
    await parent.planningWorkspace.save(draft);
    assert.equal(draft.confirmed, true, `${draft.kind}: ${draft.error}`);
    draft.entries[0].when.value.local = '2027-03-03';
    await waitFor(() => custody.read(account, trip)?.planning.drafts[`${draft.kind}/${draft.id}`] !== undefined);
    drafts.push(draft);
  }
  publish(result);
  parent.applyMutation(result);
  for (const draft of drafts) {
    const entity = draft.kind === 'trip' ? parent.state.metadata : parent.state[`${draft.kind}sById`][draft.id];
    assert.equal(entity.planning.entries[0].when.value.local, '2027-03-02');
    assert.equal(draft.original.entries[0].when.value.local, '2027-03-02');
    assert.equal(draft.entries[0].when.value.local, '2027-03-03');
  }
}));

test('pending and uncertain Planning are visible in shared status and application exit consent', () => withApp(async owner => {
  const { planning, editor } = owner;
  planning.add();
  planning.draft.entries[0].when.value.local = '2027-03-02';
  await whilePlanningSaveIsPending(owner.parent, planning.draft, 'unknown', async () => {
    assert.match(owner.surface.displayedStatus, /Planning save pending/);
    await editor.backToTrips();
    assert.equal(owner.navigations.length, 0);
    assert.match(owner.confirmations.at(-1).message, /pending or unconfirmed/);
  });
  await nextTick();
  assert.match(owner.surface.displayedStatus, /Planning save not confirmed/);
  await editor.backToTrips();
  assert.equal(owner.navigations.length, 0);
  assert.equal(planning.draft.uncertain, true);
}));

test('authoritative deletion restricts the retained Planning draft to authored changes', () => withApp(async ({ parent, custody }) => {
  parent.state.areasById[area] = { id: area, regionId: region, planning: {
    format: 1, entries: [{ id: 'retained', label: 'former server label', when: { form: 'unknown' } }]
  } };
  const draft = parent.planningWorkspace.open({ kind: 'area', entityId: area, mode: 'edit' });
  await waitFor(() => draft.loaded);
  draft.entries[0].label = 'locally authored label';
  await waitFor(() => custody.read(account, trip)?.planning.drafts[`area/${area}`]);
  const deletion = JSON.parse(reply(false));
  deletion.deletedIds.areas = [area];
  parent.applyMutation(deletion);
  assert.equal(draft.deleted, true);
  assert.equal(draft.restricted, true);
  assert.deepEqual(draft.authored, [{ action: 'change', entry: 1, field: 'label', value: 'locally authored label' }]);
  assert.equal(parent.planningWorkspace.hasChanges.value, true);
}));

// Current authoritative Planning must refresh all five clean owners, without exchanging dirty originals.
const datedPlan = local => ({ format: 1, entries: [{ id: 'entry', when: { form: 'at', value: { precision: 'date', local } } }] });
const planningTargets = [['metadata', trip], ['region', region], ['place', place], ['area', area], ['segment', segment]];
const seedPlanningTargets = parent => {
  for (const [kind, id] of planningTargets.slice(1)) parent.state[`${kind}sById`][id] = { id, regionId: region, planning: null };
};
const currentPlanningResult = (parent, local) => {
  const result = JSON.parse(reply(false, { ...parent.state.metadata, planning: datedPlan(local) }));
  for (const [kind, id] of planningTargets.slice(1)) result.affected[`${kind}s`] = [{ ...parent.state[`${kind}sById`][id], planning: datedPlan(local) }];
  return result;
};
test('current authoritative publication refreshes five clean Planning owners and retains five dirty originals', () => withApp(async ({ parent }) => {
  seedPlanningTargets(parent);
  const drafts = planningTargets.map(([kind, entityId]) => parent.planningWorkspace.open({ kind, entityId, mode: 'edit' }));
  await waitFor(() => drafts.every(draft => draft.loaded));
  // Clean owner values refresh, and later typing keeps the edit-start comparison.
  for (const local of ['2027-03-09', '2027-03-10']) {
    const result = currentPlanningResult(parent, local);
    result.affected.places[0].regionId = 'current-parent';
    parent.applyMutation(result);
    for (const draft of drafts) {
      const entity = draft.kind === 'trip' ? parent.state.metadata : parent.state[`${draft.kind}sById`][draft.id];
      assert.equal(entity.planning.entries[0].when.value.local, local);
      assert.equal(draft.original.entries[0].when.value.local, '2027-03-09');
      if (draft.kind === 'place') assert.equal(draft.parentId, 'current-parent');
      assert.equal(draft.entries[0].when.value.local, local === '2027-03-09' ? local : '2027-03-15');
    }
    for (const draft of drafts) draft.entries[0].when.value.local = '2027-03-15';
  }
}));

test('late qualified Planning after authoritative deletion retains custody and protects exit', () => withApp(async ({ parent, editor, custody, confirmations, navigations }) => {
  seedPlanningTargets(parent);
  const draft = parent.planningWorkspace.open({ kind: 'area', entityId: area, mode: 'edit' });
  await waitFor(() => draft.loaded);
  draft.entries.push(...datedPlan('2027-03-02').entries);
  await whilePlanningSaveIsPending(parent, draft, 'applied', () => {
    const deletion = JSON.parse(reply(false));
    deletion.deletedIds.areas = [area];
    parent.applyMutation(deletion);
  });
  const stored = custody.read(account, trip);
  // The missing owner keeps its refresh barrier. Exact historical success consumes the submitted proposal.
  assert.equal(stored.structure.attempts.length, 1);
  const attempt = stored.structure.attempts[0];
  assert.equal(stored.planning.outcomes[attempt.permit.operationId].state, 'applied');
  assert.equal(stored.planning.drafts[`area/${area}`], undefined);
  assert.equal(draft.slot.generation, undefined);
  assert.equal(draft.original, null);
  assert.equal(draft.restricted, true);
  await editor.backToTrips();
  assert.equal(confirmations.length, 1);
  assert.equal(navigations.length, 0);
}));

test('real Segment ordering and independent affected graph replies cannot restore deleted identities', () => withApp(async ({ parent }) => {
  seedPlanningTargets(parent); parent.state.segmentOrder = [segment];
  const older = currentPlanningResult(parent, '2027-03-09'); older.affected.segmentOrder = [segment];
  const olderDispatch = captureMutationPublication(endpoint + '/segments/order');
  olderDispatch(older);
  const draft = parent.planningWorkspace.open({ kind: 'segment', entityId: segment, mode: 'edit' });
  draft.entries.push(...datedPlan('2027-03-02').entries);
  const deletion = JSON.parse(reply(false));
  for (const kind of ['regions', 'places', 'areas', 'segments']) deletion.deletedIds[kind] = Object.keys(parent.state[`${kind}ById`]);
  parent.applyMutation(deletion);
  parent.applyMutation(older);
  for (const kind of ['regions', 'places', 'areas', 'segments']) assert.deepEqual(Object.keys(parent.state[`${kind}ById`]), []);
  assert.deepEqual(parent.state.segmentOrder, []);
  assert.equal(draft.deleted, true); assert.equal(parent.planningWorkspace.hasChanges.value, true);
  // A normal later creation still publishes. Session deletion authority concerns the removed identities only.
  const created = JSON.parse(reply(false)); created.affected.areas = [{ id: 'new', regionId: 'new-region', planning: datedPlan('2027-05-01') }];
  parent.applyMutation(created); assert.ok(parent.state.areasById.new);
}));

// The typed receipt transport reads current owner state. A delayed publication can still arrive after a newer deletion.
test('mounted Segment order publication cannot undo independent row deletion', () => withApp(async ({ parent }) => {
  const segmentRow = { id: segment, tripId: 'trip', route: null, mode: 'Walk', displayOrder: 1, externalRouting: null };
  parent.state.segmentsById[segment] = segmentRow;
  parent.state.segmentOrder = [segment];
  const older = JSON.parse(reply(false));
  older.affected.segments = [segmentRow];
  older.affected.segmentOrder = [segment];
  const deletion = JSON.parse(reply(false));
  deletion.deletedIds.segments = [segment];
  deletion.affected.segmentOrder = [];
  parent.applyMutation(deletion);
  parent.applyMutation(older);
  await nextTick();
  assert.equal(parent.state.segmentsById[segment], undefined);
  assert.deepEqual(parent.state.segmentOrder, []);
}));

test('late comparison review cannot exchange an original after the target is deleted', () => withApp(async ({ parent }) => {
  seedPlanningTargets(parent);
  const draft = parent.planningWorkspace.open({ kind: 'area', entityId: area, mode: 'edit' });
  await waitFor(() => draft.loaded);
  draft.entries.push(...datedPlan('2027-03-02').entries);
  const staleGraph = JSON.parse(JSON.stringify(parent.state));
  staleGraph.areasById[area].planning = datedPlan('2027-03-09');
  let settle;
  servePlanning(parent);
  globalThis.c3ReadPlanningOwner = () => new Promise(done => { settle = done; });
  const reviewing = parent.planningWorkspace.review(draft);
  await waitFor(() => typeof settle === 'function');
  const deletion = JSON.parse(reply(false));
  deletion.deletedIds.areas = [area];
  parent.applyMutation(deletion);
  settle(staleGraph);
  await assert.rejects(reviewing, { reason: 'stale' });
  assert.equal(draft.original, null);
  assert.equal(draft.deleted, true);
  assert.equal(draft.comparison, undefined);
  assert.equal(parent.planningWorkspace.hasChanges.value, true);
}));

/** Review the pending settings together with Notes after a replacement. */
async function adoptWithNotes({ draft, custody: owner }, custody) {
  draft.notesHtml = 'Ferry';
  await owner.persist();
  const calls = [];
  globalThis.fetch = async (_, init) => {
    calls.push(init.method ?? 'GET');
    return Response.json({ subjectId: account, replacementBase: 'r1.' + 'b'.repeat(64) + '.' + trip,
      metadata: metadata(), tags: [] });
  };
  await owner.recover();
  await owner.adopt('notesHtml');
  const before = custody.read(account, trip);
  assert.deepEqual(before.review, []);
  return { before, calls };
}

/** The mounted editor must catch edits even when persistence only sees the reversion. */
test('a reviewed Name stays with Notes through a rapid edit and a persisted return to baseline', () =>
  withApp(async ({ editor, custody }) => {
    const { draft, custody: owner } = editor;
    await waitFor(() => owner.ready.value && !owner.busy.value);
    draft.name = 'Port';
    const { before, calls } = await adoptWithNotes(editor, custody);
    assert.ok(before.fields.name.attribution);
    // New settings stay ordinary until they appear in the next adopted comparison.
    draft.coverImageRawUrl = 'https://example.test/cover.jpg';
    draft.tags = ['Sailing'];
    draft.shareProgressEnabled = true;
    await owner.persist();
    assert.deepEqual(custody.read(account, trip).review, []);

    // Two changes before the first capture still invalidate the approved generation.
    draft.name = 'Port2';
    draft.name = 'Port';
    await editor.save(false);
    const changed = custody.read(account, trip);
    assert.ok(changed.review.includes('name'));
    assert.ok(changed.fields.name.authoredRevision > before.fields.name.authoredRevision);
    await owner.adopt('name');
    const renewed = custody.read(account, trip);
    assert.deepEqual(renewed.review, []);
    assert.ok(renewed.fields.coverImage.attribution);
    assert.equal(renewed.fields.tags.attribution, undefined);
    assert.equal(renewed.fields.shareProgressEnabled.attribution, undefined);
    draft.name = 'Trip';
    await owner.persist();
    assert.deepEqual(custody.read(account, trip).fields.name.attribution, before.fields.name.attribution);
    draft.name = 'Different';
    // The visible comparison still says Trip until the pending edit reaches storage.
    await owner.adopt('name');
    await editor.save(false);
    const held = custody.read(account, trip);
    assert.ok(held.review.includes('name'));
    assert.equal(held.fields.name.desired.name, 'Different');
    assert.deepEqual(held.attempts, []);
    assert.deepEqual(calls, ['GET', 'GET', 'GET']);
  }, true));

/** In-place contributor edits must not change the proposal used to detect a reversal. */
test('a contributor reversal while a tag write is queued requires renewed Notes review', () =>
  withApp(async ({ editor, custody }) => {
    const { draft, custody: owner } = editor;
    await waitFor(() => owner.ready.value && !owner.busy.value);
    draft.credits.push({ contributor: 'Ariadne', sourceTitle: 'Guide', licence: 'CC0', licenceUrl: null,
      notices: null, modifications: null, sourceUrl: null });
    const { before, calls } = await adoptWithNotes(editor, custody);
    assert.ok(before.fields.credits.attribution);
    calls.length = 0;

    // Hold the tag write at open so the two input turns precede the next durable capture.
    const pending = {};
    globalThis.indexedDB = { open: () => pending };
    draft.tags = ['Sailing'];
    await waitFor(() => pending.onsuccess);
    globalThis.indexedDB = custody.indexedDB;
    draft.credits[0].contributor = 'Ariadne2';
    await new Promise(resolve => setImmediate(resolve));
    const retained = owner.drafts.value.credits;
    assert.deepEqual(retained, before.fields.credits);
    assert.notEqual(toRaw(draft.credits), retained.desired.credits);
    draft.credits[0].contributor = 'Ariadne';
    const request = custody.indexedDB.open();
    request.onsuccess = () => {
      pending.result = request.result;
      pending.onsuccess();
    };

    await editor.save(false);
    const held = custody.read(account, trip);
    assert.ok(held.fields.credits.authoredRevision > before.fields.credits.authoredRevision);
    assert.deepEqual(held.review, ['credits']);
    assert.deepEqual(held.fields.tags.desired.tags, ['Sailing']);
    assert.deepEqual(held.attempts, []);
    assert.deepEqual(calls, []);

    await owner.adopt('credits');
    await owner.persist();
    const renewed = custody.read(account, trip);
    assert.deepEqual(renewed.review, []);
    assert.equal(renewed.fields.credits.authoredRevision, held.fields.credits.authoredRevision);
    assert.notEqual(toRaw(draft.tags), owner.drafts.value.tags.desired.tags);
    assert.deepEqual(calls, ['GET']);
  }, true));
