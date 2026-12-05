import { test } from 'node:test';
import assert from 'node:assert/strict';
import { recovery } from '../../wwwroot/js/VisitPhotos/owner.js';

/** Mounts the existing recovery control with the same shared storage keys as two real Visit tabs. */
const openVisit = (mock, fetch, describeCurrent) => {
    const pending = { textContent: '' };
    const history = { textContent: '' };
    const recover = { addEventListener(_type, listener) { this.check = listener; } };
    const storage = {
        getItem(key) { return this[key] ?? null; },
        setItem(key, value) { this[key] = value; },
        removeItem(key) { delete this[key]; }
    };
    mock.method(globalThis, 'fetch', fetch);
    const priorStorage = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
    Object.defineProperty(globalThis, 'localStorage', { value: storage, configurable: true });
    globalThis.window = { addEventListener() {} };
    const root = { dataset: { owner: 'owner' }, querySelector(selector) {
        return { '[data-receipt]': recover, '[data-journal-outcome]': history, '[data-journal-pending]': pending }[selector];
    } };
    const prefix = 'wayfarer.visit-photos.1/owner/placement/';
    const retain = (operation, proof) => storage.setItem(prefix + operation, JSON.stringify({ proof }));
    retain('old', 'old-proof');
    const save = recovery(root, 'placement', describeCurrent);
    const cleanup = () => {
        if (priorStorage) Object.defineProperty(globalThis, 'localStorage', priorStorage);
        else delete globalThis.localStorage;
        delete globalThis.window;
    };
    return { pending, history, recover, retain, entry: operation => storage.getItem(prefix + operation), save, cleanup };
};

test('Visit expiry settles without a replay and cannot clear another tab’s newer attempt', async t => {
    const calls = [];
    let matches = false;
    const tab = openVisit(t.mock, async (url, options) => {
        calls.push([url, options.method, options.headers['X-Wayfarer-Photo-Reference']]);
        const operation = matches ? 'old' : 'different-operation';
        return Response.json({ operation, state: 'refused', reason: 'attempt-expired', asset: 'original-asset' });
    }, result => {
        assert.equal(result.asset, 'original-asset');
        tab.retain('newer', 'newer-proof');
        return { fresh: true, text: 'Not attached.' };
    });
    t.after(tab.cleanup);
    assert.match(tab.pending.textContent, /Save unconfirmed/);
    await tab.recover.check();
    assert.ok(tab.entry('old'));
    assert.equal(tab.history.textContent, '');
    matches = true;
    await tab.recover.check();
    assert.equal(tab.entry('old'), null);
    assert.deepEqual(JSON.parse(tab.entry('newer')), { proof: 'newer-proof' });
    assert.match(tab.history.textContent, /refused \(attempt-expired\).*Not attached/);
    assert.match(tab.pending.textContent, /Save unconfirmed/);
    assert.equal(tab.recover.hidden, false);
    assert.deepEqual(calls, [
        ['/visit-photos/owner/receipt', 'GET', 'old-proof'],
        ['/visit-photos/owner/receipt', 'GET', 'old-proof']
    ]);
});

test('retired Visit receipt replaces the obsolete pending indication and gates edits on a current read', async t => {
    const calls = [];
    let fresh = false;
    const tab = openVisit(t.mock, async (url, options) => {
        calls.push([url, options.method]);
        return Response.json({ operation: 'old', state: 'unknown', reason: 'receipt-retired' });
    }, () => ({ fresh, text: fresh ? 'Not attached.' : 'Current placement unavailable.' }));
    t.after(tab.cleanup);
    await tab.recover.check();
    assert.match(tab.history.textContent, /outcome unknown.*unavailable/);
    assert.doesNotMatch(tab.pending.textContent, /Save unconfirmed/);
    assert.match(tab.pending.textContent, /Check current state/);
    assert.equal(await tab.save(['do not dispatch']), null);
    assert.ok(tab.entry('old'));
    fresh = true;
    await tab.recover.check();
    assert.equal(tab.entry('old'), null);
    assert.equal(tab.pending.textContent, '');
    assert.equal(tab.recover.hidden, true);
    assert.match(tab.history.textContent, /outcome unknown.*Not attached/);
    assert.deepEqual(calls, [
        ['/visit-photos/owner/receipt', 'GET'],
        ['/visit-photos/owner/receipt', 'GET']
    ]);
});
