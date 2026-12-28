import assert from 'node:assert/strict';
import test from 'node:test';
import { mountLifecycleRecovery, importHoldKey } from '../../wwwroot/js/Areas/User/Trip/lifecycleRecovery.js';
import { createTripImporter } from '../../wwwroot/js/Areas/User/Trip/tripImportClient.js';
import { reserveLifecycle, captureLifecycleScopes, listLifecycle, readLifecycleDraft, persistLifecycleDraft, settleLifecycle } from '../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';
import { deleteInput, issueLifecycle, lookupLifecycle, sendRetainedLifecycle, lifecycleMessage } from '../../wwwroot/js/Areas/User/Trip/lifecycleClient.js';
import { allPlanning } from '../../wwwroot/js/Areas/User/Trip/planningPreflight.js';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';

const account = 'owner';
const trip = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const instance = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const endpoint = kind => '/api/trip-lifecycle/web/' + kind;
const reply = (value, status = 200) => Response.json(value, { status });
const permitFor = (kind, scope) => ({
  contract: 'trip-lifecycle-receipt-1', subjectId: account, adapter: 'web', kind, scope,
  requestDigest: 'sha256:' + 'a'.repeat(64), operationId: crypto.randomUUID(),
  executeBeforeUtc: '2099-01-01T00:00:00Z', proof: 'fixture-only-proof'
});

/** Minimal DOM for mounting the production recovery row and exercising its controls. */
class Element {
  constructor(tagName, dataset = {}) {
    this.tagName = tagName;
    this.dataset = dataset;
    this.children = [];
    this.handlers = new Map();
    this.isConnected = true;
  }
  addEventListener(name, fn) { this.handlers.set(name, fn); }
  setAttribute() {}
  append(...children) { this.children.push(...children); }
  replaceChildren(...children) {
    for (const child of this.children) child.isConnected = false;
    this.children = children;
  }
  querySelector() { return { value: 'fixture-page-token' }; }
  async click() { await this.handlers.get('click')(); }
}

