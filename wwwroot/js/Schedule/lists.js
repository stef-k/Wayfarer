import { card } from './presentation.js';

/** Hydrate card groups as they approach the viewport. Keep a direct path to deep search hits. */
export const cardLists = (content, onAdded) => {
    let groups = [];
    const fill = slot => {
        if (!slot?.isConnected || slot.childElementCount) return;
        const { rows, day, result } = groups[slot.dataset.more];
        const from = Number(slot.dataset.from);
        slot.innerHTML = rows.slice(from, from + 32).map(row => card(row, day, result)).join('');
        slot.style.minHeight = '';
        onAdded(slot);
    };
    const observer = new IntersectionObserver(entries => {
        for (const { target, isIntersecting } of entries) {
            if (isIntersecting) fill(target);
            else if (target.childElementCount && target.offsetHeight && !target.contains(document.activeElement)
                && !target.querySelector('[aria-current=true]')) {
                // Preserve measured scroll geometry while releasing offscreen cards and media.
                target.style.minHeight = target.offsetHeight + 'px';
                target.replaceChildren();
            }
        }
    }, { rootMargin: '250px' });
    return {
        reset() {
            observer.disconnect();
            groups = [];
        },
        cards(rows, day, result = false) {
            if (rows.length <= 32) return rows.map(row => card(row, day, result)).join('');
            const id = groups.push({ rows, day, result }) - 1;
            let html = '';
            for (let from = 0; from < rows.length; from += 32)
                html += `<div data-more="${id}" data-from="${from}" style="min-height:${Math.min(32, rows.length - from) * 96}px"></div>`;
            return html;
        },
        mount(key) {
            for (const slot of content.querySelectorAll('[data-more]')) {
                const group = groups[slot.dataset.more];
                const from = Number(slot.dataset.from);
                if (key && group.rows.slice(from, from + 32).some(row => row.key === key)) fill(slot);
                observer.observe(slot);
            }
        }
    };
};

/** Anchor the focused match even when preceding virtual groups change height or order. */
export const focusMatch = (scroll, match, top) => {
    match.focus({ preventScroll: true });
    scroll.scrollTop += match.getBoundingClientRect().top - top;
};

/** Snapshot position and focus before replacing a partial calendar with more results. */
export const repaint = (content, scroll, render, chosen, searching, highlight) => {
    const get = selector => content.querySelector(selector);
    const active = document.activeElement;
    const field = ['result', 'object', 'day', 'step', 'view', 'reveal'].find(key => active?.dataset[key]);
    const value = active?.dataset[field];
    const matchTop = field === 'result' && active.getBoundingClientRect().top;
    const on = active?.dataset.on;
    const top = scroll.scrollTop;
    const grid = get('.sc-week');
    const gridPosition = [grid?.scrollLeft, grid?.scrollTop];
    const open = [...content.querySelectorAll('details')].map(el => el.open);
    render(value || chosen);
    content.querySelectorAll('details').forEach((el, i) => { el.open = open[i] ?? el.open; });
    if (grid) get('.sc-week')?.scrollTo(...gridPosition);
    scroll.scrollTop = top;
    if (field) {
        const date = on ? `[data-on="${on}"]` : '';
        const replacement = get(`[data-${field}="${value}"]${date}`);
        if (replacement && field === 'result') focusMatch(scroll, replacement, matchTop);
        else replacement?.focus({ preventScroll: true });
    }
    if (chosen && !searching) {
        const element = get(`[data-object="${chosen}"]`);
        element?.setAttribute('aria-current', 'true');
        if (element && !field && active === document.body) highlight(chosen);
    }
};
