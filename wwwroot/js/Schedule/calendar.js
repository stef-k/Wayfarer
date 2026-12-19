import { regionalWeekStart } from '../Areas/User/Timeline/calendar-scope.js';
import { message } from '../localization/messages.js';

/** Gregorian arithmetic only. ISO strings avoid the Date.UTC 0–99 year remapping. */
export const civil = day => new Date(day + 'T00:00:00Z');
const iso = date => date.getUTCFullYear() >= 1 && date.getUTCFullYear() <= 9999
    ? date.toISOString().slice(0, 10) : null;
export const validPeriod = value => /^\d{4}(-\d{2}(-\d{2})?)?$/.test(value) &&
    iso(civil((value + '-01-01').slice(0, 10))) === (value + '-01-01').slice(0, 10);

/** Clamp month navigation to the last actual day, including leap years. */
export const shift = (day, distance, view = 'day') => {
    const date = civil(day);
    if (view === 'month') {
        const original = date.getUTCDate();
        date.setUTCMonth(date.getUTCMonth() + distance + 1, 0);
        date.setUTCDate(Math.min(original, date.getUTCDate()));
    } else date.setUTCDate(date.getUTCDate() + distance * (view === 'week' ? 7 : 1));
    return iso(date);
};

/** Leave cells outside supported years blank. */
export const week = (day, first = regionalWeekStart().day) => {
    const offset = (civil(day).getUTCDay() - first + 7) % 7;
    return Array.from({ length: 7 }, (_, index) => shift(day, index - offset));
};

/** Fold accents and both Greek sigma forms identically for queries and saved names. */
export const fold = text => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replaceAll('ς', 'σ');

/** Preserve the viewer trail even when the author supplied a separate title. */
const describe = target => {
    if (target.shadow) return message('Shell.UnassignedPlaces', 'Unassigned Places');
    if (!target.anchors) return target.name;
    return target.anchors.map((name, i, all) => {
        if (name) return name;
        if (!i) return message('Viewer.UnlinkedStart', 'Unlinked start');
        return i === all.length - 1 ? message('Viewer.UnlinkedEnd', 'Unlinked end')
            : message('Viewer.UnnamedWaypoint', 'Unnamed waypoint');
    }).join(' → ') || message('Viewer.JourneyUnavailable', 'Journey unavailable');
};

/** Flatten each aggregate once, retaining a row even for targets without Planning. */
export const inventory = ({ tripId, title, targets, media = [], combined = false }) => {
    const galleries = new Map(media.map(item => [item.kind + '/' + item.id, item]));
    const regions = new Map();
    return targets.flatMap((target, order) => {
        const description = describe(target);
        const gallery = galleries.get(target.type + '/' + target.id) ?? galleries.get(target.type + '-cover/' + target.id);
        const object = { ...target, gallery };
        if (target.type === 'region') regions.set(target.id, description);
        const name = target.type === 'segment' && target.name || description;
        const context = regions.get(target.regionId) ?? (target.regionName === 'Unassigned Places'
            ? message('Shell.UnassignedPlaces', 'Unassigned Places') : target.regionName);
        return (target.entries.length ? target.entries : [{}]).map((occurrence, index) => {
            const { entry, derivedEnd } = occurrence;
            const timing = entry?.when;
            const start = timing?.value ?? timing?.start?.value;
            const end = timing?.end?.value ?? derivedEnd;
            const anchors = [start, end].filter(Boolean).map(value => value.local).sort();
            const key = [tripId, target.type, target.id, entry?.id].join('/');
            const search = fold([combined ? title : '', name, description, target.mode, entry?.label].join(' '));
            return { ...occurrence, tripId, title, combined, target: object, order, index: occurrence.ordinal ?? index, key, name, description, context,
                start, end, anchors, search, form: timing?.form ?? 'unplanned' };
        });
    });
};

/** Prefer a Trip anchor even when a child is earlier. */
export const opening = rows => {
    const earliest = candidates => candidates.flatMap(row => row.anchors).sort()[0];
    return earliest(rows.filter(row => row.target.type === 'trip')) ?? earliest(rows);
};

/** Return the first matching civil anchor, or the intersection with supported coverage.
 * Month collections deliberately ignore finer anchors. Checkout remains a labelled endpoint.
 */
export const intersection = (row, period, monthOnly = false) => {
    const match = row.anchors.find(anchor => anchor.startsWith(period) && (!monthOnly || anchor.length === 7));
    if (match || !row.continuous) return match;
    const start = row.start.local;
    const end = row.end.local;
    if (monthOnly && start.length !== 7 || period.length === 10 && start.length === 7) return;
    if (start.slice(0, period.length) < period && period < end.slice(0, period.length))
        return (period + '-01-01').slice(0, Math.min(10, start.length));
};

/** Exact-time blocks end exclusively. Midnight can still be an authored endpoint. */
export const clock = (row, day) => {
    const point = row.anchors.find(anchor => anchor.startsWith(day) && anchor.length > 10);
    if (row.continuous && row.start.precision === 'dateTime' && row.start.local.slice(0, 10) < day)
        return '00:00';
    return point?.slice(11);
};

/** Context is never placed into the occupied lanes. */
export const contextItem = row => ['stay', 'window'].includes(row.entry?.kind);
const compare = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const byAuthor = (a, b) => a.title.localeCompare(b.title) || compare(a.tripId, b.tripId)
    || a.order - b.order || a.index - b.index || compare(a.key, b.key);
export const dayOrder = day => (a, b) => compare(clock(a, day) ?? '~', clock(b, day) ?? '~') || byAuthor(a, b);
export const daily = (rows, day) => rows.filter(row => intersection(row, day))
    .sort(dayOrder(day));

/** Keep the matching anchor for navigation, including the end of open or mixed periods. */
export const results = (rows, { query, type, precision, period }) => {
    const needle = fold(query.trim());
    return rows.flatMap(row => {
        if (type && row.target.type !== type || !row.search.includes(needle)) return [];
        const incomplete = row.form === 'period' && (!row.start || !row.end || row.start.precision !== row.end.precision);
        if (precision && ![row.form, row.start?.precision, row.end?.precision, incomplete && 'incomplete'].includes(precision))
            return [];
        const anchor = period ? intersection(row, period) : row.anchors[0];
        return period && !anchor ? [] : [{ row, anchor }];
    }).sort((a, b) => compare(a.anchor ?? '~', b.anchor ?? '~') || byAuthor(a.row, b.row));
};

/** Expand only timed Week geometry. A row still owns its count, agenda card and search hit. */
export const weekFragments = (items, day) => items.flatMap(row => {
    if (!row.continuous && (row.form === 'period' || row.derivedEnd)) {
        return [row.start, row.end].flatMap((point, index) =>
            point?.local.startsWith(day + 'T')
                ? [{ row, time: point.local.slice(11), point, isEnd: index === 1 }] : []);
    }
    return [{ row, time: clock(row, day) }];
}).sort((a, b) => compare(a.time, b.time) || byAuthor(a.row, b.row));

/** Index single-day anchors once. Consult shared intersection only for potentially spanning rows. */
export const visibleDays = (rows, days) => {
    const groups = new Map(days.filter(Boolean).map(day => [day, []]));
    for (const row of rows) {
        const first = row.anchors[0]?.slice(0, 10);
        if (!first) continue;
        const last = row.anchors.at(-1).slice(0, 10);
        if (first === last || !row.continuous) {
            groups.get(first)?.push(row);
            if (first !== last) groups.get(last)?.push(row);
        } else {
            for (const [day, group] of groups) if (intersection(row, day)) group.push(row);
        }
    }
    return groups;
};
