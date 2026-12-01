import { persistLifecycleDraft, readLifecycleDraft } from './lifecycleCustody.js';
import { lifecycleForm } from './lifecycleWire.js';
import { lifecycleMessage, submitLifecycle } from './lifecycleClient.js';
import { browserLifecycleScope, mountLifecycleRecovery } from './lifecycleRecovery.js';

/** Connects ordinary validated form submission to the protected shell writer. */
function mountCreate(form) {
    const scope = browserLifecycleScope();
    const feedback = document.getElementById('trip-create-feedback');
    const slot = 'trip-create';
    let busy = false;
    let edited = 0;
    let savedGeneration;
    const currentForm = () => scope.current() && form.isConnected;
    const report = error => { if (currentForm()) feedback.textContent = lifecycleMessage(error); };
    let queue = readLifecycleDraft(scope.account, slot).then(draft => {
        if (!draft || !currentForm()) return;
        savedGeneration = draft.generation;
        if (edited || draft.settled) return;
        const values = new URLSearchParams(draft.body);
        for (const field of form.elements) {
            if (field.type === 'checkbox') field.checked = values.get(field.name) === 'true';
            else if (['text', 'textarea'].includes(field.type) && values.has(field.name)) field.value = values.get(field.name);
        }
    });
    const persist = body => {
        queue = queue.then(async () => {
            if (currentForm()) savedGeneration = await persistLifecycleDraft(scope.account, slot, savedGeneration, body);
        });
        void queue.catch(report);
        return queue;
    };
    void queue.catch(report);
    const capture = submitter => lifecycleForm('trip-create', new FormData(form, submitter), []);
    form.addEventListener('input', () => { ++edited; persist(capture().body); });
    form.addEventListener('submit', event => {
        if (event.defaultPrevented) return;
        event.preventDefault();
        if (busy) return;
        const captured = edited;
        const input = capture(event.submitter);
        const current = () => currentForm() && edited === captured;
        busy = true;
        void persist(capture().body).then(async () => {
            if (!current()) return;
            const result = await submitLifecycle({ ...scope, input, current, generation: savedGeneration, draftSlot: slot });
            if (current()) window.location.assign(result.continuation === 'edit' ? `/User/Trip/Edit/${result.tripId}` : '/User/Trip');
        }).catch(report).finally(() => { busy = false; });
    });
}

const cloning = new WeakSet();

/** Preserves the existing explicit Clone confirmation while routing its frozen source through custody. */
export async function submitClone(form) {
    if (cloning.has(form)) return;
    cloning.add(form);
    const button = form.querySelector('button[type="submit"]');
    if (button) button.disabled = true;
    const scope = browserLifecycleScope();
    const id = form.dataset.tripId;
    const current = () => scope.current() && form.isConnected && form.dataset.tripId === id;
    const input = lifecycleForm('clone', new URLSearchParams({ id }), [id]);
    try {
        const result = await submitLifecycle({ ...scope, input, current });
        if (current()) window.location.assign(`/User/Trip/Edit/${result.tripId}`);
    } catch (error) {
        if (scope.current()) window.wayfarer.showAlert('danger', lifecycleMessage(error));
    } finally {
        cloning.delete(form);
        if (button) button.disabled = false;
    }
}

/** Binds only the lifecycle controls explicitly present on the current page. */
export function mountLifecycleEntries() {
    const form = document.querySelector('[data-trip-create]');
    if (form) mountCreate(form);
    const clone = document.getElementById('clone-trip-form');
    clone?.addEventListener('submit', event => {
        event.preventDefault();
        window.wayfarer.showConfirmationModal({ title: clone.dataset.confirmTitle, message: clone.dataset.confirmMessage,
            confirmText: clone.dataset.confirmTitle, onConfirm: () => submitClone(clone) });
    });
    for (const root of document.querySelectorAll('[data-trip-lifecycle-recovery]')) {
        const kinds = root.dataset.kinds?.split(' ');
        mountLifecycleRecovery(root, attempt => (!kinds || kinds.includes(attempt.permit.kind)) &&
            (!root.dataset.sourceTrip || attempt.permit.scope[0] === root.dataset.sourceTrip));
    }
}

mountLifecycleEntries();
