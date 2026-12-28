import { guardRecovery } from './recoveryAccess.js';
import { affectedSelection } from './lifecycleCustody.js';
import { message as tr } from '../../../localization/messages.js';
import { acknowledgeRetiredClone, listLifecycle, requireLifecycleRetry, settleLifecycle } from './lifecycleCustody.js';
import { confirmTripInstance, lifecycleEffects, lifecycleMessage, lookupLifecycle, requireResultTrip, sendRetainedLifecycle, terminalLifecycle } from './lifecycleClient.js';
import { contract, isLifecycleId } from './lifecycleWire.js';

/** Retains the import lookup in the original tab and the same account partition. */
export const importHoldKey = account => `wayfarer:native-import-pending:${account}`;
export const readImportHold = raw => {
    try {
        const attempt = JSON.parse(raw);
        return attempt?.version === 1 && attempt.permit?.contract === contract && attempt.permit.kind === 'kml-import' && isLifecycleId(attempt.permit.operationId) ? attempt : null;
    } catch { return null; }
};

/** Identifies the authenticated surface without retaining its current antiforgery token. */
export function browserLifecycleScope() {
    const root = document.getElementById('browser-antiforgery');
    const account = root?.dataset.subjectId;
    return { account, token: root?.querySelector('input')?.value,
        current: () => !!account && root.isConnected && root.dataset.subjectId === account };
}

const labels = {
    'trip-create': ['Editor.TripsNewTrip', 'New Trip'], 'trip-delete': ['Editor.TripsDeleteTrip', 'Delete Trip'],
    clone: ['Shell.LifecycleClone', 'Clone Trip'], version: ['Editor.LifecycleVersion', 'Create version'],
    'compose-start': ['Editor.LifecycleStart', 'Start comparison'], 'compose-apply': ['Editor.LifecycleApply', 'Apply comparison choices'],
    'compose-finish': ['Editor.CompositionFinishComparison', 'Finish comparison'],
    copy: ['Editor.CompositionCopyToExistingTrip', 'Copy to existing Trip'], 'kml-import': ['Editor.LifecycleImport', 'Import KML']
};

/** Creates a native action whose pending state belongs to this recovery row. */
function button(label, act) {
    const control = document.createElement('button');
    control.type = 'button'; control.className = 'btn btn-outline-secondary btn-sm me-2';
    control.textContent = label;
    control.addEventListener('click', async () => {
        control.disabled = true;
        try { await act(); } finally { control.disabled = false; }
    });
    return control;
}

/** Reports the exact saved identity and gates the optional Editor link on a fresh owner read. */
async function showOutcome(status, actions, attempt, evidence, current) {
    const result = evidence.result;
    if (!result) {
        if (attempt.permit.kind === 'clone' && evidence.state === 'retired' && !attempt.evidence) {
            showRetiredClone(status, actions, attempt, current);
            return;
        }
        if (attempt.evidence?.state === 'retired' && attempt.permit.kind === 'clone') return;
        if (evidence.state === 'retired' && ['copy', 'compose-apply'].includes(attempt.permit.kind)) {
            status.textContent = tr('Editor.RetiredSelection', 'An earlier copy may already exist. Review the destination before saving again.');
            return;
        }
        const refused = evidence.state === 'terminalUnapplied';
        const attribution = attempt.permit.kind === 'clone' && evidence.code === 'clone-attribution-invalid';
        status.textContent = lifecycleMessage({ code: refused ? (attribution ? evidence.code : 'refused') : 'unknown' });
        return;
    }
    status.textContent = result.compositionId
        ? tr('Editor.LifecycleRecoveredComparison', 'Recovered result for Trip {0} and comparison {1}.', result.tripId, result.compositionId)
        : tr('Editor.LifecycleRecovered', 'Recovered result for Trip {0}.', result.tripId);
    if (result.outcome !== 'deleted') {
        const authorized = await confirmTripInstance(result.tripId).catch(() => null);
        if (authorized && current()) {
            const link = document.createElement('a');
            link.href = `/User/Trip/Edit/${result.tripId}`;
            link.textContent = tr('Editor.EditTrip', 'Edit Trip');
            actions.append(link);
        }
    }
    if (result.effects || evidence.manifest || result.cascades || result.purged) {
        actions.append(button(tr('Editor.LifecycleEffects', 'View saved effects'), async () => {
            try {
                const effects = await lifecycleEffects(attempt.permit, evidence);
                if (!current()) return;
                const detail = document.createElement('pre');
                detail.className = 'text-wrap text-break';
                detail.textContent = JSON.stringify(result.cascades ?? result.purged ?? effects, null, 2);
                actions.querySelector('pre')?.remove();
                actions.append(detail);
            } catch { status.textContent = tr('Editor.LifecycleEffectsPending', 'The saved effect detail could not be verified.'); }
        }));
    }
}

/** Retirement rules out delivery, but only the owner can accept the risk of a second copy. */
function showRetiredClone(status, actions, attempt, current) {
    status.textContent = tr('Shell.CloneRetired', 'This attempt can no longer run. A private copy might already exist. Review My Trips before continuing.');
    const acknowledge = button(tr('Shell.CloneAcknowledge', 'Acknowledge duplicate risk'), async () => {
        const active = () => current() && acknowledge.isConnected;
        if (!active() || !window.confirm(tr('Shell.CloneConfirm', 'I have reviewed My Trips and accept that cloning again could create a duplicate. Release this attempt?'))) return;
        try {
            // The page may still show the previous account after a cookie change in another tab.
            const latest = await lookupLifecycle(attempt.permit);
            if (!active()) return;
            if (latest.state !== 'retired') {
                actions.replaceChildren();
                status.textContent = lifecycleMessage({ code: 'unknown' });
                return;
            }
            await acknowledgeRetiredClone(attempt, active);
            // The row may remain mounted until the next refresh. Do not offer a second release.
            attempt.evidence = latest;
            if (!active()) return;
            actions.replaceChildren();
            status.textContent = tr('Shell.CloneReleased', 'The original outcome is still unknown. No new request was sent. Confirm separately to clone again.');
        } catch (error) {
            if (!active()) return;
            actions.replaceChildren();
            status.textContent = lifecycleMessage(error?.code ? error : { code: 'storage' });
        }
    });
    actions.append(acknowledge);
}

