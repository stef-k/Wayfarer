import { mountCalendar } from './controller.js';
import { t } from './presentation.js';

const root = document.querySelector('#schedule');
const opener = document.querySelector('#open-schedule');
const status = root.querySelector('[data-status]');
const panel = root.querySelector('[data-calendar]');
const theme = document.querySelector('#themeToggle');
let request;

/** Use existing owner previews, one listing per visible object and only for the same lifetime. */
const photos = (content, rows) => {
    const lookup = new Map(rows.map(row => [row.key, row]));
    const listings = new Map();
    for (const card of content.querySelectorAll('.sc-agenda [data-object]')) {
        const { target, tripId } = lookup.get(card.dataset.object);
        if (!target.gallery && !target.cover) continue;
        const path = '/trip-photos/' + tripId +
            (!target.gallery || target.gallery.kind === 'trip' ? '' : `/planning/${target.gallery.kind}/${target.id}`);
        const key = target.type + target.id;
        if (!listings.has(key)) listings.set(key, preview(path, target, request.signal));
        listings.get(key).then(url => {
            if (!url || !card.isConnected) return;
            const image = new Image(64, 56);
            image.alt = '';
            image.className = 'sc-photo rounded';
            image.onerror = () => image.remove();
            image.src = url;
            card.lastElementChild.before(image);
        });
    }
};
const preview = async (path, target, signal) => {
    if (!target.gallery) return target.cover;
    try {
        const response = await fetch(path + '/owner', { cache: 'no-store', signal });
        if (!response.ok) return target.cover;
        const gallery = await response.json();
        if (gallery.instance === target.gallery.instance) return gallery.photos.find(photo => photo.url)?.url ?? target.cover;
    } catch { return target.cover; }
};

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

const reader = mountCalendar(root, { navigate, photos });
root.querySelector('[data-theme]').onclick = () => theme.click();
root.querySelector('[data-close]').onclick = () => root.close();
root.addEventListener('error', event => {
    const img = event.target;
    if (!img.hasAttribute('data-marker')) return;
    img.removeAttribute('data-marker');
    img.src = '/icons/wayfarer-map-icons/dist/png/marker/bg-blue/marker.png';
}, true);
root.addEventListener('close', () => {
    request.abort();
    if (!panel.hidden) reader.save();
    panel.hidden = true;
});
opener.onclick = async () => {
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
        panel.hidden = false;
        reader.load(snapshot);
        root.querySelector('[data-query]').focus({ preventScroll: true });
    } catch (error) {
        if (signal.aborted) return;
        panel.hidden = true;
        status.classList.remove('visually-hidden');
        status.textContent = t('failed');
    }
};

// A fresh locale document can paint the action before its module dependencies finish loading.
opener.disabled = false;
