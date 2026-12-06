import assert from 'node:assert/strict';
import { setImmediate } from 'node:timers/promises';
import test from 'node:test';

/** Mount the Viewer bindings with only the DOM operations used by this sharing journey. */
async function mountViewer(fetch, tripInstance = 'trip-instance', storage = {}) {
    const element = () => ({
        checked: false, textContent: '', children: [], classes: new Set(),
        addEventListener(name, callback) { this[name] = callback; },
        setAttribute(name, value) { this[name] = value; },
        querySelector(selector) { return this.children.find(node => selector.slice(1, -1) in node); },
        append(...nodes) { this.children.push(...nodes); },
        prepend(...nodes) { this.children.unshift(...nodes); },
        replaceChildren(...nodes) { this.children = nodes; },
        contains(node) { return this.children.includes(node); },
        showModal() { this.open = true; },
        close() { this.open = false; },
        get classList() { return { toggle: (name, enabled) => enabled ? this.classes.add(name) : this.classes.delete(name) }; }
    });
    const selectors = ['progress', 'journal', 'journal-current', 'journal-outcome', 'journal-pending',
        'retry-settings', 'receipt', 'journal-dialog'];
    const controls = Object.fromEntries(selectors.map(name => [name, element()]));
    const root = { dataset: { trip: 'trip', owner: 'owner', tripInstance }, querySelector: key => controls[key.slice(6, -1)] };
    const badge = element();
    const copy = element();
    Object.assign(globalThis, {
        fetch, location: { search: '' }, window: { addEventListener() {} },
        localStorage: storage.getItem ? storage : Object.defineProperties(storage, {
            setItem: { value: (key, value) => { storage[key] = value; } },
            getItem: { value: key => storage[key] ?? null },
            removeItem: { value: key => { delete storage[key]; } }
        }),
        document: {
            createElement: element,
            querySelector: selector => selector === '#journal-switches' ? root : null,
            querySelectorAll: () => [badge],
            getElementById: id => id === 'btnCopyProgressLink' ? copy : null
        }
    });
    await import('../../wwwroot/js/VisitPhotos/switches.js?mount=' + crypto.randomUUID());
    await setImmediate();
    return { ...controls, badge, copy };
}

/** Build a projection for the requested Trip unless a test exercises a mismatched reply. */
const state = (revision, progress, journal, id = 'trip', instance = `${id}-instance`) =>
    ({ trip: { id, instance, public: true, activated: true, revision, progress, journal } });

