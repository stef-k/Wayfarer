import { action, checkbox, facts, interval, node, preview, read, recovery } from './owner.js';
import { renderProgressSharing } from '../Areas/User/Trip/shareProgressToggle.js';

const root = document.querySelector('#journal-switches');

if (root) {
    const id = root.dataset.trip;
    const get = selector => root.querySelector(selector);
    const dialog = get('[data-journal-dialog]');
    const status = get('[data-journal-status]');
    const progress = get('[data-progress]');
    const journal = get('[data-journal]');
    let trip;
    const save = recovery(root, 'switches', async result => {
        if (result.trip === id) await reload();
        const current = result.trip === id ? trip : (await read(`trip/${result.trip}`)).trip;
        return `Current Visit progress ${current.progress ? 'on' : 'off'}, journal photos ${current.journal ? 'on' : 'off'}.`;
    });

    /** Keep the controls on their saved values until an entire reviewed choice commits. */
    async function reload() {
        trip = (await read(`trip/${id}`)).trip;
        progress.checked = trip.progress;
        journal.checked = trip.journal;
        progress.disabled = journal.disabled = !trip.public;
        renderProgressSharing(trip.public && trip.progress);
        if (!trip.public && !status.textContent)
            status.textContent = 'Make the Trip public first. Republishing does not turn these switches back on.';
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
            } catch {
                card.append(node('p', 'Cannot verify this photo. Leave it private.', 'small'));
            }
        });
        card.append(node('h4', item.photo.label, 'h6'), node('p', interval(item.visit), 'small'), open);
        return { card, selection: () => selected.input.checked ? reviewed : null };
    };

    /** Offer the other switch in either direction and display both resulting settings before Save. */
    const propose = (field, enabled) => {
        const base = trip;
        if (!base?.public || dialog.open) return;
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
            finish.disabled = true;
            const proposed = next();
            const tokens = proposed.journal ? (entries ?? []).map(item => item.selection()).filter(Boolean) : [];
            await save(tokens, proposed, tokens.length > 0);
            dialog.close();
            try { await reload(); } catch { status.textContent += ' Current settings unavailable.'; }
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
    document.querySelector('[data-open-journal-switches]')?.addEventListener('click', () => {
        root.scrollIntoView({ block: 'center' });
        progress.focus();
    });
    void reload().then(() => {
        const requested = new URLSearchParams(location.search).get('journalProgress');
        if ((requested === 'on' || requested === 'off') && trip.progress !== (requested === 'on'))
            propose('progress', requested === 'on');
    }).catch(() => { status.textContent = 'Current sharing settings unavailable.'; });
}
