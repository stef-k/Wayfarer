import { root, status, content, itinerary, role, search, normalize, trip } from './guide.js';
import { t, marker, monthTitle, endpoint, allocation } from './presentation.js';
import { encodeFeatureText as escape } from '../util/feature-metadata.js';
import { framedDigest, proofHeader } from '../Areas/User/Trip/lifecycleWire.js';

const route = '/api/trips/' + trip + '/editor/guide';
const account = document.querySelector('#viewer-sharing-recovery').dataset.accountId;
const opener = document.querySelector('#review-guide');
const hide = document.querySelector('#hide-guide');
const indicator = document.querySelector('#guide-status');
const token = document.querySelector('#__AjaxAntiForgeryForm input').value;
let generation = 0;
let busy = false;

const request = async (suffix = '', method = 'GET', body, proof) => {
    const headers = { RequestVerificationToken: token, 'Content-Type': 'application/json' };
    if (proof) headers[proofHeader] = proof;
    const response = await fetch(route + suffix, { method, body, headers, cache: 'no-store', redirect: 'error',
        signal: method === 'GET' && proof ? AbortSignal.timeout(5000) : undefined });
    if (!response.ok) throw new Error();
    return response.json();
};

/** Keep each uncertain permit, including the original single-proof format. Never replay a PATCH. */
const key = 'guide-receipt/' + account + '/' + trip;
const attempts = () => [JSON.parse(sessionStorage.getItem(key) || '[]')].flat();
const forget = operationId => {
    const rest = attempts().filter(item => item.operationId !== operationId);
    if (rest.length) sessionStorage.setItem(key, JSON.stringify(rest));
    else sessionStorage.removeItem(key);
};

/** A receipt describes one historical attempt. Only the guide GET describes current sharing. */
const observe = async ({ operationId, proof }) => {
    try {
        const { state } = await request('/operations/' + operationId, 'GET', undefined, proof);
        if (['applied', 'terminalUnapplied', 'retired'].includes(state)) forget(operationId);
        return state;
    } catch {
        return 'unresolved';
    }
};

const commit = async (decision, revision) => {
    if (busy) return;
    busy = true;
    generation++;
    opener.disabled = hide.disabled = true;
    status.textContent = t('loading');
    try {
        const receiptContract = 'trip-region-place-area-receipt-1';
        const body = JSON.stringify({ receiptContract, ...decision });
        const requestDigest = await framedDigest([receiptContract, 'guide-save', 'web', account, trip, 'trip', trip, body]);
        const permit = await request('/operations', 'POST', JSON.stringify({ contract: receiptContract, requestDigest }));
        const { operationId, proof } = permit;
        sessionStorage.setItem(key, JSON.stringify([...attempts(), { operationId, proof, revision }]));
        try {
            const result = await request('', 'PATCH', body, proof);
            if (result.state !== 'applied') throw new Error();
            forget(operationId);
        } catch {
            if (await observe(permit) !== 'applied') throw new Error();
        }
        root.close();
        await refresh(false, true);
    } catch {
        status.textContent = indicator.textContent = t('guideError');
        content.replaceChildren();
    } finally {
        busy = false;
        opener.disabled = hide.disabled = false;
    }
};

/** Compare private scheduling values without copying labels into the public proposal. */
const describe = value => {
    if (!value) return '—';
    const start = value.start || (value.startMonth && monthTitle(value.startMonth + '-01'));
    const end = value.end || (value.endMonth && monthTitle(value.endMonth + '-01'));
    return [t(value.meaning), value.context && t(value.context),
        value.independent && role(value.meaning, true), start, value.clock,
        end && role(value.meaning, false), end, value.until].filter(Boolean).join(' · ');
};
/** Show authored values, including missing bounds, separately from the approved projection. */
const privateTiming = ({ position, current, when, allocationMinutes, label }) => {
    if (!current) return '—';
    const value = point => point.precision === 'month' ? monthTitle(point.local + '-01') : endpoint(point);
    const bound = (part, first) => role(current.meaning, first) + ' · ' +
        (part?.value ? value(part.value) : t(part?.state ?? 'missing'));
    const timing = when.form === 'period'
        ? [bound(when.start, true), bound(when.end, false)]
        : [when.value ? value(when.value) : t(when.form), allocation(allocationMinutes, when.value?.precision === 'dateTime')];
    const warning = ['ambiguous', 'incomplete'].includes(current.context) && t(current.context);
    return ['#' + position, label, t(current.meaning), ...timing, warning].filter(Boolean).join(' · ');
};

const option = (value, label = value) => `<option value="${value}">${t(label)}</option>`;

