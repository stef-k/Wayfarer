import { revalidate } from './destination.js';
import { photos, markers } from './media.js';
import { mountCalendar } from './controller.js';
import { t } from './presentation.js';

const root = document.querySelector('#schedule');
const opener = document.querySelector('#open-schedule');
const status = root.querySelector('[data-status]');
const panel = root.querySelector('[data-calendar]');
const theme = document.querySelector('#themeToggle');
let request;

/** Explicit object selection alone may move the underlying viewer. */
const navigate = ({ target }) => {
    const { type, id } = target;
    const selector = type === 'region' ? '.accordion-item' : '.' + type + '-list-item';
    const node = type === 'trip' ? document.querySelector('#sidebar-primary h5')
        : document.querySelector(`#sidebar-primary ${selector}[data-${type}-id="${id}"]`);
    if (!node) return false;
    root.close();
    const collapse = node.closest('.accordion-collapse');
    if (collapse && !collapse.classList.contains('show')) bootstrap.Collapse.getOrCreateInstance(collapse, { toggle: false }).show();
    if (type === 'place') node.click();
    if (type === 'segment') node.querySelector('.segment-selection-button')?.click();
    const focus = type === 'place' ? document.querySelector('#sidebar-secondary .btn-back') ?? node : node;
    focus.tabIndex = -1;
    focus.focus();
    focus.scrollIntoView({ block: 'center' });
    return true;
};

const reader = mountCalendar(root, { navigate, photos: (content, rows) => photos(content, rows, request.signal) });
root.querySelector('[data-theme]').onclick = () => theme.click();
root.querySelector('[data-close]').onclick = () => root.close();
markers(root);
root.addEventListener('close', () => {
    request.abort();
    if (!panel.hidden) reader.save();
    panel.hidden = true;
});
const openSchedule = async selection => {
    request = new AbortController();
    const { signal } = request;
    status.classList.remove('visually-hidden');
    status.textContent = t('loading');
    root.showModal();
    try {
        const url = `/api/trips/${root.dataset.trip}/editor/planning/schedule`;
        const response = await fetch(url, { cache: 'no-store', signal });
        if (signal.aborted) return;
        if (response.redirected || [401, 403, 404].includes(response.status)) {
            status.textContent = t('lost');
            return;
        }
        if (!response.ok) throw new Error();
        const snapshot = await response.json();
        if (signal.aborted) return;
        const row = selection && revalidate(snapshot, selection.expected);
        if (selection && !row) {
            status.textContent = t('stale');
            return;
        }
        panel.hidden = false;
        reader.load(snapshot);
        if (row) {
            const anchor = row.anchors[0];
            const date = selection.date ?? (anchor ? (anchor + '-01').slice(0, 10) : new Date().toLocaleDateString('sv-SE'));
            reader.reveal(date, 'day', row.key);
            return;
        }
        root.querySelector('[data-query]').focus({ preventScroll: true });
    } catch (error) {
        if (signal.aborted) return;
        panel.hidden = true;
        status.classList.remove('visually-hidden');
        status.textContent = t('failed');
    }
};

// A fresh locale document can paint the action before its module dependencies finish loading.
opener.onclick = () => openSchedule();
opener.disabled = false;

// Only a same-origin calendar with this exact window pending can supply a private match.
if (window.opener) {
    let selection;
    try { selection = window.opener.takeScheduleSelection?.(window); }
    catch { /* An unrelated cross-origin opener has no calendar context. */ }
    if (selection) {
        const back = document.createElement('button');
        back.className = 'btn btn-sm btn-outline-primary';
        back.textContent = t('return');
        back.dataset.return = '';
        back.onclick = () => window.close();
        root.querySelector('header').append(back);
        openSchedule(selection);
    }
}