for (const known of [true, false]) {
    test(`only reopening authorizes same-ID Trip sharing after a ${known ? 'lifetime-bearing' : 'legacy'} receipt`, async t => {
        const key = 'wayfarer.visit-photos.1/owner/switches/original';
        const newerKey = 'wayfarer.visit-photos.1/owner/switches/newer';
        const pending = JSON.stringify({ proof: 'pending-proof' });
        const original = state('a-revision', false, false, 'trip', 'a-instance').trip;
        const replacement = state('b-revision', false, false, 'trip', 'b-instance').trip;
        const receipt = { operation: 'original', kind: 'switches', trip: 'trip', state: 'unknown',
            reason: 'receipt-retired', ...(known ? { tripInstance: original.instance } : {}) };
        const calls = [];
        let current = original;
        let unavailable = false;
        const transport = async (url, options) => {
            const route = url.split('/owner/')[1];
            const body = options.body && JSON.parse(options.body);
            const proof = options.headers['X-Wayfarer-Photo-Reference'];
            calls.push({ request: `${options.method} ${route}`, body,
                read: route === 'trip/trip' ? unavailable ? 503 : current : undefined });
            if (route === 'trip/trip') return unavailable ? new Response(null, { status: 503 }) : Response.json({ trip: current });
            if (route === 'receipt') return proof === 'a-proof' ? Response.json(receipt) : new Response(null, { status: 204 });
            if (route === 'prepare') return Response.json({ proof: 'b-proof' });
            assert.equal(route, 'save');
            assert.equal(proof, 'b-proof');
            assert.equal(body.switches.revision, current.revision);
            current = { ...current, progress: body.switches.progress, revision: 'b-saved' };
            return Response.json({ kind: 'switches', state: 'applied', operation: body.operation, progress: true, journal: false, approved: 0 });
        };
        const a = await mountViewer(transport, original.instance);
        localStorage.setItem(key, JSON.stringify({ proof: 'a-proof' }));
        localStorage.setItem(newerKey, pending);
        a.progress.checked = true;
        a.progress.change();
        const aDialog = a['journal-dialog'];
        const summary = aDialog.children.find(node => node.textContent === 'Visit progress on. Journal photos off.');
        assert.ok(summary);

        current = replacement;
        unavailable = true;
        await a.receipt.click();
        assert.match(a['journal-current'].textContent, /Current settings unavailable/);
        unavailable = false;
        await a['retry-settings'].click();
        assert.match(a['journal-current'].textContent, /Reopen the Trip/);
        const history = a['journal-outcome'].textContent;
        assert.match(history, /Original save outcome unknown/);
        assert.ok(history.includes(known ? 'no longer available' : 'cannot be verified'));
        assert.equal(summary.textContent, 'Visit progress on. Journal photos off.');
        await aDialog.children.find(node => node.textContent === 'Save both reviewed settings').click();
        assert.match(summary.textContent, /Reopen the Trip/);
        aDialog.close();
        a.progress.change();
        assert.equal(aDialog.open, false);
        assert.deepEqual([a.progress.disabled, a.journal.disabled], [true, true]);
        assert.equal(localStorage.getItem(key), null);
        assert.equal(localStorage.getItem(newerKey), pending);
        const stale = { visible: original, history, notice: a['journal-current'].textContent, persisted: current, calls: calls.splice(0) };
        assert.deepEqual(stale.calls.map(call => call.request), ['GET trip/trip', 'GET receipt', 'GET trip/trip', 'GET receipt', 'GET trip/trip']);
        assert.deepEqual(current, replacement);

        const b = await mountViewer(transport, replacement.instance, localStorage);
        assert.equal(b.progress.disabled, false);
        assert.equal(localStorage.getItem(newerKey), pending);
        b.progress.checked = true;
        b.progress.change();
        await b['journal-dialog'].children.find(node => node.textContent === 'Save both reviewed settings').click();
        assert.deepEqual(calls.map(call => call.request), ['GET trip/trip', 'POST prepare', 'POST save', 'GET trip/trip']);
        assert.deepEqual(calls[1].body, calls[2].body);
        assert.deepEqual(calls[2].body.switches, { trip: 'trip', revision: replacement.revision, progress: true, journal: false });
        assert.deepEqual(current, { ...replacement, progress: true, revision: 'b-saved' });
        if (process.env.WAYFARER_PHOTO_OVERLAP_TRACE) t.diagnostic(JSON.stringify({ known, stale,
            reopened: { visible: replacement, calls, persisted: current } }));
    });
}

