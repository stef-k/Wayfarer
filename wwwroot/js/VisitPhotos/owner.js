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

/** Formats only what the original response established, separate from the current-state read. */
const describeOutcome = result => {
    if (result.state === 'unknown') return 'Original save outcome unknown. Its receipt was retired.';
    if (result.state === 'refused') return `Original save refused (${result.reason}). Review the current state again.`;
    return result.kind === 'switches'
        ? `Original save applied. Visit progress ${result.progress ? 'on' : 'off'}, journal photos ${result.journal ? 'on' : 'off'}. ${result.approved} new approvals.`
        : `Original ${result.kind} saved at ${result.destination ? interval(result.destination) : `Visit ${result.visit}`}.`;
};

/** Keeps exact attempts isolated across tabs and separates pending, historical and live state. */
export const recovery = (root, kind, describeCurrent) => {
    const prefix = `wayfarer.visit-photos.1/${root.dataset.owner}/${kind}/`;
    const recover = root.querySelector('[data-receipt]');
    const status = root.querySelector('[data-journal-outcome]');
    const pending = root.querySelector('[data-journal-pending]');
    const keys = () => Object.keys(localStorage).filter(key => key.startsWith(prefix));
    /** A damaged entry cannot settle a different operation or prevent checking valid proofs. */
    const retained = key => {
        try { return JSON.parse(localStorage.getItem(key) ?? 'null'); }
        catch { return null; }
    };
    const needsCurrent = () => keys().some(key => retained(key)?.retired);
    const sync = () => {
        const remaining = keys();
        recover.hidden = remaining.length === 0;
        const unconfirmed = remaining.some(key => !retained(key)?.retired);
        pending.textContent = [
            unconfirmed && 'Save unconfirmed. Recover the previous attempt without resending it.',
            needsCurrent() && 'Check current state before making another photo edit.'
        ].filter(Boolean).join(' ');
    };
    let dispatching = false;
    let noticeVersion = 0;

    /** A terminal reply owns only its exact retained proof, even across a slow current read. */
    const settle = async (result, key, proof, recovered) => {
        const retired = result?.state === 'unknown' && result.reason === 'receipt-retired';
        const matches = () => retained(key)?.proof === proof;
        if (!matches() || result?.operation !== key.slice(prefix.length) ||
            (!retired && !['applied', 'refused'].includes(result?.state))) return null;
        if (retired) {
            localStorage.setItem(key, JSON.stringify({ proof, retired: true }));
            sync();
        }
        let current;
        if (recovered || retired) {
            try { current = await describeCurrent(result); }
            catch { current = { text: 'Current state unavailable.', fresh: false }; }
        }
        if (!matches()) return null;
        if (!retired || current.fresh) localStorage.removeItem(key);
        return [describeOutcome(result), current?.text].filter(Boolean).join(' ');
    };

    recover.addEventListener('click', async () => {
        recover.disabled = true;
        const version = ++noticeVersion;
        const outcomes = [];
        try {
            for (const key of keys()) {
                const proof = retained(key)?.proof;
                if (!proof) continue;
                const result = await read('receipt', { reference: proof });
                const outcome = await settle(result, key, proof, true);
                if (outcome) outcomes.push(outcome);
            }
        } catch { outcomes.push('Could not read the matching receipt.'); }
        finally {
            if (version === noticeVersion) status.textContent = outcomes.join(' ');
            recover.disabled = false;
            sync();
        }
    });
    sync();
    window.addEventListener('storage', sync);

    // Keep the proof before sending, never reconstruct a result from the live placement.
    return async (reviews, switches = null, include = false) => {
        if (dispatching || needsCurrent()) return null;
        dispatching = true;
        const version = ++noticeVersion;
        const operation = crypto.randomUUID();
        const raw = JSON.stringify({ operation, reviews, switches, confirmIndexed: include, include });
        const key = prefix + operation;
        try {
            const { proof } = await read('prepare', { body: raw });
            if (!proof) throw new Error('Missing proof');
            if (needsCurrent()) return null;
            localStorage.setItem(key, JSON.stringify({ proof }));
            const result = await read('save', { body: raw, reference: proof });
            const outcome = await settle(result, key, proof, false);
            if (outcome && version === noticeVersion) status.textContent = outcome;
            return outcome ? result : null;
        } catch {
            if (version === noticeVersion && !localStorage.getItem(key))
                status.textContent = 'Could not start this save. Review the current state again.';
            return null;
        } finally { dispatching = false; sync(); }
    };
};
