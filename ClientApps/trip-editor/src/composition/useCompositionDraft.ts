import type { RetainedView } from './compositionState';
import { onMounted, readonly, ref, watch } from 'vue';
import { persistLifecycleDraft, readLifecycleDraft } from '../../../../wwwroot/js/Areas/User/Trip/lifecycleCustody.js';

/** Keeps authored Compose input in a compare-and-update slot shared by tabs for the same account. */
export function useCompositionDraft(account: string, slot: string, read: () => string, restore: (body: string) => void,
  onError: () => void, legacyKey?: string) {
  let revision: string | undefined;
  let authored = false;
  let retired = false;
  const hydrated = ref(false);
  let queue: Promise<void> = Promise.resolve();
  const enqueue = (body: string): Promise<void> => {
    queue = queue.then(async () => { revision = await persistLifecycleDraft(account, slot, revision, body); });
    void queue.catch(onError);
    return queue;
  };
  onMounted(() => {
    if (!slot) return;
    queue = readLifecycleDraft(account, slot).then(async row => {
      revision = row?.generation;
      retired = row?.retired === true;
      if (!authored) {
        if (row && !row.settled) restore(row.body);
        else if (!row && legacyKey) {
          const legacy = localStorage.getItem(legacyKey);
          if (legacy) {
            restore(legacy);
            revision = await persistLifecycleDraft(account, slot, revision, read());
            if (localStorage.getItem(legacyKey) === legacy) localStorage.removeItem(legacyKey);
          }
        }
      }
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
    retired: () => retired,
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
    settled: async (): Promise<RetainedView | null> => {
      await queue;
      const snapshot = read();
      const stored = await readLifecycleDraft(account, slot);
      if (!revision || stored?.settledFrom !== revision || !stored.body || read() !== snapshot) return null;
      revision = stored.generation;
      const saved = JSON.parse(stored.body);
      return saved.view ?? saved;
    },
    ready: () => queue
  };
}
