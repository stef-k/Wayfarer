import { card } from './presentation.js';

/** Hydrate card groups as they approach the viewport. Keep a direct path to deep search hits. */
export const cardLists = (content, onAdded) => {
    let groups = [];
    const fill = slot => {
        if (!slot?.isConnected || !slot.hasAttribute('data-more')) return;
        observer.unobserve(slot);
        const { rows, day, result } = groups[slot.dataset.more];
        const from = Number(slot.dataset.from);
        slot.innerHTML = rows.slice(from, from + 32).map(row => card(row, day, result)).join('');
        slot.removeAttribute('data-more');
        onAdded(slot);
    };
    const observer = new IntersectionObserver(entries => {
        for (const entry of entries) if (entry.isIntersecting) fill(entry.target);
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
                else observer.observe(slot);
            }
        }
    };
};
