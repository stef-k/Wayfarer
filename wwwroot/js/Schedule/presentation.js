import { date, message, number } from '../localization/messages.js';
import { encodeFeatureText as escape } from '../util/feature-metadata.js';
import { civil, clock, daily, dayOrder, visibleDays, contextItem, intersection, shift, week, weekFragments } from './calendar.js';

/** Only translated labels and encoded display values enter markup. */
export const t = (key, ...args) => message('Viewer.Schedule' + key, key, ...args);
const format = (day, options) => date(civil(day), { ...options, timeZone: 'UTC' });
const heading = day => format(day, { dateStyle: 'full' });
/** Localize month precision consistently in calendars and owner review. */
export const monthTitle = day => format(day, { month: 'long', year: 'numeric' });
const pad = n => String(n).padStart(2, '0');
const offset = seconds => {
    const n = Math.abs(seconds);
    return ' UTC' + (seconds < 0 ? '−' : '+') + pad(Math.floor(n / 3600)) + ':' +
        pad(Math.floor(n / 60) % 60) + (n % 60 ? ':' + pad(n % 60) : '');
};

/** Endpoints retain their independent zone and explicit fold choice. */
const zoneLabel = value => (value.zone ? ' ' + value.zone : '')
    + (value.selectedOffsetSeconds == null ? '' : offset(value.selectedOffsetSeconds));
export const endpoint = value => value.local.replace('T', ' ') + zoneLabel(value);
const bound = part => part?.value ? endpoint(part.value) : t(part?.state ?? 'missing');

/** Explicit zero represents a moment. Absence can leave duration unknown. */
export const allocation = (minutes, showUnknown) => {
    if (minutes === 0) return t('moment');
    if (minutes) return t('minutes', number(minutes));
    return showUnknown ? t('duration') : null;
};

const timing = row => {
    const { entry, form, derivedEnd } = row;
    if (form === 'period') return [
        t('start') + ' · ' + bound(entry.when.start),
        t(entry.kind === 'stay' ? 'checkout' : 'end') + ' · ' + bound(entry.when.end)
    ];
    const parts = [row.start ? endpoint(row.start) : t(form)];
    const duration = allocation(entry?.allocationMinutes, row.start?.precision === 'dateTime' && !contextItem(row));
    if (duration) parts.push(duration);
    if (derivedEnd) parts.push(t('derived') + ' · ' + endpoint(derivedEnd));
    return parts;
};

/** The viewer's saved transport estimates do not define Planning occupancy. */
const journey = row => {
    const { mode, estimatedDistanceKm, minutes } = row.target;
    return [mode, row.description !== row.name && row.description,
        estimatedDistanceKm != null && number(estimatedDistanceKm) + ' km',
        minutes != null && t('estimate') + ' · ' + t('minutes', number(minutes))].filter(Boolean).join(' · ');
};

export const marker = target => {
    if (target.type === 'place') {
        const color = encodeURIComponent(target.markerColor?.trim() || 'bg-blue');
        const icon = encodeURIComponent(target.iconName?.trim().toLowerCase() || 'marker');
        return `<img width="24" height="41" alt="" data-marker src="/icons/wayfarer-map-icons/dist/png/marker/${color}/${icon}.png">`;
    }
    const glyph = { region: 'map', area: 'bounding-box', segment: 'signpost-split', trip: 'suitcase' };
    return `<i class="bi bi-${glyph[target.type]} fs-5" aria-hidden="true"></i>`;
};

/** One full, keyboard-operable occurrence. The result and agenda use identical disambiguation. */
export const card = (row, day, result = false) => {
    const { entry, target } = row;
    const time = day && clock(row, day);
    const continued = day && row.continuous && row.start.local.slice(0, 10) < day;
    const checkout = day && entry?.kind === 'stay' && row.end?.local.startsWith(day);
    const kind = checkout ? 'checkout' : entry?.kind ?? 'unclassified';
    // Search still reveals the saved card. Only an actual viewer destination can be opened.
    const readOnly = target.viewerMissing && !result;
    const tag = readOnly ? 'article tabindex="-1"' : 'button type="button"';
    const details = [row.combined && row.name !== row.attribution && row.attribution, t(target.type), row.context, entry && t(kind), target.viewerMissing && t('scheduleOnly'),
        (result || row.combined) && `#${row.order + 1}.${row.index + 1}`].filter(Boolean);
    const meta = [continued && !checkout && t('continued'), ...timing(row)].filter(Boolean);
    const warning = [row.ambiguous && t('ambiguous'), row.diagnostic?.message].filter(Boolean).join(' · ');
    return `<${tag} class="sc-card sc-${kind}" data-${result ? 'result' : 'object'}="${row.key}"${day ? ` data-on="${day}"` : ''}>
        ${time ? `<time>${time}</time>` : ''}${marker(target)}
        <span class="sc-description">
            <strong>${escape(row.name)}</strong>${entry?.label ? ' · ' + escape(entry.label) : ''}
            <small>${escape(details.join(' · '))}</small>
            <small>${escape(meta.join(' · '))}</small>
            ${target.type === 'segment' ? '<small>' + escape(journey(row)) + '</small>' : ''}
            ${warning ? '<strong class="text-warning-emphasis">' + escape(warning) + '</strong>' : ''}
        </span>
        ${result || readOnly ? '' : `<i class="bi bi-chevron-right" aria-label="${t('open')}"></i>`}
    </${readOnly ? 'article' : 'button'}>`;
};