test('a saved sharing receipt survives a failed read without permitting a write until retry returns a newer revision', async () => {
    const requests = [];
    const refresh = Promise.withResolvers();
    let settings = Response.json(state('before', true, true));
    let outcome = 'applied';
    let receipt;
    const view = await mountViewer(async (url, options) => {
        const path = url.split('/owner/')[1];
        const input = options.body && JSON.parse(options.body);
        requests.push({ path, input });
        if (path === 'trip/trip') return settings;
        if (path === 'receipt') return Response.json(receipt);
        if (path === 'prepare') return Response.json({ proof: 'exact-attempt-proof' });
        assert.equal(path, 'save');
        if (outcome === 'unconfirmed') return new Response(null, { status: 503 });
        return Response.json({ ...input.switches, operation: input.operation, state: outcome, kind: 'switches', approved: 0 });
    });
    const { progress, journal, copy, badge, 'journal-dialog': dialog, 'journal-outcome': saved,
        'journal-current': current, 'journal-pending': pending, 'retry-settings': retry } = view;
    /** Drive the visible review rather than fabricating a save result in the switch binding. */
    const proposeOff = () => {
        assert.equal(progress.disabled, false);
        progress.checked = false;
        progress.change();
        return dialog.children.find(child => child.textContent === 'Save both reviewed settings');
    };

    settings = refresh.promise;
    const finish = proposeOff();
    dialog.children[1].children[0].checked = true; // Also turn off Journal Photos.
    const saving = finish.click();
    await setImmediate();
    assert.match(saved.textContent, /Visit progress off, journal photos off/);
    // Keep the last current projection until a fresh read, even when the receipt confirms a different pair.
    assert.deepEqual([progress.checked, journal.checked, badge.textContent, copy.classes.has('d-none')],
        [true, true, 'Visible to public', false]);
    assert.match(current.textContent, /Checking current settings/);
    refresh.resolve(new Response(null, { status: 503 }));
    await saving;
    assert.match(saved.textContent, /Visit progress off, journal photos off/);
    assert.match(current.textContent, /Current settings unavailable/);
    assert.equal(progress.disabled && journal.disabled, true);
    progress.change();
    assert.equal(dialog.open, false);
    assert.deepEqual(requests.map(item => item.path), ['trip/trip', 'prepare', 'save', 'trip/trip']);

    const priorRequests = requests.length;
    settings = Response.json(state('other-tab', true, true));
    retry.click();
    await setImmediate();
    assert.deepEqual(requests.slice(priorRequests).map(item => item.path), ['trip/trip']);
    assert.deepEqual([progress.checked, journal.checked, badge.textContent, copy.classes.has('d-none')],
        [true, true, 'Visible to public', false]);
    assert.equal(current.textContent, '');

    for (outcome of ['refused', 'unconfirmed']) {
        settings = new Response(null, { status: 503 });
        await proposeOff().click();
        assert.equal(requests.findLast(item => item.path === 'save').input.switches.revision, 'other-tab');
        assert.deepEqual([progress.checked, journal.checked, badge.textContent, copy.classes.has('d-none')],
            [true, true, 'Visible to public', false]);
        if (outcome === 'refused') assert.match(saved.textContent, /Original save refused/);
        else assert.match(pending.textContent, /Save unconfirmed/);
        settings = Response.json(state('other-tab', true, true));
        retry.click();
        await setImmediate();
    }

    outcome = 'applied';
    settings = Response.json(state('next-save', false, true));
    await proposeOff().click();
    assert.equal(requests.findLast(item => item.path === 'save').input.switches.revision, 'other-tab');
    assert.match(saved.textContent, /Original save applied. Visit progress off, journal photos on/);
    assert.deepEqual([progress.checked, journal.checked, progress.disabled, journal.disabled], [false, true, false, false]);

    // Retired history is unknown even if the latest current settings are readable.
    const unrelated = Object.keys(localStorage);
    assert.equal(unrelated.length, 1);
    const key = 'wayfarer.visit-photos.1/owner/switches/retired';
    localStorage.setItem(key, JSON.stringify({ proof: 'retired-proof' }));
    receipt = { operation: 'retired', state: 'unknown', reason: 'receipt-retired', kind: 'switches', trip: 'trip', tripInstance: 'trip-instance' };
    settings = new Response(null, { status: 503 });
    await view.receipt.click();
    assert.equal(saved.textContent, 'Original save outcome unknown. Its receipt was retired.');
    assert.equal(current.textContent, 'Current settings unavailable.');
    assert.match(pending.textContent, /Check current state/);
    assert.equal(progress.disabled, true);

    settings = Response.json(state('wrong-trip', false, false, 'another-trip'));
    retry.click();
    await setImmediate();
    assert.equal(progress.disabled, true);
    assert.ok(localStorage.getItem(key));

    settings = Response.json(state('after-retirement', true, false));
    const retryStart = requests.length;
    retry.click();
    await setImmediate();
    assert.deepEqual(requests.slice(retryStart).map(item => item.path), ['trip/trip']);
    assert.equal(localStorage.getItem(key), null);
    assert.deepEqual(Object.keys(localStorage), unrelated);
    assert.match(pending.textContent, /Save unconfirmed/);
    assert.doesNotMatch(pending.textContent, /Check current state/);
    assert.match(saved.textContent, /Original save outcome unknown/);
    assert.doesNotMatch(saved.textContent, /unavailable/);
    assert.deepEqual([progress.checked, journal.checked], [true, false]);
    const editStart = requests.length;
    await proposeOff().click();
    assert.deepEqual(requests.slice(editStart).map(item => item.path), ['prepare', 'save', 'trip/trip']);
    assert.equal(requests[editStart + 1].input.switches.revision, 'after-retirement');
});

