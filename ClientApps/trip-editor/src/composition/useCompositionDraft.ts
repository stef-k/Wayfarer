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
    /** A later tab or local edit can win while the current owner read is pending. */
    owns: async (generation: string): Promise<boolean> => {
      await queue;
      const stored = await readLifecycleDraft(account, slot);
      if (stored?.settledFrom === generation && revision === generation) {
        revision = stored.generation;
        return true;
      }
      return stored?.generation === generation;
    },
    /** Recover the exact excluded selection after settlement without restoring a submitted parent. */
    excluded: async () => {
      const current = await readLifecycleDraft(account, slot);
      if (!current?.body || current.generation !== revision) return undefined;
      const body = JSON.parse(current.body);
      return (body.view ?? body).excluded;
    },
    ready: () => queue
  };
}