const comparison = (row, mode) => {
    const { target, current, approved } = row;
    const description = 'guide-' + row.key;
    const card = document.createElement('article');
    card.className = 'bg-body rounded border p-3 my-2';
    card.innerHTML = `<div id="${description}"><div class="d-flex gap-2 align-items-center">${marker(target)}
        <strong>${t(target.type)} · ${escape(target.name)}</strong></div>
        <div>${t('current')} · ${escape(privateTiming(row))}</div>
        <div class="text-primary-emphasis">${t('approved')} · ${describe(approved)}</div></div>
        <div><select class="form-select" aria-label="${escape(target.name)}" aria-describedby="${description}">
        ${approved ? option('retain') : ''}${option('omit', approved ? 'remove' : 'omit')}
        ${current ? option('include') : ''}</select><div></div></div>`;
    const action = card.querySelector('select');
    const times = action.nextElementSibling;
    const clocks = preserve => {
        times.replaceChildren();
        const value = action.value === 'retain' ? approved : action.value === 'include' ? current : null;
        if (!value || mode.value !== 'times') return;
        for (const field of ['clock', 'until']) {
            if (!value[field]) continue;
            const label = document.createElement('label');
            label.innerHTML = `<input type="checkbox" class="form-check-input" name="${field}" aria-describedby="${description}">
                ${t('disclose')} · ${role(value.meaning, field === 'clock')} ${value[field]}`;
            label.firstElementChild.checked = preserve && action.value === 'retain';
            times.append(label);
        }
    };
    clocks(true);
    action.onchange = () => clocks(false);
    const choice = () => action.value === 'omit' ? [] : [{
        key: row.key, update: action.value === 'include',
        clock: !!times.querySelector('[name=clock]:checked'), until: !!times.querySelector('[name=until]:checked')
    }];
    return { card, choice, clocks };
};

/** Preview replaces the comparison so confirmation always refers to frozen choices. */
const render = review => {
    const { snapshot, rows } = review;
    content.innerHTML = `<p><strong>${t(review.mode)}</strong> · ${t('guideHelp')} ${review.unavailable ? t('privateOnly') : ''}</p>
        <div class="d-flex gap-2"><select class="form-select" aria-label="${t('shareGuide')}">
        ${option('days')}${option('times')}</select>
        <button class="btn btn-primary flex-shrink-0">${t('previewGuide')}</button></div>${search()}`;
    const mode = content.querySelector('select');
    mode.value = review.mode === 'times' ? 'times' : 'days';
    const cards = rows.map(row => comparison(row, mode));
    mode.onchange = () => cards.forEach(item => item.clocks(false));
    content.append(...cards.map(item => item.card));
    content.querySelector('input').oninput = event => {
        const query = normalize(event.target.value.trim());
        for (const { card } of cards) card.hidden = !normalize(card.firstElementChild.textContent).includes(query);
    };
    content.querySelector('button').onclick = async () => {
        const version = ++generation;
        const decision = { snapshot, mode: mode.value, choices: cards.flatMap(item => item.choice()) };
        const controls = [...content.childNodes];
        content.replaceChildren();
        status.textContent = t('loading');
        try {
            const result = await request('/preview', 'POST', JSON.stringify(decision));
            if (generation !== version) return;
            status.textContent = '';
            content.innerHTML = `<button class="btn btn-outline-secondary me-2">${t('Back')}</button>
                <button class="btn btn-primary">${t('publish')}</button>`;
            content.firstElementChild.onclick = () => {
                content.replaceChildren(...controls);
                mode.focus();
            };
            content.lastElementChild.onclick = () => commit({ ...decision, preview: result.preview }, review.revision);
            itinerary(result.rows, true);
            content.firstElementChild.focus();
        } catch { if (version === generation) status.textContent = t('guideError'); }
    };
    mode.focus();
};

/** A quiet status on load, never an automatic prompt or a save continuation. */
const refresh = async (open, saved = false) => {
    const version = ++generation;
    if (open) {
        root.showModal();
        status.textContent = t('loading');
    }
    try {
        const outcomes = await Promise.all(attempts().map(observe));
        const uncertain = outcomes.some(state => !['applied', 'terminalUnapplied'].includes(state));
        const feedback = uncertain ? t('guideUnknown') : outcomes.includes('terminalUnapplied')
            ? t('guideRejected') : outcomes.includes('applied') ? t('guideSaved') : '';
        const review = await request(open ? '' : '?statusOnly=true');
        if (version !== generation) return;
        const enabled = review.mode !== 'hidden';
        opener.textContent = t(enabled ? 'review' : 'shareGuide');
        // Even a currently hidden guide can have an outstanding publication permit.
        hide.hidden = !enabled && !attempts().some(item => !item.revision || item.revision === review.revision);
        hide.onclick = () => commit({ snapshot: review.revision, mode: 'hidden', choices: [] }, review.revision);
        const pending = review.pending;
        indicator.textContent = [saved ? t('guideSaved') : '', feedback, pending ? t('pending') : ''].filter(Boolean).join(' · ');
        if (open) {
            status.textContent = feedback;
            render(review);
        }
    } catch {
        if (version === generation) status.textContent = indicator.textContent = t('guideError');
    }
};
root.addEventListener('close', () => { if (!busy) generation++; });
opener.onclick = () => refresh(true);
refresh(location.hash === '#review-guide');
