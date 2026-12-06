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