/** A reused UUID cannot stand in for the original lifetime, even when the visible Trip can save. */
for (const tripInstance of [undefined, 'original-instance']) {
    test(`retired sharing history with ${tripInstance ? 'a known' : 'no'} Trip lifetime`, async t => {
        const prefix = 'wayfarer.visit-photos.1/owner/switches/';
        const old = prefix + 'old';
        const newer = prefix + 'newer';
        const pending = JSON.stringify({ proof: 'newer-proof' });
        const response = { operation: 'old', kind: 'switches', state: 'unknown', reason: 'receipt-retired', trip: 'a', tripInstance };
        const replacement = state('replacement-revision', false, true, 'a', 'replacement-instance');
        const lateOriginalRead = Promise.withResolvers();
        const calls = [];
        let bRevision;
        let bProgress = false;
        let retrying = false;
        const view = await mountViewer(async (url, options) => {
            const path = url.split('/owner/')[1];
            const proof = options.headers['X-Wayfarer-Photo-Reference'];
            const body = options.body && JSON.parse(options.body);
            calls.push({ request: `${options.method} ${path}`, proof, body });
            if (path === 'trip/trip') return bRevision
                ? Response.json(state(bRevision, bProgress, false)) : new Response(null, { status: 503 });
            if (path === 'trip/a') {
                if (retrying) await lateOriginalRead.promise;
                return Response.json(replacement);
            }
            if (path === 'receipt') return proof === 'old-proof' ? Response.json(response) : new Response(null, { status: 204 });
            if (path === 'prepare') return Response.json({ proof: 'new-save-proof' });
            assert.equal(path, 'save');
            bProgress = body.switches.progress;
            bRevision = 'saved-revision';
            return Response.json({ ...body.switches, operation: body.operation, state: 'applied', kind: 'switches', approved: 0 });
        });
        const { progress, journal, 'journal-dialog': dialog, 'journal-outcome': history,
            'journal-current': current, 'journal-pending': pendingNotice, 'retry-settings': retry } = view;
        localStorage.setItem(old, JSON.stringify({ proof: 'old-proof' }));
        localStorage.setItem(newer, pending);
        await view.receipt.click();
        const afterRecovery = { history: history.textContent, current: current.textContent, disabled: [progress.disabled, journal.disabled] };
        assert.equal(localStorage.getItem(old), null);
        assert.match(pendingNotice.textContent, /Save unconfirmed/);
        assert.equal(localStorage.getItem(newer), pending);

        // An older page could already have stored the marker after an unsuccessful read of A.
        localStorage.setItem(old, JSON.stringify({ proof: 'old-proof', retired: true, trip: 'a', tripInstance }));
        const retryStart = calls.length;
        bRevision = 'fresh-b-revision';
        retrying = true;
        const refreshing = retry.click();
        await setImmediate();
        assert.deepEqual([progress.checked, journal.checked, progress.disabled, journal.disabled], [false, false, false, false]);
        progress.checked = true;
        progress.change();
        const draft = dialog.children.find(child => child.textContent === 'Visit progress on. Journal photos off.');
        assert.ok(draft);
        lateOriginalRead.resolve();
        await refreshing;
        const afterRetry = { history: history.textContent, current: current.textContent, draft: draft.textContent };
        assert.ok(dialog.open && dialog.contains(draft));
        assert.equal(localStorage.getItem(old), null);
        const saveStart = calls.length;
        await dialog.children.find(child => child.textContent === 'Save both reviewed settings').click();
        const deliberate = calls.slice(saveStart);

        if (process.env.WAYFARER_PHOTO_OVERLAP_TRACE) t.diagnostic(JSON.stringify({ receipt: response, replacement,
            afterRecovery, afterRetry, recovery: calls.slice(0, retryStart), retry: calls.slice(retryStart, saveStart), deliberate }));
        const expectedHistory = 'Original save outcome unknown. Its receipt was retired. ' + (tripInstance
            ? 'The original Trip is no longer available.' : 'The original Trip’s current settings cannot be verified.');
        assert.deepEqual(afterRecovery, { history: expectedHistory, current: 'Current settings unavailable.', disabled: [true, true] });
        assert.deepEqual(afterRetry, { history: expectedHistory, current: '', draft: 'Visit progress on. Journal photos off.' });
        assert.deepEqual(calls.slice(0, retryStart).map(call => call.request),
            ['GET trip/trip', 'GET receipt', ...(tripInstance ? ['GET trip/a'] : []), 'GET receipt']);
        assert.deepEqual(calls.slice(retryStart, saveStart).map(call => call.request), tripInstance ? ['GET trip/trip', 'GET trip/a'] : ['GET trip/trip']);
        assert.deepEqual(deliberate.map(call => call.request), ['POST prepare', 'POST save', 'GET trip/trip']);
        assert.deepEqual(deliberate[1].body, deliberate[0].body);
        assert.equal(deliberate[1].proof, 'new-save-proof');
        assert.deepEqual(deliberate[1].body.switches, { trip: 'trip', revision: 'fresh-b-revision', progress: true, journal: false });
        assert.match(history.textContent, /Original save applied/);
        assert.deepEqual([progress.checked, journal.checked, progress.disabled, journal.disabled], [true, false, false, false]);
        assert.equal(localStorage.getItem(newer), pending);
    });
}

