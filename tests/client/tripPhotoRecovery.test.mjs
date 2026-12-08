import assert from 'node:assert/strict';
import test from 'node:test';
import { photoRecovery } from '../../wwwroot/js/Trip/photos/recovery.js';

/** Per-tab browser storage shared by the mounted recovery owners. */
const useSessionStorage = () => {
    const stored = new Map();
    globalThis.sessionStorage = {
        get length() { return stored.size; },
        key: index => [...stored.keys()][index] ?? null,
        getItem: name => stored.get(name),
        setItem: (name, value) => stored.set(name, value),
        removeItem: name => stored.delete(name)
    };
    return stored;
};

test('a retired Trip photo attempt releases only its own lock, then waits for a fresh gallery', async () => {
    const key = 'trip-photo-recovery';
    const stored = useSessionStorage();
    const pending = () => stored.has(key) ? JSON.parse(stored.get(key)).operation : null;
    const retired = { operation: 'old', state: 'unknown', code: 'receipt-retired' };
    let reply = new Response(null, { status: 204 });
    const requests = [];
    const writes = [];
    const messages = [];
    const outcomes = [];

    // Transport drops both write replies. Only a deliberate Remove should follow the old Add.
    const recovery = photoRecovery(async (route, options) => {
        requests.push(route);
        if (route === 'receipt') return reply;
        if (route === 'prepare') return Response.json({ proof: 'exact-attempt-proof' });
        assert.equal(route, 'save');
        writes.push(JSON.parse(options.body));
        throw new Error('Reply lost');
    }, key, message => messages.push(message), outcome => outcomes.push(outcome));
    const add = { operation: 'old', kind: 'add', revision: 'before', selections: ['Cove'] };
    const remove = { operation: 'new', kind: 'remove', revision: 'fresh', attachment: 'photo' };
    await recovery.send(add);
    await recovery.check();
    assert.equal(pending(), 'old', '204 is not evidence that the old write settled');
    reply = Response.json({ ...retired, operation: 'unrelated' });
    await recovery.check();
    assert.equal(pending(), 'old', 'another operation cannot release the old write lock');
    reply = Response.json({ ...retired, code: 'unrecognized' });
    await recovery.check();
    assert.equal(pending(), 'old', 'an unrecognized unknown result cannot release the old write lock');

    reply = Response.json(retired);
    await recovery.check();
    assert.deepEqual({ pending: pending(), outcome: outcomes.at(-1), writes },
        { pending: null, outcome: retired, writes: [add] }, messages.join(' | '));
    assert.equal(recovery.awaitingGallery, true);
    await recovery.send(remove);
    assert.deepEqual(writes, [add], 'no new write while the fresh gallery is unavailable');
    await recovery.check();
    assert.equal(requests.filter(route => route === 'receipt').length, 4, 'no repeat lookup after retirement');

    recovery.galleryRefreshed();
    await recovery.send(remove);
    assert.deepEqual(writes, [add, remove], 'only the deliberate edit against the fresh gallery was dispatched');
    reply = Response.json(retired);
    await recovery.check();
    assert.equal(pending(), 'new', 'a repeated old receipt cannot release a newer attempt');
    assert.deepEqual(outcomes, [retired]);
});

test('planning recovery discovers an earlier lifetime slot but Retry sends only the mounted attempt', async () => {
    const stored = useSessionStorage();
    const key = 'planning-photo-recovery';
    const calls = [];
    let prepares = 0;
    const request = async (endpoint, options) => {
        calls.push({ endpoint, ...options });
        if (endpoint === 'prepare') return Response.json({ proof: `proof-${++prepares}` });
        if (endpoint === 'receipt') return new Response(null, { status: 204 });
        throw new Error('Reply lost');
    };
    const outcome = () => assert.fail('Neither attempt is settled');
    const open = instance => photoRecovery(request, key, () => {}, outcome, { instance, reportHistory: () => {} });
    const a = { operation: 'a', instance: 'a-instance', revision: 'a-revision', kind: 'share' };
    const b = { operation: 'b', instance: 'b-instance', revision: 'b-revision', kind: 'share' };
    await open(a.instance).send(a);
    const original = [...stored.entries()][0];
    assert.ok(original);
    calls.length = 0;

    const reopened = open(b.instance);
    assert.equal(reopened.hasPrevious, true);
    await reopened.check();
    await reopened.retry(b.instance);
    assert.deepEqual(calls, [{ endpoint: 'receipt', proof: 'proof-1' }]);
    assert.equal(reopened.held, false);
    await reopened.send(b);
    assert.equal(reopened.held, true);
    await reopened.retry(b.instance);
    const save = { endpoint: 'save', method: 'POST', body: JSON.stringify(b), proof: 'proof-2' };
    assert.deepEqual(calls.slice(1), [{ endpoint: 'prepare', method: 'POST', body: save.body }, save, save]);
    assert.equal(stored.get(original[0]), original[1], 'A’s exact entry survives B’s save and retry');
});

