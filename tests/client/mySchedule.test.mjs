import test from 'node:test';
import assert from 'node:assert/strict';
import { combinedInventory, frames, progressive } from '../../wwwroot/js/Schedule/stream.js';
import { destination, revalidate } from '../../wwwroot/js/Schedule/destination.js';
import { daily, results } from '../../wwwroot/js/Schedule/calendar.js';
import { calendar } from '../../wwwroot/js/Schedule/presentation.js';

const day = '2027-04-01';
const trip = { id: 'one', name: 'Κρήτη', tripInstanceId: 'original' };
const target = { tripId: trip.id, id: 'place', type: 'place', name: 'Museum', details: {},
    entries: ['first', 'second'].map((id, index) => ({ index, item: { entry: {
        id, when: { form: 'at', value: { local: day + 'T09:00', precision: 'dateTime' } }
    } } })) };

test('combined matching binds the exact Trip lifetime and entry even for simultaneous equal names', () => {
    const data = combinedInventory();
    data.add({ trips: [trip, { ...trip, id: 'two' }] });
    data.add({ targets: [target, { ...target, tripId: 'two' }] });
    const rows = data.rows();
    assert.equal(results(rows, { query: 'ΚΡΗΤΗ', type: 'place', period: day }).length, 4);
    assert.deepEqual(daily(rows, day).map(row => row.tripId), ['one', 'one', 'two', 'two']);
    const expected = destination(rows[1]);
    const snapshot = { title: trip.name, tripId: trip.id, tripInstanceId: trip.tripInstanceId,
        targets: [{ ...target, entries: target.entries.map(e => structuredClone(e.item)) }] };
    assert.equal(revalidate(snapshot, expected).entry.id, 'second');
    assert.equal(revalidate({ ...snapshot, tripInstanceId: 'replacement' }, expected), undefined);
    snapshot.targets[0].entries[1].entry.label = 'changed';
    assert.equal(revalidate(snapshot, expected), undefined);
    snapshot.targets[0].entries.pop();
    assert.equal(revalidate(snapshot, expected), undefined);
    assert.equal(revalidate({ ...snapshot, targets: [] }, expected), undefined);
});

test('superseded streams cannot publish late results and an empty continuation cannot certify coverage', async () => {
    const queue = [], states = [], publications = [];
    const finished = Promise.withResolvers();
    const reader = progressive(state => {
        states.push(state);
        if (state === 'complete') finished.resolve();
    }, (_, options) =>
        new Promise(resolve => queue.push({ resolve, signal: options.signal })));
    const publish = (rows, trips, partial) => publications.push([rows.length, partial]);
    const scope = { day, view: 'week', search: false, trips: [] };
    reader.read(scope, publish);
    reader.read({ ...scope, search: true, trips: ['one', 'two'] }, publish);
    assert.ok(queue[0].signal.aborted);
    const reply = frames => new Response(frames.map(frame => JSON.stringify(frame) + '\n').join(''));
    queue[1].resolve(reply([{ trips: [trip] }, { targets: [] }, { targets: [target] }, { complete: true }]));
    queue[0].resolve(reply([{ complete: true }]));
    await finished.promise;
    assert.deepEqual(publications, [[2, true], [2, false]]);
    assert.deepEqual(states, ['partial', 'partial', 'complete']);
    await assert.rejects(async () => {
        for await (const frame of frames(reply([{ targets: [] }]), reader.signal)) assert.deepEqual(frame.targets, []);
    }, /interrupted/);
    const partial = calendar([], day, 'day', undefined, true);
    assert.doesNotMatch(partial, /guide|empty/);
});
