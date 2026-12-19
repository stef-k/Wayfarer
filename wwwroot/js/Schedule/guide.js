import { marker, t } from './presentation.js';
import { markers } from './media.js';
import { openTarget } from './navigation.js';
import { encodeFeatureText as escape } from '../util/feature-metadata.js';

export const root = document.querySelector('#trip-guide');
export const content = root.querySelector('[data-content]');
export const status = root.querySelector('[role=status]');
export const trip = root.dataset.trip;
root.querySelector('[data-close]').onclick = () => root.close();
root.querySelector('[data-theme]').onclick = () => document.querySelector('#themeToggle').click();
markers(root);
root.addEventListener('close', () => {
    content.replaceChildren();
    status.textContent = '';
});
window.addEventListener('pagehide', () => root.close());

/** Search only rendered fields and keep the query in this dialog. */
export const search = () => `<input type="search" class="form-control my-2" autocomplete="off"
    aria-label="${t('guideSearch')}" placeholder="${t('guideSearch')}">`;
export const normalize = value => value.toLocaleLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replaceAll('ς', 'σ');

/** The same markup renders the complete preview and anonymous response. */
export const itinerary = (rows, preview = false) => {
    const groups = new Map();
    for (const row of rows) {
        const heading = row.day ? t('day') + ' ' + row.day : t('suggest');
        if (!groups.has(heading)) groups.set(heading, []);
        groups.get(heading).push(row);
    }
    const panel = document.createElement('section');
    panel.innerHTML = `<p class="text-body-secondary">${t('suggested')}</p>${preview ? '' : search()}
        <nav></nav><div></div><p hidden role="status">${t('none')}</p>`;
    content.append(panel);
    const nav = panel.querySelector('nav');
    const list = panel.querySelector('div');
    const filter = query => {
        nav.replaceChildren();
        list.replaceChildren();
        for (const [heading, activities] of groups) {
            const section = document.createElement('section');
            section.innerHTML = `<h3 tabindex="-1" class="h5 mt-4">${heading}</h3>`;
            for (const row of activities) {
                const card = activity(row, preview);
                if (!normalize(heading + ' ' + card.textContent).includes(query)) continue;
                section.append(card);
            }
            if (section.childElementCount === 1) continue;
            const link = document.createElement('button');
            link.className = 'btn btn-outline-primary rounded-pill';
            link.textContent = heading;
            link.onclick = () => section.firstElementChild.focus();
            nav.append(link);
            list.append(section);
        }
        panel.lastElementChild.hidden = !!list.childElementCount;
    };
    filter('');
    if (!preview) panel.querySelector('input').oninput = event => filter(normalize(event.target.value.trim()));
};

/** Independently anchored local days carry endpoint roles, never a coverage arrow. */
export const role = (meaning, first) => meaning === 'travel'
    ? t(first ? 'departure' : 'arrival') : t(first ? 'start' : 'end');

const activity = (row, preview) => {
    const { target, day, through, clock, until, context, meaning } = row;
    const card = document.createElement(preview ? 'div' : 'button');
    card.className = 'guide-card w-100 text-start d-flex align-items-center gap-3 p-3 mb-2 rounded shadow-sm bg-body text-body';
    const endpoint = (first, number, time) =>
        [role(meaning, first), t('day'), number, time].filter(Boolean).join(' ');
    const timing = row.startDay
        ? endpoint(true, row.startDay, clock) + ' · ' + endpoint(false, row.endDay, until)
        : [clock, through && day !== through ? t('day') + ' ' + through : '',
        until && (meaning === 'stay' ? t('checkout') : t('end')) + ' ' + until].filter(Boolean).join(' → ');
    const detail = [t(target.type), meaning !== 'unclassified' && t(meaning), context && t(context)].filter(Boolean);
    card.innerHTML = `${marker(target)}<span class="flex-grow-1">
        <strong class="text-primary-emphasis d-block">${timing}</strong>
        <span class="fw-semibold">${escape(target.name)}</span>
        <small class="d-block text-body-secondary">${detail.join(' · ')}</small></span>`;
    if (target.cover) {
        const image = new Image();
        image.className = 'guide-cover rounded';
        image.alt = '';
        image.onerror = () => image.remove();
        image.src = target.cover;
        card.append(image);
    }
    if (!preview) card.onclick = () => {
        if (!openTarget(root, target)) status.textContent = t('changed');
    };
    return card;
};