function surface(dataset) {
  const values = new Map();
  globalThis.sessionStorage = { getItem: key => values.get(key) ?? null,
    setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
  globalThis.indexedDB = tripCustodyFixture().indexedDB;
  globalThis.window = Object.assign(new EventTarget(), { confirm: () => true });
  const authority = new Element('div', { subjectId: account });
  globalThis.document = { querySelector: () => ({ value: 'fixture-page-token' }),
    getElementById: id => id === 'browser-antiforgery' ? authority : null,
    createElement: tag => new Element(tag) };
  return new Element('div', dataset);
}

async function recoveryButton(root) {
  await new Promise(resolve => setImmediate(resolve));
  return root.children[0].children.find(node => node.tagName === 'button');
}

test('looking up an old KML result preserves the new unsent file and review', async () => {
  const root = surface({ import: '' });
  const permit = permitFor('kml-import', [null]);
  const { proof, ...correlation } = permit;
  const evidence = { ...correlation, state: 'applied', historicalOutcome: 'applied',
    futureEffects: false, completedAtUtc: '2026-12-01T00:00:00Z',
    result: { format: 1, outcome: 'importCreated', tripId: trip } };
  const lookup = Promise.withResolvers();
  const started = Promise.withResolvers();
  const requests = [];
  sessionStorage.setItem(importHoldKey(account), JSON.stringify({
    version: 1, account, permit, fileDigest: 'sha256:original',
    input: { kind: 'kml-import', scope: [null], shape: 'multipart', body: 'mode=Auto' },
    evidence
  }));
  globalThis.fetch = async (url, init) => {
    requests.push([init?.method ?? 'GET', url]);
    if (url === endpoint('kml-import') + '/operations/' + permit.operationId) {
      started.resolve();
      return lookup.promise;
    }
    if (url === endpoint('kml-import') + '/operations') return reply({ code: 'trip-write-upgrade-required' }, 409);
    if (url === '/User/Trip/ReviewImport') return reply({ status: 'review', review: {
      tripId: trip, token: 'new-review', planning: [{ key: 'trip/root', state: 'conflict',
        choices: [{ action: 'keep', token: 'keep' }, { action: 'use', token: 'use' }] }]
    } });
    if (url === '/User/Trip/DeleteConfirmation/' + trip) return reply({ id: trip, tripInstanceId: instance });
    assert.fail('Unexpected request ' + url);
  };
  const importer = createTripImporter({ fetchImpl: fetch, showError() {}, onRedirect() { assert.fail('unexpected redirect'); } },
    { storage: sessionStorage, owner: account });
  window.addEventListener('trip-import-lifecycle-settled', importer.refresh);
  mountLifecycleRecovery(root);
  const check = (await recoveryButton(root)).click();
  await started.promise;

  const newer = new File(['new fixture content'], 'newer.kml');
  await importer.upload(newer);
  await importer.update();
  importer.choose('trip/root', 'use');
  assert.equal(importer.state.file, newer);
  assert.equal(importer.state.review.token, 'new-review');
  assert.equal(importer.state.choices.get('trip/root'), 'use');
  lookup.resolve(reply(evidence));
  await check;

  assert.equal(requests.filter(([, url]) => url.endsWith('/write')).length, 0);
  assert.equal(importer.state.recoveredTripId, trip);
  assert.deepEqual({ file: importer.state.file?.name, review: importer.state.review?.token, choices: [...importer.state.choices] },
    { file: newer.name, review: 'new-review', choices: [['trip/root', 'use']] });
});

test('My Trips Delete recovery only looks up the original attempt', async () => {
  const root = surface({ import: '' });
  const kind = 'trip-delete';
  const permit = permitFor(kind, [trip, instance]);
  const { proof, ...correlation } = permit;
  const evidence = { ...correlation, state: 'unobserved', futureEffects: true, historicalOutcome: 'unknown' };
  const requests = [];
  const scopes = [[trip, allPlanning]];
  const scopeGenerations = await captureLifecycleScopes(account, scopes);
  await reserveLifecycle({ account, operationId: permit.operationId, input: deleteInput(trip, instance, 'list'),
    permit, scopes, scopeGenerations, slot: JSON.stringify([kind, permit.scope]) }, () => true);
  globalThis.fetch = async (url, init) => {
    requests.push([init?.method ?? 'GET', url]);
    if (url === endpoint(kind) + '/operations/' + permit.operationId) return reply(evidence);
    if (url === endpoint(kind) + '/write') return reply(evidence);
    assert.fail('Unexpected request ' + url);
  };
  mountLifecycleRecovery(root);
  await (await recoveryButton(root)).click();
  const action = root.children[0].children.at(-1).children.find(node => node.tagName === 'button');
  if (action) await action.click();
  assert.deepEqual(requests.map(([method]) => method), ['GET']);
  assert.equal(action, undefined);
});

/** One pending public Clone with the exact fields stored by the form dispatcher. */
async function pendingClone(executeBeforeUtc = '2026-01-01T00:15:00Z') {
  const permit = { ...permitFor('clone', [trip]), requestDigest: 'sha256:' + 'a'.repeat(64),
    executeBeforeUtc };
  const { proof, ...identity } = permit;
  const input = { kind: 'clone', scope: [trip], shape: 'form', body: 'receiptContract=' + permit.contract + '&id=' + trip };
  const attempt = { account, operationId: permit.operationId, input, permit, scopes: [], slot: JSON.stringify(['clone', [trip]]) };
  await reserveLifecycle(attempt, () => true);
  return { attempt, identity };
}

const refusal = { state: 'terminalUnapplied', historicalOutcome: 'unapplied', futureEffects: false,
  code: 'clone-attribution-invalid', completedAtUtc: '2026-01-01T00:00:00.123456Z', receiptRetainUntilUtc: '2099-02-01T00:15:00Z' };
const retired = { state: 'retired', historicalOutcome: 'unknown', futureEffects: false, observedAtUtc: '2026-03-01T00:00:00Z' };
const feedback = 'No copy was created. Wayfarer can’t include all required credits for this Trip.';

/** Mirror the Web projection with an inline Trip mapping and no private Planning. */
function cloned(identity) {
  const effects = [{ kind: 'trip', source: 'a', sourceId: trip, destinationId: instance, decision: 'included',
    parentId: null, order: null, planning: null, route: null }];
  return { ...identity, state: 'applied', historicalOutcome: 'applied', futureEffects: false,
    completedAtUtc: refusal.completedAtUtc, receiptRetainUntilUtc: refusal.receiptRetainUntilUtc,
    result: { format: 1, outcome: 'cloned', tripId: instance, continuation: 'edit', mediaOmitted: true,
      updatedAtUtc: refusal.completedAtUtc, keepOwnBasePlanning: false, creditsDigest: identity.requestDigest, effects } };
}

test('contradictory Clone evidence holds the original reservation through submission and Save Recovery', async () => {
  const root = surface({ readOnly: '' });
  const { attempt, identity } = await pendingClone();
  const valid = cloned(identity);
  const { result } = valid;
  const [mapping] = result.effects;
  const paged = { ...valid, result: { ...result, effects: undefined },
    manifest: { format: 1, rowCount: 129, pageCount: 2, digest: result.creditsDigest } };
  const wrongTrip = { ...valid, result: { ...result, tripId: crypto.randomUUID() } };
  const closed = { ...identity, ...refusal, completedAtUtc: identity.executeBeforeUtc };
  const tag = { kind: 'tag', id: crypto.randomUUID(), effect: 'joined' };
  const invalid = [wrongTrip, { ...valid, completedAtUtc: identity.executeBeforeUtc },
    { ...paged, manifest: { ...paged.manifest, digest: [result.creditsDigest] } },
    { ...paged, manifest: { ...paged.manifest, pageCount: 1 } },
    ...[{ creditsDigest: [result.creditsDigest] }, { keepOwnBasePlanning: true }, { originId: trip },
      { effects: [tag] }, { effects: [mapping, mapping] }, { effects: [mapping, null] },
      { effects: [{ ...mapping, sourceId: instance }] }, { effects: [mapping, { ...tag, id: [tag.id] }] }
    ].map(change => ({ ...valid, result: { ...result, ...change } }))];
  for (const value of [...invalid, closed]) {
    const send = async () => reply(value, value === closed ? 400 : 200);
    await assert.rejects(sendRetainedLifecycle(attempt, 'token', send), { code: 'unknown' });
  }
  await assert.rejects(pendingClone(), /attempt-held/);
  mountLifecycleRecovery(root);
  const check = await recoveryButton(root);
  const [, status, , actions] = root.children[0].children;
  for (const value of [wrongTrip, closed]) {
    globalThis.fetch = async () => reply(value);
    await check.click();
    assert.match(status.textContent, /unconfirmed/);
    assert.equal(actions.children.length, 0);
    await assert.rejects(pendingClone(), /attempt-held/);
  }
  assert.equal((await listLifecycle(account))[0].evidence, undefined);
});

test('inline Clone permits saved children, optional fallback, route and tag joins', async () => {
  surface({});
  const { identity, attempt } = await pendingClone();
  const valid = cloned(identity);
  const { result } = valid;
  const [root] = result.effects;
  const child = (kind, parentId, order) => ({ ...root, kind, parentId, order,
    sourceId: crypto.randomUUID(), destinationId: crypto.randomUUID() });
  const region = child('region', instance, 0);
  result.fallbackRegionId = region.destinationId;
  const segment = child('segment', instance, 1);
  segment.route = { id: segment.destinationId, displayOrder: 1, anchors: [], waypoints: [],
    route: { storedDigest: null, effectiveDigest: null } };
  result.effects.push(region, child('place', region.destinationId, null), child('area', region.destinationId, 2),
    segment, { kind: 'tag', id: crypto.randomUUID(), effect: 'joined' });
  assert.deepEqual(await lookupLifecycle(attempt.permit, async () => reply(valid)), valid);
});

test('Clone completion compares all UTC fractional digits on write and lookup', async () => {
  surface({});
  const { attempt, identity } = await pendingClone('2026-01-01T00:00:00.123457Z');
  const valid = cloned(identity);
  for (const completedAtUtc of ['2026-01-01T00:00:00.1234570Z', '2026-01-01T00:00:00.1234571Z']) {
    await assert.rejects(lookupLifecycle(attempt.permit, async () => reply({ ...valid, completedAtUtc })), { code: 'unknown' });
    await assert.rejects(sendRetainedLifecycle(attempt, 'token', async () =>
      reply({ ...identity, ...refusal, completedAtUtc }, 400)), { code: 'unknown' });
  }
  // Keep the earlier completion valid at the exact retention boundary, down to a wire tick.
  const earlier = { ...identity, ...refusal, receiptRetainUntilUtc: '2026-01-31T00:00:00.123457Z' };
  const short = { ...earlier, receiptRetainUntilUtc: '2026-01-31T00:00:00.1234569Z' };
  await assert.rejects(lookupLifecycle(attempt.permit, async () => reply(short)), { code: 'unknown' });
  assert.deepEqual(await lookupLifecycle(attempt.permit, async () => reply(earlier)), earlier);
  assert.deepEqual(await sendRetainedLifecycle(attempt, 'token', async () => reply(valid)), valid.result);
  await pendingClone();
});

test('only a complete Clone refusal settles a write or lookup and explains the credits', async () => {
  const root = surface({ readOnly: '' });
  const { attempt, identity } = await pendingClone();
  const valid = { ...identity, ...refusal };
  const duplicate = () => new Response('{"co\\u0064e":"other",' + JSON.stringify(valid).slice(1), { status: 400 });
  for (const send of [duplicate, () => reply(valid, 500), () => reply(valid), () => reply(valid, 409),
    ...[{ completedAtUtc: undefined }, { receiptRetainUntilUtc: undefined }, { completedAtUtc: '2026-02-30T00:00:00Z' },
      { receiptRetainUntilUtc: refusal.completedAtUtc }, { historicalOutcome: 'unknown' }, { futureEffects: true },
      { code: 'invalid' }, { manifest: {} }, { result: null }, { scope: [instance] }, { subjectId: 'other' },
      { operationId: undefined }, { state: 'retired' }].map(change => () => reply({ ...valid, ...change }, 400))]) {
    await assert.rejects(sendRetainedLifecycle(attempt, 'token', send), { code: 'unknown' });
    assert.equal((await listLifecycle(account))[0].evidence, undefined);
  }
  mountLifecycleRecovery(root);
  const check = await recoveryButton(root);
  const [, status, , actions] = root.children[0].children;
  for (const response of [reply(valid, 201), reply(valid, 503), reply({ ...valid, code: undefined }),
    new Response('{"state":"applied",' + JSON.stringify(valid).slice(1)), reply(valid, 403)]) {
    globalThis.fetch = async () => response;
    await check.click();
    assert.notEqual(status.textContent, feedback);
    assert.equal(actions.children.length, 0);
    assert.equal((await listLifecycle(account))[0].evidence, undefined);
  }
  globalThis.fetch = async () => reply(valid);
  await check.click();
  assert.equal(status.textContent, feedback);
  assert.deepEqual((await listLifecycle(account))[0].evidence, valid);
  const next = await pendingClone();
  await assert.rejects(sendRetainedLifecycle(next.attempt, 'token', async () => reply({ ...next.identity, ...refusal }, 400)),
    error => lifecycleMessage(error) === feedback);
  assert.ok((await listLifecycle(account)).every(row => row.evidence));
});

test('retired Clone requires explicit risk acceptance and fresh authority, even in a stale tab', async () => {
  const root = surface({ readOnly: '' });
  const { identity } = await pendingClone();
  const other = new Element('div', { readOnly: '' });
  let response = () => reply({ ...identity, ...retired });
  const requests = [];
  globalThis.fetch = async (url, init) => {
    requests.push([init.method ?? 'GET', url]);
    return response();
  };
  mountLifecycleRecovery(root);
  mountLifecycleRecovery(other);
  const check = await recoveryButton(root);
  const [, status, , actions] = root.children[0].children;
  for (const change of [{ observedAtUtc: undefined }, { code: refusal.code }, { completedAtUtc: refusal.completedAtUtc },
    { result: {} }, { scope: [instance] }, { state: 'unresolved', futureEffects: null, code: 'trip-attempt-in-flight' },
    { state: 'unobserved', futureEffects: true }]) {
    response = () => reply({ ...identity, ...retired, ...change });
    await check.click();
    assert.equal(actions.children.length, 0);
  }
  const authorize = () => reply({ ...identity, ...retired });
  response = authorize;
  await check.click();
  assert.match(status.textContent, /private copy.*My Trips/);
  await assert.rejects(pendingClone(), /attempt-held/);
  window.confirm = () => false;
  await actions.children[0].click();
  await assert.rejects(pendingClone(), /attempt-held/);
  window.confirm = prompt => /reviewed My Trips.*duplicate/.test(prompt);
  response = () => reply({}, 401);
  await actions.children[0].click();
  await assert.rejects(pendingClone(), /attempt-held/);
  response = authorize;
  await check.click();
  const storage = globalThis.indexedDB;
  globalThis.indexedDB = { open() { throw new Error('offline'); } };
  await actions.children[0].click();
  globalThis.indexedDB = storage;
  await assert.rejects(pendingClone(), /attempt-held/);
  await check.click();
  await (await recoveryButton(other)).click();
  const stale = other.children[0].children.at(-1).children[0];
  await actions.children[0].click();
  assert.match(status.textContent, /still unknown/);
  assert.equal((await listLifecycle(account)).length, 0);
  const fresh = await pendingClone();
  await stale.click();
  assert.deepEqual(await listLifecycle(account), [fresh.attempt]);
  assert.ok(requests.every(([method, url]) => method === 'GET' && url.endsWith(identity.operationId)));
});

test('fresh public Clone still waits for ordinary confirmation and shows a direct refusal on the page', async () => {
  surface({});
  const form = new Element('form', { tripId: trip, confirmTitle: 'Clone this Trip?' });
  const byId = document.getElementById;
  document.getElementById = id => id === 'clone-trip-form' ? form : byId(id);
  document.querySelector = () => null;
  document.querySelectorAll = () => [];
  let confirm, alert, correlation;
  window.wayfarer = {
    showConfirmationModal(options) { confirm = options.onConfirm; },
    showAlert(level, text) { alert = [level, text]; }
  };
  const calls = [];
  globalThis.fetch = async (url, init) => {
    calls.push(url);
    if (url.endsWith('/operations')) {
      const { proof, ...permit } = permitFor('clone', [trip]);
      correlation = { ...permit, ...JSON.parse(init.body) };
      return reply({ ...correlation, proof });
    }
    return reply({ ...correlation, ...refusal }, 400);
  };
  await import('../../wwwroot/js/Areas/User/Trip/lifecycleEntries.js');
  form.handlers.get('submit')({ preventDefault() {} });
  assert.deepEqual(calls, []);
  await confirm();
  assert.deepEqual(calls, [endpoint('clone') + '/operations', endpoint('clone') + '/write']);
  assert.deepEqual(alert, ['danger', feedback]);
});

/** Exercise the real custody transaction with a shared actual pair and a different opening view. */
test('Copy reserves the actual pair and exact retirement cannot release another operation', async () => {
  const db = tripCustodyFixture();
  globalThis.indexedDB = db.indexedDB;
  const scope = [instance, trip];
  const slot = JSON.stringify(['copy', scope]);
  const input = { kind: 'copy', shape: 'json', scope, body: JSON.stringify({
    replacementBase: 'r1.' + 'a'.repeat(64) + '.' + trip, items: [
      { kind: 'place', decision: 'reuse', destinationId: instance, fields: { notes: { operation: 'edit', value: 'Private' } } }
    ] }) };
  const permit = permitFor('copy', scope);
  const scopes = [[trip, ['place/' + instance]]];
  const draftSlot = 'copy/' + crypto.randomUUID() + '/' + trip;
  const block = { baseline: { graph: { id: trip } }, ...JSON.parse(input.body) };
  const generation = await persistLifecycleDraft(account, draftSlot, undefined, JSON.stringify({ view: { block } }));
  const attempt = { account, operationId: permit.operationId, input, permit, scopes, slot, draftSlot, generation,
    resultTripId: trip, scopeGenerations: await captureLifecycleScopes(account, scopes) };
  await reserveLifecycle(attempt, () => true);
  assert.equal(db.read(account, trip).structure.dependents[0].id, permit.operationId);
  const later = permitFor('copy', scope);
  const next = { ...attempt, operationId: later.operationId, permit: later };
  await assert.rejects(reserveLifecycle(next, () => true), /attempt-held/);
  const { proof, ...identity } = permit;
  const retired = { ...identity, state: 'retired', historicalOutcome: 'unknown', futureEffects: false,
    observedAtUtc: '2099-03-01T00:00:00Z' };
  await assert.rejects(lookupLifecycle(permit, async () => reply({ ...retired, result: null })), { code: 'unknown' });
  await assert.rejects(lookupLifecycle(permit, async () => reply(retired, 409)), { code: 'unknown' });
  const verified = await lookupLifecycle(permit, async () => reply(retired));
  await settleLifecycle(attempt, verified);
  const retained = await readLifecycleDraft(account, draftSlot);
  assert.equal(JSON.parse(retained.body).view.block.inspection, 'retired');
  next.generation = retained.generation;
  next.scopeGenerations = await captureLifecycleScopes(account, scopes);
  await reserveLifecycle(next, () => true);
  await settleLifecycle(attempt, verified);
  assert.deepEqual(db.read(account, trip).structure.dependents.map(item => item.id), [later.operationId]);
  const current = await listLifecycle(account);
  assert.equal(current.find(entry => entry.operationId === permit.operationId).permit.proof, proof);
  const pending = current.find(entry => entry.operationId === later.operationId);
  assert.equal(pending.evidence, undefined);

  // Neither a direct reply nor Check server may settle contradictory or incomplete evidence.
  const refused = { ...identity, operationId: later.operationId, ...refusal, code: 'mutation-base-stale' };
  const send = (value, status = 409) => sendRetainedLifecycle(next, 'token', async () => reply(value, status));
  for (const change of [{ result: { tripId: trip } }, { completedAtUtc: undefined }, { futureEffects: true },
    { receiptRetainUntilUtc: undefined }, { receiptRetainUntilUtc: '2098-12-31T23:59:59Z' },
    { historicalOutcome: 'applied' }, { code: undefined }, { code: 'trip-attempt-in-flight' },
    { code: 'trip-attempt-awaiting-retirement' }]) {
    const invalid = { ...refused, ...change };
    await assert.rejects(send(invalid), { code: 'unknown' });
    await assert.rejects(lookupLifecycle(later, async () => reply(invalid)), { code: 'unknown' });
  }
  const malformed = { ...refused, state: 'applied', historicalOutcome: 'applied', code: undefined,
    result: { format: 1, outcome: 'copied', tripId: trip, sourceTripId: instance, updatedAtUtc: refusal.completedAtUtc,
      continuation: 'none', mediaOmitted: false, effects: [null] } };
  await assert.rejects(send(malformed, 200), { code: 'unknown' });
  await assert.rejects(lookupLifecycle(later, async () => reply(malformed)), { code: 'unknown' });
  await assert.rejects(captureLifecycleScopes(account, scopes), /held/);
  await assert.rejects(send(refused, 200), { code: 'unknown' });
  assert.deepEqual(await listLifecycle(account), current);
  assert.equal(db.read(account, trip).structure.dependents[0].id, later.operationId);
  assert.deepEqual(await lookupLifecycle(later, async () => reply(refused)), refused);
  await assert.rejects(send(refused), { code: 'mutation-base-stale' });
  assert.deepEqual(await readLifecycleDraft(account, draftSlot), retained);
  assert.equal(db.read(account, trip).structure.dependents.length, 0);
});

/** Lost success consumes submitted siblings but leaves newer excluded Notes on their own base. */
test('lost Apply settles effective membership with no graph and leaves excluded Notes recoverable', async () => {
  const db = tripCustodyFixture();
  globalThis.indexedDB = db.indexedDB;
  const draftSlot = 'compose/' + instance;
  const key = 'b/region/R';
  const base = 'r1.' + 'a'.repeat(64) + '.' + trip;
  const child = { kind: 'place', sourceId: 'P', destinationId: 'Q', decision: 'reuse',
    fields: { notes: { operation: 'edit', value: 'Private harbour' } }, children: [] };
  const region = { kind: 'region', sourceId: 'R', decision: 'reuse', destinationId: 'D',
    fields: { notes: { operation: 'edit', value: 'Submitted region' } } };
  const sibling = { kind: 'area', sourceId: 'A', decision: 'copy', fields: { notes: { operation: 'edit', value: 'Gate 7' } } };
  const review = { baseline: { graph: { id: trip } }, replacementBase: base, side: 'b',
    items: [{ ...region, children: [child], withChildren: false }, { ...sibling, destinationId: 'unused picker' }] };
  const view = { selection: { side: 'b', kind: 'region', id: 'R' }, drafts: { [key]: review }, block: null };
  const generation = await persistLifecycleDraft(account, draftSlot, undefined, JSON.stringify(view));
  const permit = permitFor('compose-apply', [instance]);
  const input = { kind: 'compose-apply', shape: 'json', scope: [instance],
    body: JSON.stringify({ replacementBase: base, items: [region, sibling] }) };
  const scopes = [[trip, ['region/D']]];
  const attempt = { account, operationId: permit.operationId, input, permit, scopes, resultTripId: trip,
    draftSlot, generation, slot: JSON.stringify([permit.kind, permit.scope]), scopeGenerations: await captureLifecycleScopes(account, scopes) };
  await assert.rejects(reserveLifecycle({ ...attempt, draftSlot: undefined }, () => true), /stale/);
  db.abortNext();
  await assert.rejects(reserveLifecycle(attempt, () => true));
  assert.equal(db.read(account, trip), undefined);
  assert.deepEqual(await listLifecycle(account), []);
  await reserveLifecycle(attempt, () => true);
  child.fields.notes.value = 'Newer private harbour';
  await persistLifecycleDraft(account, draftSlot, generation, JSON.stringify(view));
  const { proof, ...identity } = permit;
  const success = { ...identity, state: 'applied', historicalOutcome: 'applied', futureEffects: false,
    completedAtUtc: refusal.completedAtUtc, receiptRetainUntilUtc: refusal.receiptRetainUntilUtc,
    result: { outcome: 'compositionApplied', format: 1, compositionId: instance, tripId: trip,
      continuation: 'none', mediaOmitted: false, updatedAtUtc: refusal.completedAtUtc, effects: [] } };
  const stored = (await listLifecycle(account))[0];
  assert.deepEqual(stored.submission.members.map(item => item.sourceId), ['R', 'A']);
  const result = await lookupLifecycle(stored.permit, async () => reply(success));
  db.abortNext();
  await assert.rejects(settleLifecycle(stored, result));
  assert.equal(db.read(account, trip).structure.dependents[0].id, attempt.operationId);
  assert.deepEqual(JSON.parse((await readLifecycleDraft(account, draftSlot)).body), view);
  await settleLifecycle(stored, result);
  const recovered = JSON.parse((await readLifecycleDraft(account, draftSlot)).body);
  assert.equal(recovered.drafts[key], undefined);
  assert.deepEqual(recovered.excluded[0].items, [child]);
  assert.equal(recovered.excluded[0].replacementBase, base);
  assert.equal(JSON.stringify(recovered).includes('Submitted region'), false);
  assert.equal(db.read(account, trip).structure.dependents.length, 0);
});

/** A successful unextended issuer and a noncanonical numeric echo both fail closed. */
test('affected selections require a canonical positive echo before any write', async () => {
  const scope = [instance, trip];
  const input = { kind: 'copy', shape: 'json', scope, body: JSON.stringify({
    replacementBase: 'r1.' + 'a'.repeat(64) + '.' + trip,
    items: [{ decision: 'reuse', destinationId: instance, fields: { notes: { operation: 'clear' } } }]
  }) };
  for (const echo of ['', ',"replacementCheck":1.0', ',"replacementCheck":1,"replacementCheck":1']) {
    await assert.rejects(issueLifecycle(account, 'token', input, async (url, init) => {
      assert.equal(url, endpoint('copy') + '/operations');
      const check = JSON.parse(init.body);
      assert.equal(check.replacementCheck, 1);
      const permit = { ...permitFor('copy', scope), requestDigest: check.requestDigest };
      return new Response(JSON.stringify(permit).slice(0, -1) + echo + '}');
    }));
  }
});
