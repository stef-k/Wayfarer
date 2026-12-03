import { test } from 'node:test';
import assert from 'node:assert/strict';
import { applyNearbyBatch } from '../../wwwroot/js/Trip/photos/nearby.js';

/** An empty provider page cannot erase earlier matches or imply successful exhaustion. */
test('Nearby distinguishes incomplete, empty additional, and exhausted scans', () => {
    const scan = { items: new Map(), checked: 0 };
    applyNearbyBatch(scan, { state: 'more', items: [], checked: 100, continuation: 'after-first' });
    assert.equal(scan.message, 'No matches among the photos checked so far');
    applyNearbyBatch(scan, { state: 'more', items: [{ key: 'first' }], checked: 100, continuation: 'after-match' });
    applyNearbyBatch(scan, { state: 'more', items: [], checked: 100, continuation: 'after-empty' });
    assert.equal(scan.message, 'No additional matches in this batch');
    assert.deepEqual([...scan.items.keys()], ['first']);
    applyNearbyBatch(scan, { state: 'unavailable', items: [], checked: 0 });
    assert.match(scan.message, /completion is unknown/);
    assert.equal(scan.continuation, 'after-empty');
    applyNearbyBatch(scan, { state: 'stale', items: [], checked: 0 });
    assert.equal(scan.items.size, 0);
    assert.equal(scan.continuation, null);
    applyNearbyBatch(scan, { state: 'finished', items: [], checked: 100 });
    assert.equal(scan.message, 'Search finished — no matches in this scan');
});