/** Mounted calendars supply viewport-aware groups for long lists. */
const initialCards = (rows, day) => rows.slice(0, 32).map(row => card(row, day)).join('');
const agenda = (items, day, { cards, partial }) => {
    const activity = items.filter(row => !contextItem(row));
    const untimed = activity.filter(row => !clock(row, day));
    return `<article class="sc-sheet sc-agenda">
        <small>${t('local')}</small><h3 class="h5 mt-1 mb-3">${heading(day)}</h3>
        ${cards(items.filter(contextItem), day)}
        ${cards(activity.filter(row => clock(row, day)), day)}
        ${untimed.length ? '<h4 class="h6 mt-3">' + t('untimed') + '</h4>' + cards(untimed, day) : ''}
        ${items.length || partial ? '' : t('empty')}
    </article>`;
};

/** Same selectable day buttons in all views, including days with no activities. */
const dayButton = (day, selected, content, count = null) => {
    if (!day) return '<span></span>';
    const label = heading(day) + (count === null ? '' : ' · ' + t('count', count));
    return `<button type="button" data-day="${day}" aria-pressed="${day === selected}" aria-label="${label}">${content}</button>`;
};
const shortDay = day => day && format(day, { weekday: 'short', day: 'numeric' });
const chip = (row, day) => {
    const checkout = row.entry.kind === 'stay' && row.end?.local.startsWith(day);
    const kind = checkout ? 'checkout' : row.entry.kind;
    const label = (row.combined ? row.attribution + ' · ' : '') + (contextItem(row) ? t(kind) + ' · ' : '') + (row.entry.label || row.name);
    return `<span class="sc-chip sc-${kind}" title="${escape(label)}">${escape(label)}</span>`;
};

const month = (rows, day, options) => {
    const first = day.slice(0, 7) + '-01';
    const start = week(first).indexOf(first);
    const labels = week('2024-01-01').map(d => `<small>${format(d, { weekday: 'short' })}</small>`);
    const cells = Array(start).fill('<span></span>');
    const dates = [];
    for (let d = first; d && d.startsWith(first.slice(0, 7)); d = shift(d, 1)) dates.push(d);
    const groups = visibleDays(rows, dates);
    for (const [d, group] of groups) {
        // A cell needs a count and two representatives, never a sorted copy of every row.
        let context, activity, total = 0;
        const earlier = dayOrder(d);
        for (const row of group) {
            total++;
            if (contextItem(row)) {
                if (!context || earlier(row, context) < 0) context = row;
            } else if (!activity || earlier(row, activity) < 0) activity = row;
        }
        const count = total ? `<b>${total}</b>` : '';
        const label = `<span class="sc-number">${+d.slice(8)}${count}</span>`;
        cells.push(dayButton(d, day, label + (context ? chip(context, d) : '')
            + (activity ? chip(activity, d) : ''), total));
    }
    while (cells.length % 7) cells.push('<span></span>');
    return `<div class="sc-layout"><div class="sc-sheet sc-month">${labels.join('')}${cells.join('')}</div>
        ${agenda(groups.get(day).sort(dayOrder(day)), day, options)}</div>`;
};

/** Clip to this day only. Point labels have a minimum hit area without asserting a duration. */
const minute = time => +time.slice(0, 2) * 60 + +time.slice(3, 5);
const block = ({ row, time, point, isEnd }, day) => {
    const start = minute(time);
    let end = start;
    if (row.continuous) end = row.end.local.slice(0, 10) > day ? 1440 : minute(row.end.local.slice(11));
    let label = time;
    if (point) {
        const roles = row.entry.kind === 'travel' ? ['departure', 'arrival'] : ['start', 'end'];
        const role = isEnd && row.derivedEnd ? 'derived' : roles[isEnd ? 1 : 0];
        label += ' ' + t(role) + zoneLabel(point);
    }
    return { row, start, end, label };
};

