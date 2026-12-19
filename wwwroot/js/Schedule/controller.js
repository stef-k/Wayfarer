import { inventory, opening, results, shift, validPeriod, week } from './calendar.js';
import { calendar, card, t } from './presentation.js';

/** In-memory reader. Its host supplies the private snapshot, media and object navigation. */
export const mountCalendar = (root, { navigate, photos }) => {
    const get = selector => root.querySelector(selector);
    const scroll = get('.schedule-scroll');
    const status = get('[data-status]');
    const content = get('[data-content]');
    const query = get('[data-query]');
    const period = get('[data-period]');
    const type = get('[data-type]');
    const precision = get('[data-precision]');
    const jump = get('[data-date]');
    const options = get('[data-options]');
    const back = get('[data-back]');
    let rows = [], matches = [], day, view, chosen, position;
    let searching = false;
    const select = (element, names) => {
        for (const name of ['', ...names]) element.add(new Option(t(name || 'all'), name));
    };
    select(type, ['trip', 'region', 'place', 'area', 'segment']);
    select(precision, ['month', 'date', 'dateTime', 'incomplete', 'flexible', 'unknown', 'unspecified', 'unplanned']);

    /** A search period is independent of the visible date. */
    const filters = () => ({ query: query.value, period: period.value.trim(), type: type.value, precision: precision.value });
    const filtered = () => Object.values(filters()).some(Boolean);
    const render = () => {
        get('[data-actions]').hidden = !filtered();
        back.hidden = searching;
        if (searching) {
            const invalid = filters().period && !validPeriod(filters().period);
            matches = invalid ? [] : results(rows, filters());
            status.textContent = invalid ? t('invalid') : matches.length ? t('results', matches.length) : t('none');
            status.classList.remove('visually-hidden');
            content.innerHTML = matches.map(({ row }) => card(row, null, true)).join('');
            return;
        }
        status.classList.add('visually-hidden');
        status.textContent = t(view) + ' · ' + day;
        content.innerHTML = calendar(rows, day, view);
        const grid = get('.sc-week');
        if (grid) {
            // Prefer the selected day's first anchor, keeping off-hours reachable in both directions.
            const first = grid.querySelector(`.sc-block[data-on="${day}"]`) ?? grid.querySelector('.sc-block');
            grid.scrollTop = first ? Math.max(0, parseInt(first.style.top) - 60) : 480;
            const selected = grid.querySelector('[aria-pressed=true]');
            grid.scrollLeft = selected.offsetLeft - (grid.clientWidth - selected.clientWidth) / 2;
        }
        get('.sc-strip [aria-pressed=true]')?.scrollIntoView({ block: 'nearest', inline: 'center' });
        if (view === 'day') photos(content, rows);
    };

    /** Never assume that the highlighted item belongs to the exact-day agenda. */
    const highlight = key => {
        const element = get(`[data-object="${key}"]`);
        if (!element) return;
        const section = element.closest('details');
        if (section) section.open = true;
        element.setAttribute('aria-current', 'true');
        element.focus({ preventScroll: true });
        element.scrollIntoView({ block: 'nearest' });
    };
    const show = (date, mode, key, focus) => {
        if (!date) return;
        day = date;
        view = mode;
        chosen = key;
        searching = false;
        render();
        scroll.scrollTop = 0;
        if (key) highlight(key);
        else get(focus || `[data-view="${mode}"]`)?.focus({ preventScroll: true });
    };
    const restore = () => {
        searching = true;
        render();
        scroll.scrollTop = position?.scroll ?? 0;
        (get(`[data-result="${position?.key}"]`) || query).focus({ preventScroll: true });
    };
    const edit = () => {
        searching = filtered();
        chosen = position = null;
        render();
    };
    query.addEventListener('input', edit);
    options.addEventListener('input', edit);
    back.addEventListener('click', restore);
    get('[data-clear]').addEventListener('click', () => {
        query.value = type.value = precision.value = period.value = '';
        edit();
        query.focus();
    });
    const toggle = (button, panel) => {
        panel.hidden = !panel.hidden;
        button.setAttribute('aria-expanded', String(!panel.hidden));
        if (!panel.hidden) panel.querySelector('input,select').focus();
    };
    get('[data-filters]').onclick = event => toggle(event.currentTarget, options);
    get('[data-jump]').onclick = event => toggle(event.currentTarget, jump);
    jump.onsubmit = event => {
        event.preventDefault();
        const value = jump.querySelector('input').value.trim();
        if (!validPeriod(value)) {
            status.classList.remove('visually-hidden');
            status.textContent = t('invalid');
            return;
        }
        toggle(get('[data-jump]'), jump);
        show((value + '-01-01').slice(0, 10), value.length === 10 ? 'day' : 'month');
    };

    /** Native buttons provide Tab and activation. Arrows also cross period boundaries. */
    content.onkeydown = event => {
        const current = event.target.dataset.day;
        const delta = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 }[event.key];
        if (!current || !delta) return;
        event.preventDefault();
        const next = shift(current, delta);
        show(next, view, null, `[data-day="${next}"]`);
        get(`[data-day="${next}"]`)?.scrollIntoView({ block: 'nearest' });
    };
    content.onclick = event => {
        const button = event.target.closest('button');
        if (!button) return;
        const data = button.dataset;
        if (data.result) {
            position = { scroll: scroll.scrollTop, key: data.result };
            const { anchor } = matches.find(item => item.row.key === data.result);
            const date = anchor ? (anchor + '-01').slice(0, 10) : day;
            show(date, anchor?.length === 7 ? 'month' : 'day', data.result);
        } else if (data.object) {
            if (!navigate(rows.find(row => row.key === data.object))) {
                status.classList.remove('visually-hidden');
                status.textContent = t('changed');
            }
        } else if (data.view) show(day, data.view);
        else if (data.step) {
            const step = +data.step;
            const next = shift(day, step, view);
            const edge = step > 0 ? '9999-12-31' : '0001-01-01';
            const partial = view === 'week' && !week(day).includes(edge);
            show(next ?? (partial ? edge : null), view, null, `[data-step="${step}"]`);
        } else if (data.day) show(data.day, 'day');
        else if (data.reveal) show(data.on, 'day', data.reveal);
    };
    root.addEventListener('cancel', event => {
        if (!jump.hidden || !options.hidden) {
            event.preventDefault();
            const button = get(jump.hidden ? '[data-filters]' : '[data-jump]');
            button.click();
            button.focus();
        }
    });

    /** Refresh admission each time, preserving viewing state only in this document. */
    let previous;
    return {
        save() {
            const grid = get('.sc-week');
            previous = { top: scroll.scrollTop, y: grid?.scrollTop, x: grid?.scrollLeft,
                open: [...content.querySelectorAll('details')].map(el => el.open) };
            content.replaceChildren();
            rows = matches = [];
        },
        load(snapshot) {
            rows = inventory(snapshot);
            const anchor = opening(rows);
            day ??= anchor ? (anchor + '-01').slice(0, 10) : new Date().toLocaleDateString('sv-SE');
            view ??= !anchor || anchor.length === 7 ? 'month' : 'day';
            render();
            if (chosen) highlight(chosen);
            if (!previous) return;
            content.querySelectorAll('details').forEach((el, i) => { el.open = previous.open[i] ?? el.open; });
            get('.sc-week')?.scrollTo(previous.x, previous.y);
            scroll.scrollTop = previous.top;
        }
    };
};