/** Hold the receipt so Retry starts the older settings GET and Recover starts the authoritative one. */
async function startSharingOverlap() {
    const calls = [];
    const settings = [];
    const heldReceipt = Promise.withResolvers();
    const retired = { operation: 'old', kind: 'switches', trip: 'trip', tripInstance: 'trip-instance', state: 'unknown', reason: 'receipt-retired' };
    let recoveries = 0;
    let current = Response.json(state('initial', false, false));
    const view = await mountViewer(async (url, options) => {
        const path = url.split('/owner/')[1];
        const body = options.body && JSON.parse(options.body);
        calls.push({ request: options.method + ' ' + path, revision: body?.switches.revision, operation: body?.operation,
            proof: options.headers['X-Wayfarer-Photo-Reference'] });
        if (path === 'trip/trip') {
            if (current) return current;
            const read = Promise.withResolvers();
            settings.push(read);
            return read.promise;
        }
        if (path === 'receipt') return ++recoveries === 1 ? Response.json(retired) : heldReceipt.promise;
        if (path === 'prepare') return Response.json({ proof: 'next-proof' });
        assert.equal(path, 'save');
        return Response.json({ ...body.switches, operation: body.operation, state: 'applied', kind: 'switches', approved: 0 });
    });
    calls.length = 0; // Record only recovery and the next deliberate save, not the initial page read.
    const prefix = 'wayfarer.visit-photos.1/owner/switches/';
    const key = prefix + 'old';
    const newerKey = prefix + 'newer';
    const snapshot = () => ({
        history: view['journal-outcome'].textContent, current: view['journal-current'].textContent,
        pending: view['journal-pending'].textContent, marker: localStorage.getItem(key), newer: localStorage.getItem(newerKey),
        pair: [view.progress.checked, view.journal.checked],
        enabled: [!view.progress.disabled, !view.journal.disabled], retryHidden: view['retry-settings'].hidden
    });

    localStorage.setItem(key, JSON.stringify({ proof: 'old-proof' }));
    current = new Response(null, { status: 503 });
    await view.receipt.click();
    const initialFailure = snapshot();
    assert.deepEqual(JSON.parse(initialFailure.marker), { proof: 'old-proof', retired: true, trip: 'trip', tripInstance: 'trip-instance' });

    current = null;
    const recover = view.receipt.click();
    const retry = view['retry-settings'].click();
    assert.equal(settings.length, 1);
    heldReceipt.resolve(Response.json(retired));
    await setImmediate();
    assert.equal(settings.length, 2);
    const newer = JSON.stringify({ proof: 'newer-proof' });
    localStorage.setItem(newerKey, newer);
    return { view, calls, settings, recover, retry, snapshot, initialFailure, newer,
        project: (revision, progress, journal) => { current = Response.json(state(revision, progress, journal)); } };
}

