import { root, status, itinerary, trip } from './guide.js';
import { t } from './presentation.js';
import { message } from '../localization/messages.js';

/** Check availability again at activation. Never retain itinerary rows across openings. */
const read = (method = 'GET') => fetch('/Public/Trips/' + trip + '/schedule', { method, cache: 'no-store' });
const button = document.createElement('button');
button.id = 'open-guide';
button.className = 'btn btn-outline-primary btn-sm';
button.title = message('Viewer.Schedule', 'Schedule');
button.setAttribute('aria-label', button.title);
button.setAttribute('aria-haspopup', 'dialog');
button.innerHTML = '<i class="bi bi-calendar3"></i>';
document.querySelector('#btn-expand-readable').after(button);
button.hidden = true;
const available = () => read('HEAD').then(response => { button.hidden = response.status !== 200; }).catch(() => { button.hidden = true; });
available();
window.addEventListener('pageshow', event => { if (event.persisted) available(); });
let generation = 0;
root.addEventListener('close', () => generation++);
button.onclick = async () => {
    const request = ++generation;
    root.showModal();
    status.textContent = t('loading');
    try {
        const response = await read();
        if (!response.ok) throw new Error();
        const rows = await response.json();
        if (generation !== request) return;
        status.textContent = '';
        itinerary(rows);
        root.querySelector('input').focus();
    } catch {
        if (request === generation) status.textContent = t('lost');
    }
};
