import type { DraftEntry } from './custody';
import type { StructureDraft } from './structureCustody';

/** Private selection summaries contain no comparison, source, or inherited document. */
export type SelectionNote = { text?: string; revision?: string };
type Notes = { notesHtml?: string | null };
type Intent = { changes?: Notes; expected?: Notes & { place?: { notes?: string | null } };
  value?: Notes & { expected?: Notes; changes?: Notes } };

/** A later adoption can change the comparison but never prove authorship of inherited text. */
export function privateNotes(draft: StructureDraft | DraftEntry | SelectionNote): string | undefined {
  if ('desired' in draft) {
    const original = draft.attribution ? draft.attribution.original : draft.original;
    return attributable(original, draft.desired.notesHtml);
  }
  if (!('payload' in draft)) return draft.text;
  const initial = (draft.original?.payload ?? draft.payload) as Intent;
  const { changes, value } = draft.payload as Intent;
  const original = initial.value ? initial.value.expected?.notesHtml :
    initial.expected?.place ? initial.expected.place.notes : initial.expected?.notesHtml;
  const proposed = value ? (value.changes ?? value).notesHtml : changes?.notesHtml;
  return attributable(original, proposed);
}

/** Undefined, unlike a known null, supplies no evidence that the author started from scratch. */
function attributable(original: unknown, proposed: unknown): string | undefined {
  if (typeof proposed !== 'string') return;
  if (proposed === '' || original === null || original === '') return proposed;
}
