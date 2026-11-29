import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { parse, compileScript, compileTemplate } from '@vue/compiler-sfc';
import { build } from 'esbuild';
import { createRenderer, nextTick, proxyRefs } from 'vue';

// Mount the actual App -> TripSidebar -> SegmentManager queue; substitute only map, editor DOM and unrelated leaves.
const bundle = await build({ stdin: { contents: 'export { default } from "./App.vue";', loader: 'ts',
  resolveDir: 'ClientApps/trip-editor/src' }, bundle: true, write: false, format: 'esm', platform: 'node', external: ['vue'],
  plugins: [{ name: 'segment-parent-tree', setup(builder) {
    // The mounted form owns intent and the synchronous handoff predicate. Browser and routed tests own custody and HTTP.
    builder.onLoad({ filter: /segmentDispatch\.ts$/ }, () => ({ contents: `
      export const segmentDraftOriginals = (graph, id) => ({
        order: graph.segmentReceiptOriginals.segmentOrder,
        duration: id ? graph.segmentReceiptOriginals.durations[id] : undefined,
        anchors: () => graph.segmentReceiptOriginals.anchors
      });
      export const aggregateSegmentPlan = (endpoint, tripId, id, request, anchors, order, duration, localId) => ({
        route: { kind: id ? 'segment-save' : 'segment-create', method: id ? 'PUT' : 'POST',
          path: id ? endpoint + '/segments/' + id + '/receipt' : endpoint + '/segments/receipt',
          target: { type: id ? 'segment' : 'trip', id: id ?? tripId } }, localId: id ? undefined : localId,
        payload: { expected: { anchors, ...(id ? request.durationChange ? { durationToken: duration.durationToken } : {} : { segmentOrder: order }) },
          value: request }
      });
      export const stageSegment = async (endpoint, plan, session) => globalThis.stageSegmentForTest(plan, session);
      export const sendSegment = (_, __, plan, current) => globalThis.sendSegmentForTest(plan, current);
      export const deleteProtectedSegment = () => { throw new Error('Unexpected delete'); };
      export const orderProtectedSegments = () => { throw new Error('Unexpected reorder'); };
    ` }));
    builder.onLoad({ filter: /\.vue$/ }, async args => {
      // The layout-only wrapper passes both slots through; browser tests own its DOM geometry.
      if (/TripSidebarLayout\.vue$/.test(args.path)) return { contents: `export default { props: ['surfaceMode'], setup(_, { slots }) {
        return () => [slots.default?.(), slots.map?.()];
      } };` };
      if (/SegmentEditorSurface\.vue$/.test(args.path)) return { contents: `export default { setup(_, context) {
        context.expose({ focusNotes() {}, focusRouteAction: () => false }); return () => null;
      } };` };
      if (!/(?:App|TripSidebar|SegmentManager)\.vue$/.test(args.path)) return { contents: 'export default { render: () => null };' };
      const { descriptor } = parse(await readFile(args.path, 'utf8'), { filename: args.path });
      const script = compileScript(descriptor, { id: args.path, genDefaultAs: '__component' });
      const template = compileTemplate({ source: descriptor.template.content, filename: args.path, id: args.path,
        compilerOptions: { bindingMetadata: script.bindings } });
      return { loader: 'ts', contents: `${script.content}\n${template.code}\n__component.render = render;
        const setup = __component.setup;
        __component.setup = (props, context) => {
          const bindings = setup(props, context);
          globalThis.captureSegmentComponent(${JSON.stringify(args.path.split('/').at(-1))}, bindings);
          return bindings;
        }; export default __component;` };
    });
    builder.onLoad({ filter: /leafletAdapter\.ts$/ }, () => ({ contents: `export const createTripEditorMap = () => ({
      render() {}, dispose() {}, clearSearchPreview() {}, selectPlace() {}, selectSegment() {}, setSegmentPresentation() {}, setSegmentDraftPreview: (_state, preview) => { globalThis.segmentRoutePreview = preview; },
      setPlaceDraftPreview() {}, setSegmentRouteWorkState() {},
      startSegmentRouteWork: options => { globalThis.segmentMapWork = options; return () => {}; } });
      export const hasAnyGeometry = () => true; export const hasSavedTripView = () => false;
      export const canFocusActiveEntity = () => true;` }));
    builder.onLoad({ filter: /notesHtml\.ts$/ }, () => ({ contents: 'export const normalizeNotesHtml = value => value ?? "";' }));
    builder.onLoad({ filter: /useConfirmDialog\.ts$/ }, () => ({ contents: `export const confirm = options => globalThis.segmentConfirm(options);
      export const disposeConfirmDialogHost = () => {}; export const setConfirmDialogFocusFallback = () => {};` }));
  } }] });
