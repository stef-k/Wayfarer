import { action, checkbox, facts, interval, node, preview, read, recovery, reviewFailure } from './owner.js';
import { renderProgressSharing } from '../Areas/User/Trip/shareProgressToggle.js';

const root = document.querySelector('#journal-switches');

if (root) {
    const id = root.dataset.trip;
    const get = selector => root.querySelector(selector);
    const dialog = get('[data-journal-dialog]');
    const status = get('[data-journal-current]');
    const retry = get('[data-retry-settings]');
    const progress = get('[data-progress]');
    const journal = get('[data-journal]');
    let trip;
    let settingsRead;
    let saving = false;
    const save = recovery(root, 'switches', async result => {
        if (result.trip === id) {
            await reload();
            return '';
        }
        const { trip: current } = await read(`trip/${result.trip}`);
        return `Current Visit progress ${current.progress ? 'on' : 'off'}, journal photos ${current.journal ? 'on' : 'off'}.`;
    }, get('[data-journal-outcome]'));

    /** Project one saved pair to the switches and Visit History controls without granting a write revision. */
    function render(settings) {
        progress.checked = settings.progress;
        journal.checked = settings.journal;
        renderProgressSharing(settings.public && settings.progress);
    }

    /** Only a successful current read grants another edit, even when the last save has an applied receipt. */
    async function reload() {
        trip = null;
        progress.disabled = journal.disabled = true;
        retry.hidden = true;
        status.textContent = 'Checking current settings…';
        const pending = settingsRead = read(`trip/${id}`);
        try {
            const { trip: current } = await pending;
            if (settingsRead !== pending) return null;
            trip = current;
            render(current);
            progress.disabled = journal.disabled = saving || !current.public;
            status.textContent = current.public ? ''
                : 'Make the Trip public first. Republishing does not turn these switches back on.';
            return current;
        } catch {
            if (settingsRead !== pending) return null;
            status.textContent = 'Current settings unavailable.';
            retry.hidden = false;
            return null;
        }
    }

    /** Each bulk item starts unselected, and can only be selected after its exact preview and fact review. */
    const bulkEntry = item => {
        const card = node('article', '', 'border rounded p-2 mb-2');
        const selected = checkbox('I confirm these exact facts and include this photo');
        let reviewed;
        const open = action('Review photo', async () => {
            open.disabled = true;
            try {
                const { visit, photo } = item;
                const result = await read('review', { body: JSON.stringify({
                    visit: visit.id, version: visit.version, handle: photo.handle, kind: 'share'
                }) });
                const image = (await preview(result.preview)).image;
                reviewed = result.review;
                open.replaceWith(image, facts(result.facts), selected.label);
            } catch (error) {
                card.append(node('p', reviewFailure(error, 'Cannot verify this photo. Leave it private.'), 'small'));
            }
        });
        card.append(node('h4', item.photo.label, 'h6'), node('p', interval(item.visit), 'small'), open);
        return { card, selection: () => selected.input.checked ? reviewed : null };
    };

    /** Offer the other switch in either direction and display both resulting settings before Save. */
    const propose = (field, enabled) => {
        const base = trip;
        if (!base?.public || saving || dialog.open) return;
        progress.checked = base.progress;
        journal.checked = base.journal;
        const other = field === 'progress' ? 'journal' : 'progress';
        const label = other === 'progress' ? 'Show Visit Progress' : 'Show Journal Photos';
        const offer = checkbox(`Also turn ${enabled ? 'on' : 'off'} ${label}`);
        const summary = node('p', '', 'fw-semibold');
        const bulk = node('div');
        const close = action('Cancel', () => dialog.close());
        const next = () => ({ trip: id, revision: base.revision, progress: base.progress, journal: base.journal,
            [field]: enabled, [other]: offer.input.checked ? enabled : base[other] });
        let entries = null;
        let loading = false;
        const finish = action('Save both reviewed settings', async () => {
            if (saving || trip !== base) return;
            finish.disabled = true;
            saving = true;
            progress.disabled = journal.disabled = true;
            const proposed = next();
            const tokens = proposed.journal ? (entries ?? []).map(item => item.selection()).filter(Boolean) : [];
            const result = await save(tokens, proposed, tokens.length > 0);
            // The matching applied switch receipt confirms the Trip was public when both values committed.
            if (result?.state === 'applied' && result.kind === 'switches' && result.trip === id)
                render({ public: true, progress: result.progress, journal: result.journal });
            saving = false;
            dialog.close();
            await reload();
        }, 'primary');

        const update = async () => {
            const proposed = next();
            summary.textContent = `Visit progress ${proposed.progress ? 'on' : 'off'}. Journal photos ${proposed.journal ? 'on' : 'off'}.`;
            const first = proposed.journal && !base.activated;
            bulk.hidden = !first;
            finish.disabled = first && entries === null;
            if (!first || entries !== null || loading) return;
            loading = true;
            bulk.replaceChildren(node('p', 'Loading private additions for first activation…'));
            try {
                const result = await read(`trip/${id}?bulk=true`);
                if (result.trip.revision !== base.revision) throw new Error('Trip sharing changed');
                const resultEntries = (result.bulk ?? []).map(bulkEntry);
                entries = resultEntries;
                bulk.replaceChildren(node('h3', 'First activation photo review', 'h6'),
                    node('p', 'Review and select only the exact photos you want included. Leave uncertain photos unselected. You can enable an empty gallery. Later additions are always private.'),
                    ...resultEntries.map(item => item.card));
            } catch { bulk.replaceChildren(node('p', 'Could not load a current review. Cancel and reopen these settings.')); }
            finally {
                loading = false;
                finish.disabled = next().journal && !base.activated && entries === null;
            }
        };

        dialog.replaceChildren(node('h2', 'Review Trip sharing', 'h5'));
        if (base[other] !== enabled) {
            dialog.append(offer.label, node('p', 'Leave the offer unchecked to change only the requested switch.', 'small'));
            offer.input.addEventListener('change', () => void update());
        }
        dialog.append(summary, bulk, finish, close);
        dialog.showModal();
        void update();
    };

    progress.addEventListener('change', () => propose('progress', progress.checked));
    journal.addEventListener('change', () => propose('journal', journal.checked));
    retry.addEventListener('click', () => void reload());
    document.querySelector('[data-open-journal-switches]')?.addEventListener('click', () => {
        root.scrollIntoView({ block: 'center' });
        progress.focus();
    });
    void reload().then(current => {
        const requested = new URLSearchParams(location.search).get('journalProgress');
        if (current && (requested === 'on' || requested === 'off') && current.progress !== (requested === 'on'))
            propose('progress', requested === 'on');
    });
}
