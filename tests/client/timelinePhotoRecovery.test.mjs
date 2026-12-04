import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createTimelinePhotoRecovery } from '../../wwwroot/js/Areas/User/Timeline/photo-recovery.js';

test('reload reads the exact receipt and then current placement without writing or replacing a newer draft', async () => {
    const values = new Map();
    const storage = {
        getItem: key => values.get(key),
        setItem: (key, value) => values.set(key, value),
        removeItem: key => values.delete(key)
    };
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
