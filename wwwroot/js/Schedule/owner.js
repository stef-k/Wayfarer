import { mountCalendar } from './controller.js';
import { fold } from './calendar.js';
import { destination, revalidate } from './destination.js';
import { photos, markers } from './media.js';
import { t } from './presentation.js';
import { progressive } from './stream.js';

const root = document.querySelector('#schedule');
const get = selector => root.querySelector(selector);
const selected = new Set();
const picker = get('[data-picker]');
const toggle = get('[data-trips]');
const find = get('[data-find-trip]');
const list = get('[data-list]');
const progress = state => {
    get('[data-progress]').textContent = t(state);
    get('[data-retry]').hidden = ['partial', 'complete'].includes(state);
};
const stream = progressive(progress);

/** Native checkboxes retain keyboard focus as the directory grows. */
const labels = new Map();
const update = (trips, partial) => {
    if (!partial || !trips.size) {
        for (const [id, label] of labels) {
            if (trips.has(id)) continue;
            label.remove();
            labels.delete(id);
        }
    }
    for (const { id, name, label: title } of trips.values()) {
        let label = labels.get(id);
        if (!label) {
            label = document.createElement('label');
            const input = document.createElement('input');
            input.type = 'checkbox';
            input.value = id;
            input.checked = selected.has(id);
            label.append(input, document.createTextNode(''));
            labels.set(id, label);
            list.append(label);
        }
        label.lastChild.textContent = ' ' + title;
        label.hidden = !fold(name).includes(fold(find.value));
    }
};
const selection = () => [...selected];
const change = () => {
    toggle.textContent = t('trips') + (selected.size ? ' · ' + selected.size : '');
    reader.edit();
};
toggle.onclick = () => {
    picker.hidden = !picker.hidden;
    toggle.setAttribute('aria-expanded', String(!picker.hidden));
    if (!picker.hidden) find.focus();
};
find.oninput = () => {
    for (const label of labels.values()) label.hidden = !fold(label.textContent).includes(fold(find.value));
};
list.onchange = ({ target }) => {
    if (target.checked) selected.add(target.value);
    else selected.delete(target.value);
    change();
};
get('[data-all]').onclick = () => {
    selected.clear();
    for (const label of labels.values()) label.firstChild.checked = false;
    change();
};

/** Leave the original document mounted. The viewer takes the selection only from its own opener. */
const pending = new WeakMap();
window.takeScheduleSelection = child => {
    const selection = pending.get(child);
    pending.delete(child);
    return selection;
};
const navigate = (row, date) => {
    const feedback = get('[data-navigation]');
    feedback.textContent = '';
    const child = window.open('about:blank', '_blank');
    if (!child) {
        feedback.textContent = t('popup');
        return true;
    }
    const expected = destination(row);
    const open = async () => {
        const response = await fetch(`/api/trips/${row.tripId}/editor/planning/schedule`, { cache: 'no-store' });
        if (!response.ok || response.redirected || !revalidate(await response.json(), expected, date)) throw new Error();
        if (child.closed) return;
        pending.set(child, { expected, date });
        child.location.replace('/User/Trip/View/' + row.tripId);
    };
    open().catch(() => {
        pending.delete(child);
        if (child.closed) return;
        child.close();
        feedback.textContent = t('stale');
    });
    return true;
};

markers(root);
const reader = mountCalendar(root, { navigate, photos: (content, rows) => photos(content, rows, stream.signal),
    source: { read: stream.read, selection, update } });
const clock = () => { get('[data-now]').textContent = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); };
clock();
setInterval(clock, 30000);
window.addEventListener('pagehide', stream.stop);
reader.start();
