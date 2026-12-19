import test from 'node:test';
import assert from 'node:assert/strict';
import { daily, intersection, inventory, opening, results, shift, validPeriod, week } from '../../wwwroot/js/Schedule/calendar.js';
import { calendar } from '../../wwwroot/js/Schedule/presentation.js';

/** Exercise the private read shape, including one target with several independent intentions. */
const value = local => ({ local, precision: ({ 7: 'month', 10: 'date' })[local.length] ?? 'dateTime' });
const at = local => ({ entry: { id: local, when: { form: 'at', value: value(local) } } });
const period = (kind, start, end, continuous = true) => ({ continuous, entry: { id: kind, kind,
    when: { form: 'period', start: { value: value(start) }, end: { value: value(end) } } } });
const trip = entries => inventory({ title: 'Island', tripId: '1', targets: [
    { type: 'trip', id: '1', name: 'Island', entries: [at('2027-08')] },
    { type: 'place', id: '2', name: 'Κνωσός', entries },
    { type: 'place', id: '3', name: 'Κνωσός', entries: [] }
] });
const search = (rows, period, precision) => results(rows, { query: 'ΚΝΩΣΟΣ', period, precision });

test('month-only anchors and stays remain accessible outside exact dates and lanes', () => {
    const rows = trip([period('stay', '0001-01', '9999-12'), at('2027-08-12'), at('2027-08-15'),
        period('window', '2027-08', '2027-09-10', false)]);
    assert.equal(opening(rows), '2027-08');
    assert.equal(search(rows, '2027-08').length, 4);
    assert.equal(search(rows, '2027-08-15').length, 1);
    assert.equal(search(rows, '2027-09-10', 'incomplete').length, 1);
    assert.equal(search(rows, '', 'unplanned').length, 1);
    assert.equal(daily(rows, '2027-08-11').length, 0);
    assert.equal(rows.filter(row => intersection(row, '2027-08', true)).length, 3);
    assert.match(calendar(rows, '2027-08-15', 'day'), /<summary>planned/);
    assert.equal(shift('0099-01-31', 1, 'month'), '0099-02-28');
    assert.equal(week('0001-01-01', 7)[0], null);
    assert.equal(shift('9999-12-31', 1), null);
    assert.equal(validPeriod('2027-02-29'), false);
});

test('one continuation, overlapping labels, stable authored ties and separate context', () => {
    const late = { entry: { ...at('2027-06-12T23:30').entry, id: 'late' }, continuous: true, derivedEnd: value('2027-06-13T01:00') };
    const rows = trip([late, period('stay', '2027-06-10', '2027-06-13'),
        period('window', '2027-06-10', '2027-06-13'), at('2027-06-12T23:30'),
        period('travel', '2027-06-12T23:35', '2027-06-13T00:00')]);
    assert.deepEqual(daily(rows, '2027-06-12').map(row => row.index), [0, 3, 4, 1, 2]);
    assert.equal(search(rows, '2027-06-13').filter(hit => hit.row.derivedEnd).length, 1);
    assert.match(calendar(rows, '2027-06-13', 'day'), /sc-checkout/);
    const grid = calendar(rows, '2027-06-12', 'week');
    assert.match(grid, /height:30px/);
    assert.doesNotMatch(grid, /top:0px;height:1440px/);
    assert.equal(daily(rows, '2027-06-14').length, 0);
});

test('undated ideas and open or incomparable journeys never fill the intervening days', () => {
    const journey = period('travel', '1910-01-01T22:00', '1910-01-04T08:00', false);
    journey.entry.when.start.value.zone = 'Europe/Athens';
    journey.entry.when.end.value.zone = 'Europe/London';
    const rows = inventory({ title: 'Archive', tripId: 'trip', targets: [
        { type: 'region', id: 'r', name: 'West', entries: [] },
        { type: 'segment', id: 's', name: 'Crossing', anchors: ['Πειραιάς', 'London'], entries: [
            journey, { entry: { id: 'open', when: { form: 'period', start: { state: 'flexible' },
                end: { state: 'known', value: value('1910-01-06') } } } },
            { entry: { id: 'idea', when: { form: 'unknown' } } }
        ] }
    ] });
    assert.equal(opening(rows), '1910-01-01T22:00');
    assert.equal(daily(rows, '1910-01-02').length, 0);
    assert.equal(results(rows, { query: 'ΠΕΙΡΑΙΑΣ', period: '1910-01-04' })[0].anchor, '1910-01-04T08:00');
    assert.equal(results(rows, { query: 'crossing', precision: 'incomplete' })[0].anchor, '1910-01-06');
    assert.equal(results(rows, { query: '', precision: 'unknown' }).length, 1);
    const empty = rows.filter(row => !row.entry);
    assert.equal(opening(empty), undefined);
    assert.match(calendar(empty, '2027-01-01', 'month'), /alert-info/);
});