const code = bundle.outputFiles[0].text.replaceAll('from "vue"', `from "${import.meta.resolve('vue')}"`);
const actualApp = (await import(`data:text/javascript;base64,${Buffer.from(code).toString('base64')}`)).default;
const tripId = '85bc50f0-3d9d-4eaf-a40a-2d5f600be729';
const id = '92dc431e-b6e1-485d-989d-4edda1862142';
const route = { type: 'LineString', coordinates: [[0, 0], [1, 1], [2, 2]] };
const segment = (overrides = {}) => {
  const value = { title: null, id, tripId, fromPlaceId: 'from', toPlaceId: 'to', waypointPlaceIds: ['waypoint'],
    waypointRouteVertexIndices: [1], mode: 'walk', transportProfileId: 'profile', hasCustomRoute: true,
    estimatedDistanceKm: 20, estimatedDurationMinutes: 90, estimatedDurationSource: 'Manual', notesHtml: '',
    route, effectiveRoute: route, originalRouteToken: 'original-route', aggregateConcurrencyToken: 'original-aggregate', displayOrder: 1,
    capabilities: { canEdit: true, canDelete: true }, ...overrides };
  value.originalValues = { title: value.title, ...(value.originalValues ?? { notesHtml: value.notesHtml || null }) };
  return value;
};
const envelope = data => ({ success: true, data, affected: { metadata: null, regions: [], places: [], areas: [],
  segments: data ? [data] : [], tags: [], placeOrdersByRegionId: {}, areaOrdersByRegionId: {},
  regionOrder: null, segmentOrder: null, tagOrder: null, visitProgress: null, options: null },
  deletedIds: { regions: [], places: [], areas: [], segments: [], tags: [] }, warnings: [] });
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const withApp = async action => {
  const previous = { window: globalThis.window, document: globalThis.document, fetch: globalThis.fetch, CSS: globalThis.CSS,
    segmentConfirm: globalThis.segmentConfirm, captureSegmentComponent: globalThis.captureSegmentComponent,
    stageSegmentForTest: globalThis.stageSegmentForTest, sendSegmentForTest: globalThis.sendSegmentForTest };
  const captured = {};
  globalThis.captureSegmentComponent = (name, bindings) => { captured[name] = proxyRefs(bindings); };
  globalThis.segmentConfirm = async () => false;
  const stages = [];
  globalThis.stageSegmentForTest = (plan, session) => { stages.push({ plan, session }); };
  globalThis.sendSegmentForTest = async () => { throw new Error('Unexpected Segment dispatch'); };
  globalThis.CSS = { escape: value => value };
  globalThis.document = { getElementById: () => null, querySelector: () => null };
  globalThis.window = { matchMedia: () => ({ matches: false, addEventListener() {}, removeEventListener() {} }),
    Sortable: { create: () => ({ destroy() {} }) } };
  const initial = { tripId, metadata: { name: 'Trip', notesHtml: '', updatedAt: '2026-10-21T00:00:00Z' },
    regionsById: {}, regionOrder: [], areasById: {}, areaOrderByRegionId: {},
    placesById: Object.fromEntries(['from', 'waypoint', 'to'].map((id, i) => [id, { id, name: id, location: { longitude: i, latitude: i } }])),
    placeOrderByRegionId: {}, segmentsById: { [id]: segment() }, segmentOrder: [id], tagsBySlug: {}, tagOrder: [],
    segmentReceiptOriginals: { anchors: [], segmentOrder: [{ id, displayOrder: 1 }],
      durations: { [id]: { durationToken: 'opened-duration-token', canSetManual: true } }, materialTokens: {} },
    options: { transportModes: [{ value: 'walk', label: 'Walk' }] }, permissions: { canEditSegments: true }, visitProgress: {} };
  globalThis.fetch = async () => new Response(JSON.stringify(initial));
  const renderer = createRenderer({ createElement: tag => ({ tagName: tag.toUpperCase(), style: {},
    addEventListener() {}, removeEventListener() {}, setAttribute() {}, removeAttribute() {} }), createText: () => ({}), createComment: () => ({}),
    insert() {}, remove() {}, setText() {}, setElementText() {}, patchProp() {}, parentNode: () => ({}), nextSibling: () => null });
  const app = renderer.createApp(actualApp, { config: { editorEndpoint: `/api/trips/${tripId}/editor`, antiforgeryToken: 'anti', tripIndexUrl: '/User/Trip' } });
  app.mount({});
  try {
    for (let tick = 0; tick < 20 && !captured['SegmentManager.vue']; tick++) await new Promise(done => setImmediate(done));
    const parent = captured['App.vue'];
    const editor = captured['SegmentManager.vue'];
    assert.ok(editor, 'actual production Segment owner mounted through App and TripSidebar');
    parent.editorSurface.clearActiveTarget();
    await action({ parent, editor, stages, initial });
  } finally {
    await nextTick();
    await nextTick();
    captured['App.vue']?.editorSurface.clearActiveTarget();
    app.unmount();
    await nextTick();
    Object.assign(globalThis, previous);
    delete globalThis.segmentMapWork;
    delete globalThis.segmentRoutePreview;
  }
};


