import assert from 'node:assert/strict';
import test from 'node:test';
import { mountLifecycleRecovery, importHoldKey } from '../../wwwroot/js/Areas/User/Trip/lifecycleRecovery.js';
import { createTripImporter } from '../../wwwroot/js/Areas/User/Trip/tripImportClient.js';
import { reserveLifecycle, captureLifecycleScopes } from '../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';
import { deleteInput } from '../../wwwroot/js/Areas/User/Trip/lifecycleClient.js';
import { allPlanning } from '../../wwwroot/js/Areas/User/Trip/planningPreflight.js';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';

const account = 'owner';
const trip = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const instance = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const endpoint = kind => '/api/trip-lifecycle/web/' + kind;
const reply = (value, status = 200) => Response.json(value, { status });
const permitFor = (kind, scope) => ({
  contract: 'trip-lifecycle-receipt-1', subjectId: account, adapter: 'web', kind, scope,
  requestDigest: 'sha256:original', operationId: crypto.randomUUID(),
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
