import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createTimelinePhotoRecovery } from '../../wwwroot/js/Areas/User/Timeline/photo-recovery.js';

/** Session storage survives a controller reload in the same tab. */
const tab = () => {
    const values = new Map();
    const storage = {
        getItem: key => values.get(key),
        setItem: (key, value) => values.set(key, value),
        removeItem: key => values.delete(key)
    };
    return { values, storage };
};

test('reload reads the exact receipt and then current placement without writing or replacing a newer draft', async () => {
    const { values, storage } = tab();
    const calls = [];
    let original, placement = 'attached', latest, currentDraft = 'old draft';
    const request = async (route, options) => {
        calls.push(route);
        if (route === 'prepare') return Response.json({ proof: 'receipt-for-original' });
        if (route === 'save') {
            original = { operation: JSON.parse(options.body).operation, state: 'applied', location: 17, asset: 'same-photo' };
            throw new Error('lost response after commit');
        }
        if (route === 'receipt') {
            assert.equal(options.reference, 'receipt-for-original');
            return Response.json(original);
        }
        assert.equal(route, 'placement');
        assert.equal(options.reference, 'same-photo');
        if (placement === 'unavailable') throw new Error('current read failed');
        return Response.json(placement === 'attached' ? { state: placement, location: { id: 21, instant: '2026-10-29T08:12:00Z' } }
            : { state: placement });
    };
    const recovery = () => createTimelinePhotoRecovery(request, storage, 'subject', value => { latest = value; },
        () => { currentDraft = 'overwritten'; });
    await recovery().send('old');
    assert.match(latest, /^Save unconfirmed/);
    const retained = values.get('subject');
    currentDraft = 'newer sharing decision';
    for (const [mode, expected] of [['attached', /Now at record 21/], ['not-attached', /Not attached/],
        ['unavailable', /Current placement unavailable/]]) {
        placement = mode;
        values.set('subject', retained);
        calls.length = 0;
        await recovery().check();
        assert.match(latest, /Original save at record 17 was applied/);
        assert.match(latest, expected);
        assert.deepEqual(calls, ['receipt', 'placement']);
        assert.equal(currentDraft, 'newer sharing decision');
        assert.equal(values.has('subject'), false);
    }
});

test('expiry after a dropped dispatch clears only that save and allows a deliberate edit at another Location', async () => {
    const { values, storage } = tab();
    const calls = [];
    let response, newest, notice;
    const request = async (route, options) => {
        calls.push(route);
        if (route === 'receipt') return response ? Response.json(response) : new Response(null, { status: 204 });
        if (route === 'placement') {
            assert.equal(options.reference, 'photo-at-a');
            return Response.json({ state: 'not-attached' });
        }
        if (route === 'prepare') return Response.json({ proof: 'retained' });
        const { operation, review } = JSON.parse(options.body);
        if (review === 'at A') throw new TypeError('POST never reached the server');
        assert.equal(review, 'deliberate edit at B');
        return Response.json({ operation, state: 'applied', location: 21 });
    };
    const load = () => createTimelinePhotoRecovery(request, storage, 'subject', value => { notice = value; },
        result => { newest = result.location; });
    await load().send('at A');
    const attempt = values.get('subject');
    calls.length = 0;
    const reloaded = load();
    await reloaded.check();
    assert.equal(values.get('subject'), attempt);
    response = { operation: JSON.parse(attempt).operation, state: 'refused', reason: 'attempt-expired', location: 17, asset: 'photo-at-a' };
    await reloaded.check();
    assert.deepEqual(calls, ['receipt', 'receipt', 'placement']);
    assert.match(notice, /record 17 was refused because the attempt expired.*Not attached/);
    assert.equal(values.size, 0);
    assert.equal(newest, undefined);
    await reloaded.send('deliberate edit at B');
    assert.equal(newest, 21);
    assert.deepEqual(calls.slice(3), ['prepare', 'save']);
});

test('a retired Timeline asset needs its own placement read before a deliberate edit at another Location', async () => {
    const { values, storage } = tab();
    const key = 'subject';
    const old = JSON.stringify({ operation: 'old', proof: 'old-proof' });
    values.set(key, old);
    const calls = [];
    let notice, check, placementAvailable = false, saved;
    const reload = () => createTimelinePhotoRecovery(async (route, options) => {
        calls.push(route);
        if (route === 'receipt') return Response.json({ operation: 'old', state: 'unknown',
            reason: 'receipt-retired', location: 17, asset: 'original-asset' });
        if (route === 'placement') {
            assert.equal(options.reference, 'original-asset');
            return placementAvailable ? Response.json({ state: 'attached', location: { id: 19, instant: 'now' } })
                : new Response(null, { status: 503 });
        }
        if (route === 'stop/21') return Response.json({ stop: { id: 21 } });
        if (route === 'prepare') return Response.json({ proof: 'new-proof' });
        const { operation, review } = JSON.parse(options.body);
        assert.equal(review, 'deliberate edit at 21');
        return Response.json({ operation, state: 'applied', location: 21 });
    }, storage, key, (text, canCheck) => { notice = text; check = canCheck; }, result => { saved = result.location; });
    await reload().check(21);
    assert.match(notice, /outcome unknown.*placement unavailable/i);
    assert.equal(check, true);
    assert.equal(values.get(key), old);
    const recovery = reload();
    await recovery.send('blocked edit');
    assert.deepEqual(calls, ['receipt', 'placement']);
    placementAvailable = true;
    await recovery.check(21);
    assert.match(notice, /outcome unknown.*Now at record 19/);
    assert.equal(check, false);
    assert.equal(values.has(key), false);
    await recovery.send('deliberate edit at 21');
    assert.equal(saved, 21);
    assert.deepEqual(calls, ['receipt', 'placement', 'receipt', 'placement', 'prepare', 'save']);
});

test('a retired legacy Timeline proof uses a matching record read, and a late read cannot clear a newer proof', async () => {
    const { values, storage } = tab();
    const key = 'subject';
    const old = JSON.stringify({ operation: 'old', proof: 'old-proof' });
    const newer = JSON.stringify({ operation: 'newer', proof: 'newer-proof' });
    values.set(key, old);
    const calls = [];
    let latest, replace = false, currentAvailable = false;
    const recovery = createTimelinePhotoRecovery(async route => {
        calls.push(route);
        if (route === 'receipt') return Response.json({ operation: 'old', state: 'unknown', reason: 'receipt-retired' });
        assert.equal(route, 'stop/21');
        if (!currentAvailable) throw new Error('Current read failed');
        if (replace) values.set(key, newer);
        return Response.json({ stop: { id: 21 } });
    }, storage, key, value => { latest = value; }, () => assert.fail('Read recovery cannot submit'));
    await recovery.check(21);
    await recovery.send('no current read yet');
    assert.equal(values.get(key), old);
    assert.match(latest, /outcome unknown.*unavailable/);
    assert.doesNotMatch(latest, /refused/);
    currentAvailable = true;
    replace = true;
    await recovery.check(21);
    assert.equal(values.get(key), newer);
    replace = false;
    values.set(key, old);
    await recovery.check(21);
    assert.equal(values.size, 0);
    assert.match(latest, /outcome unknown.*Current record checked/);
    assert.deepEqual(calls, ['receipt', 'stop/21', 'receipt', 'stop/21', 'receipt', 'stop/21']);
});
