import { message as tr } from '../../../../wwwroot/js/localization/messages.js';
import type { RetainedView } from './compositionState';
import { privateAccount } from '../../../../wwwroot/js/Areas/User/Trip/replacementCustody.js';
import { readSelection } from '../../../../wwwroot/js/Areas/User/Trip/selectionSettlement.js';
import { nextTick, onMounted, readonly, ref, watch } from 'vue';
import { persistLifecycleDraft, readLifecycleDraft } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';

/** Keeps authored Compose input in a compare-and-update slot shared by tabs for the same account. */
export function useCompositionDraft(account: string, slot: string, read: () => string, restore: (body: string) => void,
  report: (message: string) => void) {
  const onError = (error: unknown) => report(error instanceof Error && error.message === 'stale'
    ? tr('Editor.ReceiptDraftChanged', 'This draft changed in another tab. Reopen the latest draft.')
    : tr('Editor.LifecycleStorageUnavailable', 'Trip save storage is unavailable. Check browser storage and try again.'));
  let revision: string | undefined;
  let authored = false;
  const hydrated = ref(false);
  let queue: Promise<void> = Promise.resolve();
  const enqueue = (body: string): Promise<void> => {
    queue = queue.then(async () => { revision = await persistLifecycleDraft(account, slot, revision, body); });
    void queue.catch(onError);
    return queue;
  };
  onMounted(() => {
    if (!slot) return;
    queue = readLifecycleDraft(account, slot).then(row => {
      revision = row?.generation;
      if (!authored && row && !row.settled) restore(row.body);
      hydrated.value = true;
    });
    void queue.catch(onError);
  });
  watch(read, body => {
    if (!slot) return;
    if (!hydrated.value) authored = true;
    void enqueue(body);
  }, { flush: 'post' });
  return {
    slot,
    /** Bind consent to the durable choice revision, independent of navigation within this view. */
    identity: async () => {
      await nextTick();
      await queue;
      const row = await readLifecycleDraft(account, slot);
      if (!row?.body || row.body !== read() || row.generation !== revision) throw new Error('stale');
      const { key } = readSelection(row.body);
      const authored = row.revisions?.[key];
      if (!authored) throw new Error('stale');
      return [privateAccount(account), slot, key, authored];
    },
    /** Whether the saved draft lookup and any required restoration succeeded. */
    hydrated: readonly(hydrated),
    /** Stages the submitted view before issue and returns the generation used in the reservation transaction. */
    stage: async (body: string): Promise<string> => {
      if (read() !== body) throw new Error('stale');
      await enqueue(body);
      if (!revision || read() !== body) throw new Error('stale');
      return revision;
    },
    /** Publish only the settled selection from the exact view this window still owns. */
    settled: async (transition?: { before: string; after: string }): Promise<RetainedView | null> => {
      await queue;
      const snapshot = read();
      const stored = await readLifecycleDraft(account, slot);
      if (read() !== snapshot) return null;
      if (!revision || !stored?.body || transition?.before !== revision || transition.after !== stored.generation) {
        if (stored?.generation !== revision) onError(new Error('stale'));
        return null;
      }
      revision = stored.generation;
      const saved = JSON.parse(stored.body);
      return saved.view ?? saved;
    },
    ready: () => queue
  };
}
