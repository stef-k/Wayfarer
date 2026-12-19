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
    assert.equal(revalidate(snapshot, expected, day).entry.id, 'second');
    assert.equal(revalidate({ ...snapshot, tripInstanceId: 'replacement' }, expected, day), undefined);
    assert.equal(revalidate(snapshot, expected, '2027-04-02'), undefined);
    snapshot.targets[0].entries[1].entry.label = 'changed';
    assert.equal(revalidate(snapshot, expected, day), undefined);
    snapshot.targets[0].entries.pop();
    assert.equal(revalidate(snapshot, expected, day), undefined);
    assert.equal(revalidate({ ...snapshot, targets: [] }, expected, day), undefined);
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

/** Pause after a sparse batch. No later matching frame should be needed to paint the Place. */
test('a stalled read publishes trailing rows and retains them on interruption', async () => {
    let stream;
    const response = new Response(new ReadableStream({ start(controller) { stream = controller; } }));
    const states = [], publications = [];
    const ended = Promise.withResolvers();
    const reader = progressive(state => {
        states.push(state);
        if (state === 'interrupted') ended.resolve();
    }, async () => response);
    reader.read({ day, trips: [] }, (rows, trips, partial) => publications.push([rows.length, partial]));
    const unplanned = { ...target, type: 'trip', id: trip.id, entries: [] };
    const send = frame => stream.enqueue(new TextEncoder().encode(JSON.stringify(frame) + '\n'));
    send({ trips: [trip] });
    send({ targets: [unplanned] });
    send({ targets: [target] });
    send({ targets: [] });
    await new Promise(resolve => setTimeout(resolve, 500));
    const paused = publications.slice();
    send({ targets: [{ ...target, id: 'later' }] });
    send({ targets: [{ ...target, id: 'last' }] });
    stream.close();
    await ended.promise;
    assert.deepEqual({ paused, final: publications.at(-1), states }, {
        paused: [[1, true], [3, true]], final: [7, true], states: ['partial', 'interrupted']
    });
});

test('partial search coverage survives presentation changes until retry or changed scope', async () => {
    const queue = [], counts = [];
    const lost = Promise.withResolvers();
    const reader = progressive(state => {
        if (state === 'lost') lost.resolve();
    }, async (_, { signal }) => {
        queue.push(signal);
        if (queue.length > 1) return new Response(null, { status: 403 });
        return new Response(new ReadableStream({ start(controller) {
            for (const frame of [{ trips: [trip] }, { targets: [target] }, { targets: [target] }])
                controller.enqueue(new TextEncoder().encode(JSON.stringify(frame) + '\n'));
            signal.addEventListener('abort', () => controller.close());
        } }));
    });
    const publish = rows => counts.push(rows.length);
    const scope = { day, trips: ['one'], search: true };
    reader.read(scope, publish);
    await new Promise(resolve => setTimeout(resolve, 30));
    const selected = reader.read({ ...scope, day: '2027-06-02', view: 'day' }, publish);
    const returned = reader.read(scope, publish);
    reader.read(scope, publish, true);
    await lost.promise;
    await new Promise(resolve => setTimeout(resolve, 250));
    assert.deepEqual({ selected, returned, requests: queue.length, counts },
        { selected: false, returned: false, requests: 2, counts: [2, 0] });
    assert.ok(queue[0].aborted);
});

/** Selecting a hit and returning use the same search body even when the visible day changes. */
test('interrupted search stays usable until Retry receives a completion frame', async () => {
    const scope = { day, trips: ['one'], search: true };
    const states = [], publications = [];
    let requests = 0, ended;
    const reader = progressive(state => {
        states.push(state);
        if (state !== 'partial') ended.resolve();
    }, async () => {
        const batch = [{ trips: [trip] }, { targets: [target] }];
        if (++requests === 3) batch.push({ complete: true });
        return new Response(batch.map(frame => JSON.stringify(frame) + '\n').join(''));
    });
    const publish = (rows, trips, partial) => publications.push({ rows, partial });
    for (const attempt of [1, 2, 3]) {
        ended = Promise.withResolvers();
        assert.equal(reader.read(scope, publish, attempt > 1), true);
        await ended.promise;
        const { rows, partial } = publications.at(-1);
        assert.equal(partial, attempt < 3);
        assert.equal(results(rows, { query: trip.name, type: 'place' }).length, 2);
        assert.equal(reader.read({ ...scope, day: '2027-06-02', view: 'day' }, publish), false);
        assert.equal(reader.read(scope, publish), false);
        assert.equal(requests, attempt);
    }
    assert.deepEqual(states, ['partial', 'interrupted', 'partial', 'interrupted', 'partial', 'complete']);
});
