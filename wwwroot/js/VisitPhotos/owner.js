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
    if (!response.ok) throw Object.assign(new Error(`Request not accepted (${response.status})`), { status: response.status });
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
export const recovery = (root, kind, describeCurrent, onGate = () => {}, inScope = () => true) => {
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
    /** A retired proof still needs its own read, but cannot gate a different Trip lifetime. */
    const blocked = () => keys().some(key => {
        const attempt = retained(key);
        return attempt?.retired && inScope(attempt);
    });
    const sync = (warning = '') => {
        const remaining = keys();
        recover.hidden = remaining.length === 0;
        const unconfirmed = remaining.some(key => !retained(key)?.retired);
        const gated = blocked();
        pending.textContent = [
            unconfirmed && 'Save unconfirmed. Recover the previous attempt without resending it.',
            gated && 'Check current state before making another photo edit.',
            warning
        ].filter(Boolean).join(' ');
        onGate(gated);
    };
    let dispatching = false;
    let noticeVersion = 0;
    let displayedVersion = 0;

    /** Only a displayed outcome supersedes earlier history. A newer pending save does not. */
    const history = () => {
        const version = ++noticeVersion;
        const lines = new Map();
        return (key, text) => {
            if (version < displayedVersion) return;
            displayedVersion = version;
            lines.set(key, text);
            status.textContent = Array.from(lines.values()).join(' ');
        };
    };

    /** Keep the historical notice even when the independent current read fails. */
    const describe = async (reader, result) => {
        try { return await reader(result); }
        catch { return { text: 'Current state unavailable.', fresh: false }; }
    };

    /** A terminal reply owns only its exact retained proof, even across a slow current read. */
    const settle = async (result, key, proof, recovered, show) => {
        const retired = result?.state === 'unknown' && result.reason === 'receipt-retired';
        const matches = () => retained(key)?.proof === proof;
        if (!matches() || result?.operation !== key.slice(prefix.length) ||
            (result.kind && (result.kind === 'switches') !== (kind === 'switches')) ||
            (!retired && !['applied', 'refused'].includes(result.state))) return false;
        if (retired) {
            const trip = kind === 'switches' ? result.trip ?? root.dataset.trip : undefined;
            localStorage.setItem(key, JSON.stringify({ proof, retired: true, trip, tripInstance: result.tripInstance }));
            sync();
        }
        const original = describeOutcome(result);
        show(key, original);
        let current;
        if (recovered || retired) current = await describe(describeCurrent, result);
        if (!matches()) return false;
        if (!retired || current.fresh || current.targetUnresolvable) localStorage.removeItem(key);
        show(key, [original, current?.text].filter(Boolean).join(' '));
        return true;
    };

    /** A settings-only retry settles an exact retired proof after a fresh read or when its target cannot be resolved. */
    const retryCurrent = async reader => {
        const show = history();
        const attempts = keys().map(key => ({ key, value: localStorage.getItem(key), attempt: retained(key) }))
            .filter(({ attempt }) => attempt?.retired && attempt.trip);
        const reads = new Map();
        await Promise.all(attempts.map(async ({ key, value, attempt }) => {
            const { trip, tripInstance } = attempt;
            const target = `${trip}/${tripInstance ?? ''}`;
            const result = { trip, tripInstance, state: 'unknown' };
            if (!reads.has(target)) reads.set(target, describe(reader, result));
            const current = await reads.get(target);
            if (localStorage.getItem(key) !== value) return;
            if (current.fresh || current.targetUnresolvable) localStorage.removeItem(key);
            show(key, [describeOutcome(result), current.text].filter(Boolean).join(' '));
        }));
        sync();
    };

    /** Check retained receipts without replaying a write or clearing history on an empty response. */
    recover.addEventListener('click', async () => {
        if (recover.disabled) return;
        recover.disabled = true;
        const show = history();
        let warning = '';
        try {
            for (const key of keys()) {
                const proof = retained(key)?.proof;
                if (!proof) continue;
                try { await settle(await read('receipt', { reference: proof }), key, proof, true, show); }
                catch { if (retained(key)?.proof === proof) warning = 'Could not read the matching receipt.'; }
            }
        } finally {
            recover.disabled = false;
            sync(warning);
        }
    });
    sync();
    window.addEventListener('storage', () => sync());

    /** Keep the proof before dispatch and never reconstruct an outcome from live state. */
    const save = async (reviews, switches = null, include = false) => {
        if (dispatching || blocked()) return null;
        dispatching = true;
        const show = history();
        const operation = crypto.randomUUID();
        const raw = JSON.stringify({ operation, reviews, switches, confirmIndexed: include, include });
        const key = prefix + operation;
        let warning = '';
        try {
            const { proof } = await read('prepare', { body: raw });
            if (!proof) throw new Error('Missing proof');
            if (blocked()) return null;
            localStorage.setItem(key, JSON.stringify({ proof }));
            const result = await read('save', { body: raw, reference: proof });
            return await settle(result, key, proof, false, show) ? result : null;
        } catch {
            if (!localStorage.getItem(key)) warning = 'Could not start this save. Review the current state again.';
            return null;
        } finally { dispatching = false; sync(warning); }
    };
    return { save, blocked, retryCurrent };
};
