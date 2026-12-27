import { readSelection, revisions } from '../../../../wwwroot/js/Areas/User/Trip/selectionSettlement.js';
import type { ReviewDraft } from '../composition/compositionTypes';
import type { RetainedView } from '../composition/compositionState';
import type { SelectionNote } from './privateNotes';
import { custodyTransaction } from '../../../../wwwroot/js/Areas/User/Trip/tripCustodyDb.js';
import { access, CustodyRefusal, requireGeneration, type Alternative, type Custody } from './custody';
import { isId } from './structureRoutes';

type View = { slot: string; generation: string; body: string; revisions?: Record<string, string>; alternatives?: View[] };
type Selection = { items?: unknown[]; baseline?: { graph?: { id?: string } } };
type ChoiceView = { drafts?: Record<string, Selection>; block?: Selection; excluded?: Selection[] };
export type Link = { slot: string; trip: string; generation: string; href: string; notes: SelectionNote[]; uncertain: boolean; parked?: string };
type Work = { views: Map<string, View>; attempts: Map<string, { draftSlot?: string; evidence?: unknown }> };

/** No cached source titles, originals, Notes or picker values belong in the Trip index. */
function destination(body: string): string | undefined {
  if (!body) return;
  const saved = JSON.parse(body);
  const view: ChoiceView = saved.view ?? saved;
  const selection = [view.block, ...Object.values(view.drafts ?? {}), ...view.excluded ?? []]
    .find(value => value?.items?.length);
  return selection?.baseline?.graph?.id;
}

/** Reopen the original window while grouping work by the actual reviewed destination. */
export function retainedLinks(account: string): Promise<Link[]> {
  return custodyTransaction(account, ({ views }: Work) => {
    const links: Link[] = [];
    for (const view of views.values()) {
      const [kind, first, second] = view.slot.split('/');
      if (!['compose', 'copy'].includes(kind)) continue;
      const href = kind === 'compose' ? '/User/Trip/Compose?' + new URLSearchParams({ id: first }) :
        '/User/Trip/Copy?' + new URLSearchParams({ source: first, destination: second });
      for (const value of [view, ...view.alternatives ?? []]) {
        const trip = destination(value.body);
        if (!isId(trip)) continue;
        const { view: retained } = readSelection(value.body);
        const notes = noteOwners(retained).map(({ field }) => ({
          revision: field.revision,
          text: field.operation === 'clear' || field.value === '' ? '' :
            field.fromEmpty && typeof field.value === 'string' ? field.value : undefined
        }));
        links.push({ slot: view.slot, trip, generation: view.generation, href, notes,
          uncertain: !!retained.excluded?.some((draft: ReviewDraft) => draft.inspection === 'uncertain'),
          parked: value === view ? undefined : value.generation });
      }
    }
    return links;
  });
}

/** Exchange whole views only, preserving the previous selection and refusing pending executions. */
export function openSelection(account: string, link: Link, current: () => boolean): Promise<void> {
  return custodyTransaction(account, ({ views, attempts }: Work) => {
    const view = views.get(link.slot);
    const chosen = view?.alternatives?.find(item => item.generation === link.parked);
    if (!current() || !view || view.generation !== link.generation || !chosen ||
        [...attempts.values()].some(entry => entry.draftSlot === link.slot && !entry.evidence))
      throw new CustodyRefusal('stale');
    const { alternatives = [], ...previous } = view;
    const keep = alternatives.filter(item => item !== chosen);
    if (destination(previous.body)) keep.push(previous);
    views.set(link.slot, { ...chosen, generation: crypto.randomUUID(), alternatives: keep,
      revisions: revisions(chosen, chosen.body) });
  });
}

/** Move a late version into an empty slot only when the displayed generation still owns it. */
export function openAlternative(view: Custody, id: string, current: () => boolean): Promise<void> {
  return access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    const item = row.alternatives?.find(value => value.id === id);
    if (!item || !current()) throw new CustodyRefusal('stale');
    const drafts = slots(row, item);
    if (!drafts || drafts[item.key]) throw new CustodyRefusal('held');
    drafts[item.key] = { ...item.draft, generation: ++row.generation, review: true };
    row.alternatives = row.alternatives?.filter(value => value !== item);
    return { next: row, value: undefined };
  });
}

/** An older tab never replaces a surviving generation, including an equally worded draft. */
export function slots(row: Custody, item: Alternative): Record<string, Alternative['draft']> | undefined {
  return item.family === 'metadata' ? row.fields : row[item.family]?.drafts;
}

/** Enumerate the same scoped owners for projection and conditional discard, including hidden edits. */
function noteOwners(view: RetainedView) {
  const reviews = [view.block, ...Object.values(view.drafts ?? {}), ...view.excluded ?? []];
  return reviews.flatMap(review => (review?.items ?? []).flatMap(parent => [parent, ...parent.children ?? []]
    .flatMap(item => [item.fields?.notes, item.omittedNotes].flatMap(field =>
      field && (field.operation === 'edit' || field.operation === 'clear') ? [{ review, item, field }] : []))));
}

/** One displayed revision can be discarded without a live workspace or any change to operation history. */
export function discardSelectionNote(account: string, link: Link, index: number, current: () => boolean): Promise<void> {
  return custodyTransaction(account, ({ views }: Work) => {
    const root = views.get(link.slot);
    const row = link.parked ? root?.alternatives?.find(value => value.generation === link.parked) : root;
    if (!current() || !root || !row || root.generation !== link.generation) throw new CustodyRefusal('stale');
    const { saved, view } = readSelection(row.body);
    const owner = noteOwners(view)[index];
    if (!owner || owner.field.revision !== link.notes[index]?.revision) throw new CustodyRefusal('stale');
    const { review, item, field } = owner;
    if (item.omittedNotes === field) delete item.omittedNotes;
    else delete item.fields.notes;
    // Detached Notes have no pending parent. Drop an empty recovery group only.
    if (review && view.excluded?.includes(review) && !review.inspection && !item.omittedNotes &&
        !Object.values(item.fields).some(value => value.operation !== 'keep')) {
      review.items = review.items.filter(entry => entry !== item);
      if (!review.items.length) view.excluded = view.excluded.filter((entry: ReviewDraft) => entry !== review);
    }
    const body = JSON.stringify(saved);
    row.revisions = revisions(row, body);
    row.body = body;
    row.generation = crypto.randomUUID();
    if (row !== root) root.generation = crypto.randomUUID();
  });
}