test('mounted scalar Save keeps the edit-start Title and nullable Notes originals across refresh', () =>
  withApp(async ({ parent, editor, stages, initial }) => {
    await editor.openEdit(parent.state.segmentsById[id]);
    editor.draft.notesHtml = 'Authored Notes';
    editor.draft.title = 'Authored title';
    parent.applyMutation(envelope(segment({ notesHtml: 'Other device' })));
    await nextTick();

    globalThis.sendSegmentForTest = async (plan, current) => {
      assert.equal(current(), true);
      assert.equal(plan.route.method, 'PATCH');
      assert.equal(plan.route.path, `/api/trips/${tripId}/editor/segments/${id}/conditional/receipt`);
      assert.deepEqual(plan.payload, {
        expected: { notesHtml: null, title: null },
        changes: { notesHtml: 'Authored Notes', title: 'Authored title' }
      });
      return { ...envelope(segment({ notesHtml: 'Authored Notes', title: 'Authored title' })),
        segmentReceiptOriginals: initial.segmentReceiptOriginals };
    };
    await editor.saveDraft();
    assert.equal(stages.at(-1).plan.route.kind, 'segment-fields');
    assert.equal(parent.state.segmentsById[id].title, 'Authored title');
    assert.equal(editor.isSaving, false);
  }));

for (const first of ['segment-fields', 'segment-save']) {
  test(`mounted ${first} permit cannot hand off after the same form changes modes`, () =>
    withApp(async ({ parent, editor, stages }) => {
      await editor.openEdit(parent.state.segmentsById[id]);
      editor.draft.title = 'Before permit';
      if (first === 'segment-save') editor.draft.durationIntent = 'resetAutomatic';
      const paused = deferred();
      const release = deferred();
      const writes = [];
      globalThis.sendSegmentForTest = async (plan, current) => {
        paused.resolve();
        await release.promise;
        if (current()) writes.push(plan);
        return null;
      };
      const save = editor.saveDraft();
      await paused.promise;
      assert.equal(stages.at(-1).plan.route.kind, first);
      const prior = stages.at(-1);
      editor.draft.durationIntent = first === 'segment-save' ? 'keep' : 'resetAutomatic';
      assert.equal(stages.at(-1).session, prior.session);
      assert.notEqual(stages.at(-1).plan.route.kind, prior.plan.route.kind);
      release.resolve();
      await save;
      assert.deepEqual(writes, []);
      assert.equal(editor.draft.title, 'Before permit');
      assert.equal(editor.isSaving, false);
    }));
}

test('mounted duration-only Save uses stored route, original token, and explicit Automatic Reset', () =>
  withApp(async ({ parent, editor, initial }) => {
    await editor.openEdit(parent.state.segmentsById[id]);
    editor.draft.durationIntent = 'resetAutomatic';
    globalThis.sendSegmentForTest = async (plan, current) => {
      assert.equal(current(), true);
      assert.equal(plan.route.kind, 'segment-save');
      assert.deepEqual(plan.payload.value.route, route);
      assert.deepEqual(plan.payload.value.durationChange, { kind: 'resetAutomatic' });
      assert.equal(plan.payload.value.originalRouteToken, 'original-route');
      assert.equal(plan.payload.expected.durationToken, 'opened-duration-token');
      assert.equal(plan.payload.value.changes, undefined);
      return { ...envelope(segment({ estimatedDurationSource: 'Automatic' })),
        segmentReceiptOriginals: initial.segmentReceiptOriginals };
    };
    await editor.saveDraft();
    assert.equal(parent.state.segmentsById[id].estimatedDurationSource, 'Automatic');
    assert.equal(editor.draft.durationIntent, 'keep');
  }));

test('created Segment replaces the form identity and releases the saving indicator', () =>
  withApp(async ({ parent, editor, initial }) => {
    await editor.openCreate();
    editor.draft.title = 'New Segment';
    const createdId = '679c10f9-b53d-4676-a194-839749060c54';
    globalThis.sendSegmentForTest = async (plan, current) => {
      assert.equal(current(), true);
      assert.equal(plan.route.kind, 'segment-create');
      const result = envelope(segment({ id: createdId, title: 'New Segment' }));
      result.affected.segmentOrder = [id, createdId];
      return { ...result, segmentReceiptOriginals: initial.segmentReceiptOriginals };
    };
    await editor.saveDraft();
    assert.equal(parent.state.segmentsById[createdId].title, 'New Segment');
    assert.equal(editor.isSaving, false);
  }));
