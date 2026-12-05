import assert from 'node:assert/strict';
import { setImmediate } from 'node:timers/promises';
import test from 'node:test';

/** Mount the Viewer bindings with only the DOM operations used by this sharing journey. */
async function mountViewer(fetch) {
    const element = () => ({
        checked: false, textContent: '', children: [], classes: new Set(),
        addEventListener(name, callback) { this[name] = callback; },
        append(...nodes) { this.children.push(...nodes); },
        prepend(...nodes) { this.children.unshift(...nodes); },
        replaceChildren(...nodes) { this.children = nodes; },
        showModal() { this.open = true; },
        close() { this.open = false; },
        get classList() { return { toggle: (name, enabled) => enabled ? this.classes.add(name) : this.classes.delete(name) }; }
    });
    const selectors = ['progress', 'journal', 'journal-current', 'journal-outcome', 'journal-pending',
        'retry-settings', 'receipt', 'journal-dialog'];
    const controls = Object.fromEntries(selectors.map(name => [name, element()]));
    const root = { dataset: { trip: 'trip', owner: 'owner' }, querySelector: key => controls[key.slice(6, -1)] };
    const badge = element();
    const copy = element();
    const storage = {};
    Object.assign(globalThis, {
        fetch, location: { search: '' }, window: { addEventListener() {} },
        localStorage: Object.defineProperties(storage, {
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
    await import('../../wwwroot/js/VisitPhotos/switches.js');
    await setImmediate();
    return { ...controls, badge, copy };
}

test('a saved sharing receipt survives a failed read without permitting a write until retry returns a newer revision', async () => {
    const state = (revision, progress, journal) => ({ trip: { public: true, activated: true, revision, progress, journal } });
    const requests = [];
    const refresh = Promise.withResolvers();
    let settings = Response.json(state('before', true, true));
    let outcome = 'applied';
    const view = await mountViewer(async (url, options) => {
        const path = url.split('/owner/')[1];
        const input = options.body && JSON.parse(options.body);
        requests.push({ path, input });
        if (path === 'trip/trip') return settings;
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
});
