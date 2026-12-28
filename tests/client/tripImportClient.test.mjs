import assert from 'node:assert/strict';
import test from 'node:test';
import { createTripImporter } from '../../wwwroot/js/Areas/User/Trip/tripImportClient.js';
import { tripCustodyFixture } from './tripCustodyFixture.mjs';

const id = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const file = new File(['exact selected bytes'], 'original.kml');
const root = '/api/trip-lifecycle/web/kml-import';
const key = 'wayfarer:native-import-pending:owner';
const reply = (value, status = 200) => Response.json(value, { status });
const review = () => reply({ status: 'review', review: { token: 'root-token', tripId: id, planning: [
    { key: 'trip/root', state: 'conflict', choices: [{ action: 'keep', token: 'keep-token' }, { action: 'use', token: 'use-token' }] },
    { key: 'place/removed', state: 'removed', choices: [{ action: 'remove', token: 'remove-token' }] }
] } });
const session = () => { const values = new Map(); return { getItem: k => values.get(k), setItem: (k, v) => values.set(k, v), removeItem: k => values.delete(k) }; };
const permitFor = input => ({ ...input, subjectId: 'owner', adapter: 'web', kind: 'kml-import', operationId: crypto.randomUUID(),
    executeBeforeUtc: '2099-01-01T00:00:00Z', proof: 'issued-proof' });
const receipt = ({ proof, ...permit }, outcome = 'importCreated') => ({ ...permit,
    state: outcome === 'duplicate' ? 'checkedNoOp' : 'applied', historicalOutcome: outcome === 'duplicate' ? 'checkedNoOp' : 'applied',
    futureEffects: false, completedAtUtc: '2026-12-01T00:00:00Z', result: { format: 1, outcome, tripId: id, notices: [] } });
const unobserved = ({ proof, ...permit }) => ({ ...permit, state: 'unobserved', historicalOutcome: 'unknown', futureEffects: true });
globalThis.document = { querySelector: () => ({ value: 'authentic-page-token' }) };

/** Exercises the mounted client against issuing, write and lookup seams with the actual retained marker. */
function mount({ storage = session(), owner = 'owner', write, lookup, db = tripCustodyFixture() } = {}) {
    globalThis.indexedDB = db.indexedDB;
    const calls = [];
    const redirects = [];
    const errors = [];
    let duplicates = 0;
    const importer = createTripImporter({ async fetchImpl(url, init) {
        assert.equal(this, globalThis);
        calls.push({ url, ...init });
        if (url.endsWith('ReviewImport')) return review();
        if (url === root + '/operations') return reply(permitFor(JSON.parse(init.body)));
        const marker = JSON.parse(storage.getItem(key));
        assert.equal(init.headers['X-Wayfarer-Trip-Attempt'], marker.permit.proof);
        if (url === root + '/write') return write?.(marker, init) ?? reply(receipt(marker.permit, init.body.get('mode') === 'Auto' ? 'duplicate' : 'importReplaced'));
        if (url === `${root}/operations/${marker.permit.operationId}`) return lookup?.(marker) ?? reply(receipt(marker.permit));
        assert.fail(`Unexpected request ${url}`);
    }, showError: value => errors.push(value), onRedirect: url => redirects.push(url), onDuplicate: () => duplicates++ }, { storage, owner });
    return { importer, db, storage, calls, redirects, errors, get duplicates() { return duplicates; } };
}

const writes = mounted => mounted.calls.filter(call => call.url === root + '/write');

/** The reviewed file and choices survive a separate Planning hold and freeze only at handoff. */
test('Upsert checks Planning before the session hold and sends the exact file and reviewed choices', async () => {
    const mounted = mount();
    const { importer, db, storage } = mounted;
    await importer.upload(file);
    assert.equal(mounted.duplicates, 1);
    await importer.update();
    importer.choose('trip/root', 'use'); importer.choose('place/removed', 'remove');
    const stored = attempts => db.seed({ account: 'owner', tripId: id, structure: { attempts, dependents: [] } });
    stored([{ footprint: { effects: [`planning-trip/${id}`] } }]);
    await importer.apply();
    assert.equal(writes(mounted).length, 1);
    assert.equal(storage.getItem(key), undefined);
    assert.equal(importer.state.file, file);
    assert.equal(importer.state.choices.get('trip/root'), 'use');
    assert.match(mounted.errors.at(-1), /earlier Planning save/);
    stored([]);
    await importer.apply();
    const call = writes(mounted).at(-1);
    assert.equal(call.headers.RequestVerificationToken, 'authentic-page-token');
    assert.equal(call.headers['Content-Type'], undefined);
    assert.equal(call.body.get('receiptContract'), 'trip-lifecycle-receipt-1');
    assert.equal(call.body.get('targetTripId'), id);
    assert.deepEqual(call.body.getAll('choices'), ['use-token', 'remove-token']);
    assert.equal(await call.body.get('file').text(), 'exact selected bytes');
    assert.deepEqual(mounted.redirects, [`/User/Trip/Edit/${id}`]);
});

