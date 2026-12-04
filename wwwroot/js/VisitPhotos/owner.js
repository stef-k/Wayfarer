// Private requests put proof and media grants in headers. Protected choices are never retried automatically.
export const request = async (path, { body, reference } = {}) => {
    const headers = {};
    if (reference) headers['X-Wayfarer-Photo-Reference'] = reference;
    if (body !== undefined) {
        headers['Content-Type'] = 'application/json';
        headers.RequestVerificationToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    }
    const response = await fetch(`/visit-photos/owner/${path}`, {
        method: body === undefined ? 'GET' : 'POST',
        credentials: 'same-origin', cache: 'no-store', headers, body
    });
    if (path === 'review' && response.status === 409 && (await response.json().catch(() => null))?.reason === 'preview-changed')
        throw new Error('preview-changed');
    if (!response.ok) throw new Error(`Request not accepted (${response.status})`);
    return response;
};

/** An existing inclusion cannot approve new bytes; manual selection starts a private replacement. */
export const reviewFailure = (error, fallback) => error?.message === 'preview-changed'
    ? 'The saved preview has changed. Open the Visit editor and choose the photo again from All photos or Albums to replace it privately.'
    : fallback;

/** Reads only JSON, treating a missing receipt as unconfirmed rather than inferring an outcome. */
export const read = async (path, options) => {
    const response = await request(path, options);
    return response.status === 204 ? null : response.json();
};

/** Creates text-only DOM from provider or application data. */
export const node = (tag, text = '', className = '') => {
    const element = document.createElement(tag);
    if (text) element.textContent = text;
    if (className) element.className = className;
    return element;
};

/** Uses one visual button pattern for the small owner panels, never default form submission. */
export const action = (label, run, variant = 'outline-secondary') => {
    const button = node('button', label, `btn btn-sm btn-${variant} me-1 mb-1`);
    button.type = 'button';
    button.addEventListener('click', run);
    return button;
};

/** Shows exact saved UTC intervals, including for open Visits with a last observation. */
export const interval = visit => `${visit.name} · ${visit.arrived} UTC → ${visit.ended ?? visit.lastSeen} UTC${visit.ended ? '' : ' (last observed)'}`;

/** The exact indexed preview and values are necessary before either bulk or individual consent. */
export const facts = item => node('p', `Immich-indexed point ${item.latitude}, ${item.longitude}. Indexed time ${item.instant} (zone ${item.zone}). The time may come from file dates. Confirm only if you know where and when this photo was taken and both values match. The image itself can reveal a place or time.`, 'small mb-2');

/** Loads a generated preview without putting a private grant in a link, history or referrer. */
export const preview = async handle => {
    const result = await request('preview', { reference: handle });
    const url = URL.createObjectURL(await result.blob());
    const image = node('img', '', 'd-block rounded border mb-2 img-fluid');
    image.alt = 'Reviewed photo preview';
    image.style.maxHeight = '12rem';
    image.src = url;
    try { await image.decode(); } finally { URL.revokeObjectURL(url); }
    return { image, selection: result.headers.get('X-Wayfarer-Photo-Selection') };
};

/** Adds an explicit, unchecked choice using a fully associated label. */
export const checkbox = (text, checked = false) => {
    const label = node('label', text, 'form-check mb-2');
    const input = node('input', '', 'form-check-input');
    input.type = 'checkbox';
    input.checked = checked;
    label.prepend(input, ' ');
    return { label, input };
};

/** Keeps exact attempts isolated across tabs. The outcome can have its own element apart from read status. */
export const recovery = (root, kind, describeCurrent, status = root.querySelector('[data-journal-status]')) => {
    const prefix = `wayfarer.visit-photos.1/${root.dataset.owner}/${kind}/`;
    const recover = root.querySelector('[data-receipt]');
    const keys = () => Object.keys(localStorage).filter(key => key.startsWith(prefix));
    const sync = () => { recover.hidden = keys().length === 0; };
    let dispatching = false;
    const describe = result => result.state === 'applied'
        ? result.kind === 'switches'
            ? `Original save applied. Visit progress ${result.progress ? 'on' : 'off'}, journal photos ${result.journal ? 'on' : 'off'}. ${result.approved} new approvals.`
            : `Original ${result.kind} saved at ${result.destination ? interval(result.destination) : `Visit ${result.visit}`}.`
        : `Original save refused (${result.reason}). Review the current state again.`;

    recover.addEventListener('click', async () => {
        recover.disabled = true;
        const outcomes = [];
        try {
            for (const key of keys()) {
                const { proof } = JSON.parse(localStorage.getItem(key) ?? '{}');
                const result = proof ? await read('receipt', { reference: proof }) : null;
                if (!result) { outcomes.push('Save unconfirmed. No matching receipt yet.'); continue; }
                let current;
                try { current = await describeCurrent(result); } catch { current = 'Current state unavailable.'; }
                outcomes.push(`${describe(result)} ${current}`);
                localStorage.removeItem(key);
            }
            status.textContent = outcomes.join(' ');
        } catch { status.textContent = 'Save unconfirmed. Could not read the matching receipt.'; }
        finally { recover.disabled = false; sync(); }
    });
    sync();
    if (!recover.hidden) status.textContent = 'Save unconfirmed. Recover the previous attempt without resending it.';
    window.addEventListener('storage', sync);

    // Keep the proof before sending, never reconstruct a result from the live placement.
    return async (reviews, switches = null, include = false) => {
        if (dispatching) return null;
        dispatching = true;
        const operation = crypto.randomUUID();
        const raw = JSON.stringify({ operation, reviews, switches, confirmIndexed: include, include });
        const key = prefix + operation;
        try {
            const { proof } = await read('prepare', { body: raw });
            localStorage.setItem(key, JSON.stringify({ proof }));
            const result = await read('save', { body: raw, reference: proof });
            if (result?.operation !== operation) throw new Error('Unconfirmed attempt');
            localStorage.removeItem(key);
            status.textContent = describe(result);
            return result;
        } catch {
            status.textContent = localStorage.getItem(key)
                ? 'Save unconfirmed. Recover the matching receipt before making another choice.'
                : 'Could not start this save. Review the current state again.';
            return null;
        } finally { dispatching = false; sync(); }
    };
};
