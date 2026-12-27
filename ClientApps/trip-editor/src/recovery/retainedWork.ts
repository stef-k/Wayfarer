import { custodyTransaction } from '../../../../wwwroot/js/Areas/User/Trip/tripCustodyDb.js';
import { access, CustodyRefusal, requireGeneration, type Alternative, type Custody } from './custody';
import { isId } from './structureRoutes';

type View = { slot: string; generation: string; body: string; alternatives?: View[] };
type Selection = { items?: unknown[]; baseline?: { graph?: { id?: string } } };
type ChoiceView = { drafts?: Record<string, Selection>; block?: Selection; excluded?: Selection[] };
export type Link = { slot: string; trip: string; generation: string; href: string; parked?: string };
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
        if (isId(trip)) links.push({ slot: view.slot, trip, generation: view.generation, href,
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
    views.set(link.slot, { ...chosen, generation: crypto.randomUUID(), alternatives: keep });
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
