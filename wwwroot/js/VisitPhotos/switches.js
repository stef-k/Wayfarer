import { action, checkbox, facts, interval, node, preview, read, recovery, reviewFailure } from './owner.js';
import { renderProgressSharing } from '../Areas/User/Trip/shareProgressToggle.js';

const root = document.querySelector('#journal-switches');

if (root) {
    const { trip: id, tripInstance: pageInstance } = root.dataset;
    const get = selector => root.querySelector(selector);
    const dialog = get('[data-journal-dialog]');
    const status = get('[data-journal-current]');
    const retry = get('[data-retry-settings]');
    const progress = get('[data-progress]');
    const journal = get('[data-journal]');
    let trip;
    let settingsRead;
    let settingsUnavailable = false;
    let reopenRequired = !pageInstance;
    const reopenMessage = 'This page no longer shows the current Trip. Reopen the Trip before changing sharing settings.';
    let recoveryBlocked = false;
    let retrying = false;
    let saving = false;
    // Only an identifiable original lifetime can hold the visible Trip's recovery gate.
    const { save, blocked, retryCurrent } = recovery(root, 'switches', describeCurrent, gated => {
        recoveryBlocked = gated;
        updateAvailability();
    }, attempt => attempt.trip === id && attempt.tripInstance === pageInstance && !!pageInstance);

    /** A matching Trip ID can now belong to a different lifetime. */
    function replaced(result, current) {
        return result.tripInstance && current?.instance && result.tripInstance !== current.instance;
    }

    /** Authorize only the requested Trip's current switch pair and revision. */
    async function readSettings(target) {
        const { trip: current } = await read(`trip/${target}`);
        if (current?.id !== target || !current.revision || !current.instance ||
            typeof current.progress !== 'boolean' || typeof current.journal !== 'boolean')
            throw new Error('Current settings unavailable');
        return current;
    }

    /** The visible read owns its status. An old Trip may be checked, but can never supply the visible revision. */
    async function describeCurrent(result, readVisible = reload) {
        if (result.state === 'unknown' && (!result.trip || !result.tripInstance)) {
            // A legacy proof has no attribution, even if a separate read can check this page.
            if (!result.trip || result.trip === id) await readVisible();
            return { targetUnresolvable: true, text: 'The original Trip’s current settings cannot be verified.' };
        }
        const target = result.trip ?? id;
        const ended = { targetUnresolvable: true, text: 'The original Trip is no longer available.' };
        if (target === id) {
            const current = await readVisible();
            return replaced(result, current) ? ended : { fresh: Boolean(current), text: '' };
        }
        try {
            const original = await readSettings(target);
            if (replaced(result, original)) return ended;
            return { fresh: true, text: `Current settings for the original Trip: Visit progress ${original.progress ? 'on' : 'off'}, journal photos ${original.journal ? 'on' : 'off'}.` };
        } catch (error) {
            return error.status === 404 ? ended : { fresh: false, text: 'Current settings for the original Trip are unavailable.' };
        }
    }

    /** A live revision and a settled recovery gate are both required before editing. */
    function updateAvailability() {
        progress.disabled = journal.disabled = saving || recoveryBlocked || !trip?.public;
        retry.hidden = reopenRequired || !(settingsUnavailable || (recoveryBlocked && trip));
        retry.disabled = retrying;
    }

    /** Project one saved pair to the switches and Visit History controls without granting a write revision. */
    function render(settings) {
        progress.checked = settings.progress;
        journal.checked = settings.journal;
        renderProgressSharing(settings.public && settings.progress);
    }

    /** A later matching read cannot reauthorize this page once its Trip was replaced. */
    function requireReopen() {
        reopenRequired = true;
        trip = null;
        status.textContent = reopenMessage;
        const notice = dialog.querySelector('[data-reopen-notice]');
        if (notice) notice.textContent = reopenMessage;
        updateAvailability();
    }

    /** A latest read can describe history, but only the page's pinned lifetime can supply an edit base. */
    async function reload() {
        trip = null;
        settingsUnavailable = false;
        updateAvailability();
        status.textContent = reopenRequired ? reopenMessage : 'Checking current settings…';
        const pending = settingsRead = readSettings(id);
        try {
            const current = await pending;
            if (settingsRead !== pending) return null;
            if (reopenRequired || current.instance !== pageInstance) {
                requireReopen();
                return current;
            }
            trip = current;
            recoveryBlocked = blocked();
            render(current);
            updateAvailability();
            status.textContent = current.public ? ''
                : 'Make the Trip public first. Republishing does not turn these switches back on.';
            return current;
        } catch {
            if (settingsRead !== pending) return null;
            status.textContent = reopenRequired ? reopenMessage : 'Current settings unavailable.';
            settingsUnavailable = true;
            updateAvailability();
            return null;
        }
    }

    /** Each bulk item starts unselected, and can only be selected after its exact preview and fact review. */
    const bulkEntry = (item, isCurrent) => {
        const card = node('article', '', 'border rounded p-2 mb-2');
        const selected = checkbox('I confirm these exact facts and include this photo');
        let reviewed;
        const open = action('Review photo', async () => {
            if (!isCurrent() || blocked()) return;
            open.disabled = true;
            try {
                const { visit, photo } = item;
                const result = await read('review', { body: JSON.stringify({
                    visit: visit.id, version: visit.version, handle: photo.handle, kind: 'share'
                }) });
                const image = (await preview(result.preview)).image;
                if (!isCurrent()) return;
                reviewed = result.review;
                open.replaceWith(image, facts(result.facts), selected.label);
            } catch (error) {
                if (isCurrent()) card.append(node('p', reviewFailure(error, 'Cannot verify this photo. Leave it private.'), 'small'));
            }
        });
        card.append(node('h4', item.photo.label, 'h6'), node('p', interval(item.visit), 'small'), open);
        return { card, selection: () => selected.input.checked ? reviewed : null };
    };

    /** Offer the other switch in either direction and display both resulting settings before Save. */
    const propose = (field, enabled) => {
        const base = trip;
        if (!base?.public || saving || blocked() || dialog.open) return;
        progress.checked = base.progress;
        journal.checked = base.journal;
        const other = field === 'progress' ? 'journal' : 'progress';
        const label = other === 'progress' ? 'Show Visit Progress' : 'Show Journal Photos';
        const offer = checkbox(`Also turn ${enabled ? 'on' : 'off'} ${label}`);
        const summary = node('p', '', 'fw-semibold');
        const notice = node('p', '', 'mb-0');
        notice.setAttribute('role', 'status');
        notice.setAttribute('data-reopen-notice', '');
        const bulk = node('div');
        const close = action('Cancel', () => dialog.close());
        const next = () => ({ trip: id, revision: base.revision, progress: base.progress, journal: base.journal,
            [field]: enabled, [other]: offer.input.checked ? enabled : base[other] });
        let entries = null;
        let loading = false;
        const isCurrent = () => dialog.open && dialog.contains(summary);
        const finish = action('Save both reviewed settings', async () => {
            if (!isCurrent() || saving) return;
            if (reopenRequired) {
                summary.textContent = reopenMessage;
                return;
            }
            if (blocked()) return;
            if (!trip?.public || trip.revision !== base.revision) {
                summary.textContent = 'Current settings changed or are unavailable. Cancel and reopen this review.';
                return;
            }
            finish.disabled = true;
            saving = true;
            updateAvailability();
            const proposed = next();
            const tokens = proposed.journal ? (entries ?? []).map(item => item.selection()).filter(Boolean) : [];
            await save(tokens, proposed, tokens.length > 0);
            saving = false;
            if (isCurrent()) dialog.close();
            await reload();
        }, 'primary');

        const update = async () => {
            if (!isCurrent()) return;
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
                if (!isCurrent()) return;
                if (result.trip.id === id && result.trip.instance && result.trip.instance !== pageInstance) requireReopen();
                if (reopenRequired || result.trip.id !== id || result.trip.instance !== pageInstance ||
                    result.trip.revision !== base.revision) throw new Error('Trip sharing changed');
                const resultEntries = (result.bulk ?? []).map(item => bulkEntry(item, isCurrent));
                entries = resultEntries;
                bulk.replaceChildren(node('h3', 'First activation photo review', 'h6'),
                    node('p', 'Review and select only the exact photos you want included. Leave uncertain photos unselected. You can enable an empty gallery. Later additions are always private.'),
                    ...resultEntries.map(item => item.card));
            } catch {
                if (isCurrent()) bulk.replaceChildren(node('p', reopenRequired ? reopenMessage :
                    'Could not load a current review. Cancel and reopen these settings.'));
            }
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
        dialog.append(summary, notice, bulk, finish, close);
        dialog.showModal();
        void update();
    };

    progress.addEventListener('change', () => propose('progress', progress.checked));
    journal.addEventListener('change', () => propose('journal', journal.checked));
    // Reuse the visible Trip GET when it is also the exact target of a retired proof.
    retry.addEventListener('click', async () => {
        if (retrying) return;
        retrying = true;
        const visible = reload();
        try {
            await retryCurrent(result => describeCurrent(result, () => visible));
            await visible;
        } finally {
            retrying = false;
            updateAvailability();
        }
    });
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