test('a lost result recovers in the original tab without the file or a write or redirect', async () => {
    const first = mount({ write: () => { throw new Error('reply lost'); } });
    await first.importer.upload(file);
    const marker = JSON.parse(first.storage.getItem(key));
    assert.equal(marker.version, 1);
    assert.match(marker.fileDigest, /^sha256:/);
    assert.equal(JSON.stringify(marker).includes('exact selected bytes'), false);
    assert.equal(mount({ storage: first.storage, owner: 'other' }).importer.state.uncertain, false);
    const restored = mount({ storage: first.storage });
    assert.equal(restored.importer.state.file, null);
    assert.equal(restored.importer.state.uncertain, true);
    await restored.importer.recover();
    assert.deepEqual(restored.calls.map(call => call.url), [`${root}/operations/${marker.permit.operationId}`]);
    assert.equal(restored.importer.state.uncertain, false);
    assert.equal(restored.importer.state.recoveredTripId, id);
    assert.deepEqual(restored.redirects, []);
});

test('reselection cannot send a different file and retry resends only the exact attempt', async () => {
    const first = mount({ write: () => { throw new Error('reply lost'); } });
    await first.importer.upload(file);
    const restored = mount({ storage: first.storage, lookup: marker => reply(unobserved(marker.permit)) });
    await restored.importer.recover();
    restored.importer.selectRetryFile(new File(['changed bytes'], 'original.kml'));
    await restored.importer.retry();
    assert.equal(writes(restored).length, 0);
    assert.match(restored.importer.state.message, /byte-identical/);
    restored.importer.selectRetryFile(new File(['exact selected bytes'], 'different-name.kml'));
    await restored.importer.retry();
    assert.equal(writes(restored).length, 1);
    assert.equal(writes(restored)[0].headers['X-Wayfarer-Trip-Attempt'], writes(first)[0].headers['X-Wayfarer-Trip-Attempt']);
    assert.deepEqual(restored.redirects, []);
});

test('legacy marker stays held until confirmed Abandon', async () => {
    const storage = session(); storage.setItem(key, 'pending:legacy');
    const { importer, calls } = mount({ storage });
    assert.equal(importer.state.uncertain, true);
    assert.equal(importer.abandon(false), false);
    await importer.recover(); await importer.upload(file);
    assert.equal(calls.length, 0);
    assert.equal(importer.abandon(true), true);
    assert.equal(importer.state.uncertain, false);
});

test('a superseded late reply cannot navigate or erase the later tab-session marker', async () => {
    const started = Promise.withResolvers(); const response = Promise.withResolvers();
    const first = mount({ write: marker => { started.resolve(marker); return response.promise; } });
    const upload = first.importer.upload(file);
    const marker = await started.promise;
    const later = mount({ storage: first.storage, write: () => { throw new Error('reply lost'); } });
    assert.equal(later.importer.abandon(true), true);
    await later.importer.upload(new File(['another file'], 'another.kml'));
    const retained = first.storage.getItem(key);
    response.resolve(reply(receipt(marker.permit))); await upload;
    assert.deepEqual(first.redirects, []);
    assert.equal(first.storage.getItem(key), retained);
});

test('a correlated Upsert refusal retains the file and selections for a deliberate new review', async () => {
    const mounted = mount({ write: (marker, init) => {
        if (init.body.get('mode') !== 'Upsert') return reply(receipt(marker.permit, 'duplicate'));
        const { proof, ...permit } = marker.permit;
        return reply({ ...permit, state: 'terminalUnapplied', historicalOutcome: 'unapplied', futureEffects: false,
            completedAtUtc: '2026-12-01T00:00:00Z', receiptRetainUntilUtc: '2099-02-01T00:00:00Z', code: 'import_review_stale' }, 409);
    } });
    const { importer } = mounted;
    await importer.upload(file); await importer.update();
    importer.choose('trip/root', 'use');
    await importer.apply();
    assert.equal(importer.state.uncertain, false);
    assert.equal(importer.state.reviewStale, true);
    assert.equal(importer.state.file, file);
    assert.equal(importer.state.choices.get('trip/root'), 'use');
    await importer.apply(); await importer.update();
    assert.equal(writes(mounted).length, 2);
    assert.equal(importer.state.reviewStale, false);
});

for (const malformed of [
    marker => reply({ ...receipt(marker.permit), requestDigest: 'sha256:wrong' }),
    marker => reply({ ...receipt(marker.permit), result: { outcome: 'importCreated', tripId: id } }),
    () => new Response('<html>Unexpected reply</html>', { status: 500 })
]) test('unqualified import replies cannot release the retained submission', async () => {
    const mounted = mount({ write: malformed });
    await mounted.importer.upload(file);
    assert.equal(mounted.importer.state.uncertain, true);
    await mounted.importer.createCopy();
    assert.equal(writes(mounted).length, 1);
    assert.ok(mounted.storage.getItem(key));
    assert.deepEqual(mounted.redirects, []);
});

/** Inconsistent older files need a new copy. A refusal leaves selection and retry available. */
test('invalid KML explains recovery and accepts a corrected selection', async () => {
    const mounted = mount({ write: ({ permit }) => {
        if (writes(mounted).length > 1) return reply(receipt(permit));
        const { proof, ...identity } = permit;
        return reply({ ...identity, state: 'terminalUnapplied', historicalOutcome: 'unapplied', futureEffects: false,
            completedAtUtc: '2026-12-01T00:00:00Z', receiptRetainUntilUtc: '2099-02-01T00:00:00Z', code: 'invalid_kml' }, 400);
    } });
    await mounted.importer.upload(file);
    assert.match(mounted.errors.at(-1), /corrected copy.*older Wayfarer export.*owner/);
    assert.equal(mounted.importer.state.file, file);
    await mounted.importer.upload(new File(['fresh bytes'], 'corrected.kml'));
    assert.equal(mounted.redirects.length, 1);
});