test('a late permit cannot dispatch after a newer comparison was observed', async () => {
    const stored = useSessionStorage();
    const permit = Promise.withResolvers();
    const calls = [];
    let mayDispatch = true;
    let refreshes = 0;
    const recovery = photoRecovery(async endpoint => {
        calls.push(endpoint);
        assert.equal(endpoint, 'prepare');
        return permit.promise;
    }, 'changed-while-preparing', () => {}, () => assert.fail('No dispatched save to settle'), {
        canDispatch: () => mayDispatch, refreshGallery: () => { refreshes++; }
    });
    const pending = recovery.send({ operation: 'cove', revision: 'original' });
    // The owner reads a newer comparison while the prepare response is still held.
    mayDispatch = false;
    permit.resolve(Response.json({ proof: 'old-comparison-proof' }));
    await pending;
    assert.deepEqual(calls, ['prepare']);
    assert.equal(stored.size, 0);
    assert.equal(recovery.awaitingGallery, true);
    assert.equal(refreshes, 1);
});

test('a response returning to a detached editor leaves the attempt for the current editor to check', async () => {
    const stored = useSessionStorage();
    const saved = Promise.withResolvers();
    const dispatched = Promise.withResolvers();
    const result = { operation: 'cove', state: 'applied', savedRevision: 'at-commit' };
    const calls = [];
    let mounted = true;
    const request = async endpoint => {
        calls.push(endpoint);
        if (endpoint === 'prepare') return Response.json({ proof: 'exact-proof' });
        if (endpoint === 'receipt') return Response.json(result);
        dispatched.resolve();
        return saved.promise;
    };
    const key = 'photo-remount';
    const old = photoRecovery(request, key, () => {}, () => assert.fail('Detached editor cannot settle'), {
        ownsView: () => mounted
    });
    const pending = old.send({ operation: result.operation, revision: 'before' });
    await dispatched.promise;
    mounted = false;
    saved.resolve(Response.json(result));
    await pending;

    const outcomes = [];
    const reopened = photoRecovery(request, key, () => {}, outcome => outcomes.push(outcome));
    assert.equal(reopened.pending, true);
    await reopened.check();
    assert.deepEqual(outcomes, [result]);
    assert.deepEqual(calls, ['prepare', 'save', 'receipt']);
    assert.equal(stored.size, 0);
    assert.equal(reopened.awaitingGallery, true);
});

test('a recreated Trip can check the original Trip gallery slot without retrying its save', async () => {
    const stored = useSessionStorage();
    const key = 'wayfarer.trip-photos.1/owner/same-trip-id';
    const original = '10101010-1010-1010-1010-101010101010';
    const replacement = '20202020-2020-2020-2020-202020202020';
    const old = { operation: 'old', body: JSON.stringify({ instance: original }), proof: 'old-proof' };
    stored.set(`${key}/${original}`, JSON.stringify(old));
    const calls = [];
    const history = [];
    const recovery = photoRecovery(async (endpoint, options) => {
        calls.push({ endpoint, ...options });
        return Response.json({ operation: old.operation, state: 'refused', reason: 'selection-changed' });
    }, key, () => {}, () => assert.fail('The historical result must not settle the replacement'), {
        instance: replacement, tripGallery: true, reportHistory: text => history.push(text)
    });
    await recovery.check();
    await recovery.retry(replacement);
    assert.deepEqual(calls, [{ endpoint: 'receipt', proof: old.proof }]);
    assert.deepEqual(history, ['An earlier target’s photo change was not saved. A selected preview changed.']);
    assert.equal(stored.size, 0);
    assert.equal(recovery.held, false);
});