/** Allocate separate lanes for intersecting labels, including simultaneous moments. */
const lanes = (items, day) => {
    let ends = [];
    const blocks = weekFragments(items, day).map(fragment => block(fragment, day));
    for (const item of blocks) {
        // A later independent activity can use the full column again.
        if (ends.every(end => end <= item.start)) ends = [];
        item.cluster = ends;
        let lane = ends.findIndex(end => end <= item.start);
        if (lane < 0) lane = ends.length;
        item.lane = lane;
        ends[lane] = Math.max(item.end, item.start + 32);
    }
    return blocks.map(({ row, start, end, lane, cluster, label: clockLabel }) => {
        const label = clockLabel + ' ' + [row.combined && row.attribution, row.entry.label, row.name !== row.attribution && row.name].filter(Boolean).join(' · ');
        const style = `top:${start}px;height:${end - start}px;left:${100 * lane / cluster.length}%;width:${100 / cluster.length}%`;
        return `<button type="button" data-reveal="${row.key}" data-on="${day}" style="${style}"
            class="sc-block ${end === start ? 'sc-point' : ''}" title="${escape(label)}">${escape(label)}</button>`;
    }).join('');
};

const weekView = (rows, day, days, options) => {
    const hours = Array.from({ length: 24 }, (_, i) => `<small>${pad(i)}:00</small>`).join('');
    const heads = [], columns = [];
    const groups = visibleDays(rows, days);
    for (const d of days) {
        const items = d ? groups.get(d).sort(dayOrder(d)) : [];
        const timed = [], extra = [];
        for (const row of items) {
            const midnightEnd = row.continuous && row.start.local.slice(0, 10) < d && row.end.local === d + 'T00:00';
            if (contextItem(row) || !clock(row, d) || midnightEnd) extra.push(row);
            else timed.push(row);
        }
        heads.push(dayButton(d, day, shortDay(d) + ' · ' + items.length + (timed.length > 32 ? '<small>' + t('more') + '</small>' : '') + extra.slice(0, 2).map(row => chip(row, d)).join(''), items.length));
        columns.push(`<div class="sc-column">${lanes(timed.slice(0, 32), d)}</div>`);
    }
    return `<div class="sc-sheet sc-week"><div class="sc-week-head"><span></span>${heads.join('')}</div>
        <div class="sc-grid"><div>${hours}</div>${columns.join('')}</div></div>
        <details class="sc-sheet sc-alternative"><summary>${t('agenda')}</summary>
        ${days.filter(Boolean).map(d => agenda(groups.get(d), d, options)).join('')}</details>`;
};

const collection = (title, items, open, cards) => items.length ? `<details class="sc-sheet" ${open ? 'open' : ''}>
    <summary>${title} · ${items.length}</summary>${cards(items)}</details>` : '';

/** The selected day is a navigation cursor, independent of month-only Planning. */
export const calendar = (rows, day, view, cards = initialCards, partial = false, combined = false) => {
    const options = { cards, partial };
    const days = week(day);
    const title = view === 'week' ? days.filter(Boolean).map(d => format(d, { dateStyle: 'medium' })).filter((_, i, a) => !i || i === a.length - 1).join(' – ')
        : monthTitle(day);
    const switcher = ['month', 'week', 'day'].map(mode =>
        `<button class="btn btn-outline-primary" type="button" data-view="${mode}" aria-pressed="${mode === view}">${t(mode)}</button>`).join('');
    const nav = `<div class="sc-nav"><div class="d-flex align-items-center gap-2">
        <button type="button" class="btn btn-sm btn-outline-secondary" data-step="-1" aria-label="${t('prev')}">‹</button>
        <strong>${title}</strong>
        <button type="button" class="btn btn-sm btn-outline-secondary" data-step="1" aria-label="${t('next')}">›</button>
        </div><div class="btn-group btn-group-sm">${switcher}</div></div>`;
    const strip = days.map(d => dayButton(d, day, shortDay(d))).join('');
    const body = view === 'month' ? month(rows, day, options) : view === 'week' ? weekView(rows, day, days, options)
        : `<div class="sc-day"><div class="sc-strip">${strip}</div>${agenda(daily(rows, day), day, options)}</div>`;
    const monthRows = rows.filter(row => intersection(row, day.slice(0, 7), true));
    const loose = rows.filter(row => row.entry && !row.anchors.length);
    const undated = !combined && !partial && !rows.some(row => row.anchors.length);
    return nav + (undated ? `<p class="alert alert-info">${t('guide')}</p>` : '') + body
        + collection(t('planned', monthTitle(day)), monthRows, view === 'month', cards)
        + collection(t('loose'), loose, undated, cards)
        + collection(t('unplanned'), rows.filter(row => !row.entry), undated, cards);
};