/** Mounts lookup on all recovery surfaces. Delete remains lookup-only even on its writer surface. */
export function mountLifecycleRecovery(root, filter = () => true) {
    if (!root) return () => {};
    const scope = browserLifecycleScope();
    if (!scope.account) return () => {};
    let generation = 0;
    let mounted = true;
    const active = () => mounted && root.isConnected && scope.current();
    const refresh = async () => {
        if (root.inert) return;
        const observed = ++generation;
        let unavailable = false;
        let raw;
        try { raw = sessionStorage.getItem(importHoldKey(scope.account)); }
        catch { unavailable = root.dataset.import !== undefined; }
        const entries = await listLifecycle(scope.account).catch(() => { unavailable = true; return []; });
        if (!active() || generation !== observed) return;
        root.replaceChildren();
        if (unavailable) root.textContent = lifecycleMessage({ code: 'storage' });
        for (const attempt of entries.filter(filter)) root.append(recoveryRow(attempt, null, scope, () => active() && generation === observed, root.dataset.readOnly !== undefined));
        const importer = readImportHold(raw);
        if (importer && filter(importer)) root.append(recoveryRow(importer, raw, scope, active, true));
        else if (raw && !importer && root.dataset.import !== undefined) {
            const note = document.createElement('p');
            note.textContent = tr('Editor.LifecycleOldImport', 'An earlier import is still unconfirmed. Open My Trips to inspect or abandon the old attempt.');
            root.append(note);
        }
    };
    const guarded = !!document.documentElement?.dataset.applicationRoot;
    const release = guarded ? guardRecovery(root, scope.account, refresh, () => {
        generation++;
        root.replaceChildren();
    }) : null;
    if (!guarded) window.addEventListener('focus', refresh);
    window.addEventListener('trip-lifecycle-change', refresh);
    if (!guarded) void refresh();
    return () => {
        release?.();
        mounted = false;
        ++generation;
        window.removeEventListener('focus', refresh);
        window.removeEventListener('trip-lifecycle-change', refresh);
    };
}

/** Recovers one attempt without consulting the old page, form, comparison, or selected file. */
function recoveryRow(attempt, importRaw, scope, active, readOnly) {
    const row = document.createElement('article'); row.className = 'border rounded p-2 mb-2';
    const title = document.createElement('strong'); title.textContent = tr(...labels[attempt.permit.kind]);
    const status = document.createElement('p'); status.setAttribute('role', 'status');
    const actions = document.createElement('div');
    const current = () => active() && row.isConnected;
    const check = async () => {
        actions.replaceChildren();
        try {
            const evidence = await lookupLifecycle(attempt.permit);
            if (!current()) return;
            requireResultTrip(attempt, evidence);
            if (evidence.manifest && ['compose-apply', 'copy'].includes(attempt.permit.kind)) {
                await lifecycleEffects(attempt.permit, evidence);
                if (!current()) return;
            }
            if (evidence.state === 'retired' && affectedSelection(attempt) && !importRaw) {
                await settleLifecycle(attempt, evidence);
                status.textContent = tr('Editor.RetiredSelection', 'An earlier copy may already exist. Review the destination before saving again.');
                return;
            }
            if (terminalLifecycle(evidence) && !importRaw) await settleLifecycle(attempt, evidence);
            if (terminalLifecycle(evidence) && importRaw && sessionStorage.getItem(importHoldKey(scope.account)) === importRaw) {
                // Let the mounted importer reconcile its own hold. Keep this result inspectable across reload.
                sessionStorage.setItem(importHoldKey(scope.account), JSON.stringify({ ...attempt, evidence }));
                window.dispatchEvent(new Event('trip-import-lifecycle-settled'));
            }
            if (!current()) return;
            await showOutcome(status, actions, attempt, evidence, current);
            if (!readOnly && !affectedSelection(attempt) && attempt.permit.kind !== 'trip-delete' && evidence.state === 'unobserved' && evidence.futureEffects === true && !attempt.evidence) {
                actions.append(button(tr('Editor.LifecycleExactRetry', 'Retry the original submission'), async () => {
                    try {
                        if (!current() || !window.confirm(tr('Editor.LifecycleRetryConfirmation', 'Send the original Trip submission with its earlier choices?'))) return;
                        const latest = await lookupLifecycle(attempt.permit);
                        if (!current() || latest.state !== 'unobserved' || latest.futureEffects !== true) return;
                        await requireLifecycleRetry(attempt, current);
                        if (!current()) return;
                        await sendRetainedLifecycle(attempt, scope.token);
                    } catch (error) { status.textContent = lifecycleMessage(error); }
                }));
            }
        } catch (error) { if (current()) status.textContent = lifecycleMessage(error); }
    };
    row.append(title, status, button(tr('Editor.LifecycleCheckServer', 'Check saved result'), check), actions);
    if (attempt.evidence) status.textContent = tr('Editor.LifecycleHistory', 'A historical result is available.');
    else status.textContent = lifecycleMessage({ code: 'unknown' });
    return row;
}