for (const [order, failed] of [['older first', false], ['authoritative first', false], ['authoritative 503 first', true]]) {
    test('overlapping sharing recovery: ' + order, async t => {
        const overlap = await startSharingOverlap();
        const { view, calls, settings, recover, retry, snapshot, initialFailure, newer, project } = overlap;
        const finishOlder = () => settings[0].resolve(Response.json(state('superseded', true, false)));
        const finishAuthoritative = () => settings[1].resolve(failed ? new Response(null, { status: 503 })
            : Response.json(state('latest', false, true)));
        const olderFirst = order === 'older first';
        (olderFirst ? finishOlder : finishAuthoritative)();
        await (olderFirst ? retry : recover);
        const waiting = snapshot();
        (olderFirst ? finishAuthoritative : finishOlder)();
        await (olderFirst ? recover : retry);
        const settled = snapshot();
        const recovery = calls.slice();
        if (process.env.WAYFARER_PHOTO_OVERLAP_TRACE) t.diagnostic(JSON.stringify({ initialFailure, waiting, settled, recovery }));
        assert.deepEqual(recovery.map(call => call.request), ['GET receipt', 'GET trip/trip', 'GET receipt', 'GET trip/trip', 'GET trip/trip']);
        assert.equal(settled.history, 'Original save outcome unknown. Its receipt was retired.');
        assert.equal(waiting.history, settled.history);
        assert.equal(settled.newer, newer);
        assert.match(settled.pending, /Save unconfirmed/);

        if (failed) {
            assert.deepEqual(settled, waiting);
            assert.equal(settled.current, 'Current settings unavailable.');
            assert.match(settled.pending, /Check current state/);
            assert.equal(settled.marker, initialFailure.marker);
            assert.equal(settled.retryHidden, false);
            assert.deepEqual(settled.pair, [false, false]);
            assert.deepEqual(settled.enabled, [false, false]);
            view.progress.change();
            assert.equal(view['journal-dialog'].open, undefined);
            assert.deepEqual(calls, recovery);
            return;
        }

        if (olderFirst) {
            assert.equal(waiting.current, 'Checking current settings…');
            assert.equal(waiting.marker, initialFailure.marker);
            assert.deepEqual(waiting.enabled, [false, false]);
        } else {
            assert.deepEqual(settled, waiting);
        }
        assert.equal(settled.current, '');
        assert.doesNotMatch(settled.pending, /Check current state|unavailable/);
        assert.equal(settled.marker, null);
        assert.equal(settled.retryHidden, true);
        assert.deepEqual(settled.pair, [false, true]);
        assert.deepEqual(settled.enabled, [true, true]);

        project('saved', true, true);
        view.progress.checked = true;
        view.progress.change();
        await view['journal-dialog'].children.find(child => child.textContent === 'Save both reviewed settings').click();
        const deliberate = calls.slice(recovery.length);
        if (process.env.WAYFARER_PHOTO_OVERLAP_TRACE) t.diagnostic(JSON.stringify({ deliberate, saved: snapshot() }));
        assert.deepEqual(deliberate.map(call => [call.request, call.revision]),
            [['POST prepare', 'latest'], ['POST save', 'latest'], ['GET trip/trip', undefined]]);
        assert.equal(deliberate[1].operation, deliberate[0].operation);
        assert.equal(deliberate[1].proof, 'next-proof');
        assert.equal(snapshot().newer, newer);
    });
}
