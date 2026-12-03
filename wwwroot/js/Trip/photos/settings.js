import { button, element } from './http.js';

/** Owner settings are separate from attachment consent. Draft rule matches are never written to the gallery. */
export const photoSettings = (root, request, refresh, opener) => {
    const dialog = root.querySelector('[data-photo-config]');
    const read = (part) => dialog.querySelector(`[data-config-${part}]`);
    let revision;
    let generation = 0;
    let busy = false;

    /** Builds repeatable named roots and directory conventions using native labels and controls. */
    const addRow = (container, fields) => {
        const row = element('div', null, 'd-flex flex-wrap gap-2 mb-2 align-items-end');
        for (const [label, value, hint] of fields) {
            const field = element('label', label, 'small flex-fill');
            const input = element('input', null, 'form-control form-control-sm');
            input.value = value;
            input.placeholder = hint;
            field.append(input);
            row.append(field);
        }
        row.append(button('Remove', () => {
            row.remove();
            generation += 1;
            read('matches').textContent = '';
            read(container === 'roots' ? 'add-root' : 'add-rule').focus();
        }));
        read(container).append(row);
        return row.querySelector('input');
    };

    /** A root is an owner-entered provider path, not a local Wayfarer folder. */
    const addRoot = (root = {}) => addRow('roots', [
        ['Root name', root.name ?? '', 'photos'], ['Provider path', root.path ?? '', '/library/photos']
    ]);

    /** A blank scope is global. Explicit roots are supplied as a list, never a partial path. */
    const addRule = (rule = {}) => addRow('conventions', [
        ['Directory name', rule.segment ?? '', 'post'], ['Root names (optional)', rule.roots?.join(', ') ?? '', 'All roots']
    ]);

    /** Reads the entire rule set, including an explicit empty array after removing the last rule. */
    const draft = () => {
        const values = (part) => Array.from(read(part).children,
            (row) => Array.from(row.querySelectorAll('input'), (input) => input.value));
        return {
            roots: values('roots').map(([name, path]) => ({ name, path })),
            rules: values('conventions').map(([segment, scope]) => ({
                segment, roots: scope ? scope.split(',').map((name) => name.trim()) : null
            }))
        };
    };

    /** Loads only user-authored rules. The saved secret and origin are never echoed. */
    const open = (state) => {
        revision = state.profileRevision;
        generation += 1;
        read('status').textContent = state.connected ? 'Connected. Enter a candidate address and key to verify a replacement.' :
            'No Immich account connected.';
        read('submit').disabled = !state.enabled;
        read('disconnect').disabled = !state.connected;
        read('rules').hidden = !state.connected || !state.enabled;
        read('matches').textContent = '';
        read('roots').replaceChildren();
        read('conventions').replaceChildren();
        state.folderRules.roots.forEach(addRoot);
        state.folderRules.rules.forEach(addRule);
        dialog.showModal();
    };

    /** Keep a newer local draft intact if a pending request completes after an edit or reopen. */
    const update = async (route, payload, failure) => {
        if (busy) return;
        busy = true;
        const submitted = generation;
        read('status').textContent = 'Saving…';
        try {
            await request(`settings/${route}`, { method: 'POST', body: JSON.stringify(payload) });
            if (dialog.open && generation === submitted) dialog.close();
            await refresh();
        } catch {
            if (dialog.open && generation === submitted) read('status').textContent = failure;
        } finally {
            busy = false;
        }
    };

    read('connect').addEventListener('submit', (event) => {
        event.preventDefault();
        const key = read('key').value;
        read('key').value = '';
        void update('connect', { endpoint: read('endpoint').value, key },
            'Could not verify the candidate connection. Any working connection was kept.');
    });
    read('disconnect').addEventListener('click', () => {
        void update('disconnect', {}, 'Could not confirm disconnect. Refresh the gallery to check the saved connection.');
    });
    read('rules').addEventListener('input', () => {
        generation += 1;
        read('matches').textContent = '';
    });
    read('connect').addEventListener('input', () => { generation += 1; });
    read('rules').addEventListener('submit', (event) => {
        event.preventDefault();
        void update('rules', { revision, policy: draft() },
            'Could not save these rules. Check root names, paths, scope and whether the connection or rules changed.');
    });
    read('add-root').addEventListener('click', () => { generation += 1; addRoot().focus(); });
    read('add-rule').addEventListener('click', () => { generation += 1; addRule().focus(); });
    read('preview').addEventListener('click', async () => {
        const checked = generation;
        read('matches').textContent = 'Checking folder matches…';
        try {
            const result = await (await request('rule-preview', { method: 'POST', body: JSON.stringify(draft()) })).json();
            if (!dialog.open || generation !== checked) return;
            const source = result.catalogSample ? 'First catalog page' : 'Attached photos';
            const matches = result.catalogSample ? result.sampleNames : result.positions;
            const summary = matches.length ? `Matches ${matches.join(', ')}.` : 'No matches among checked images.';
            read('matches').textContent = `${source} — ${result.checkedCount} checked. ${summary} Rules not saved.`;
        } catch {
            if (dialog.open && generation === checked) read('matches').textContent = 'Could not check these rules.';
        }
    });
    dialog.addEventListener('close', () => {
        generation += 1;
        read('connect').reset();
        opener.focus();
    });
    return { open };
};
