import { planningOverlap, touchPlanning } from './planningOverlap';
import { validBase } from '../../../../wwwroot/js/Areas/User/Trip/tripReplacement.js';
import { emptyTrip } from '../../../../wwwroot/js/Areas/User/Trip/replacementCustody.js';
import { custodyTransaction, listRows } from '../../../../wwwroot/js/Areas/User/Trip/tripCustodyDb.js';
import type { EditorMetadataOriginalValues, EditorTag, EditorTripMetadata } from '../types';
import type { MetadataDraft } from '../components/metadataDraft';
import type { Attempt, Evidence, Permit, TerminalState } from './receiptApi';
import type { PlanningCustody } from './planningDraft';
import type { StructureCustody } from './structureCustody';

export type SettingsField = keyof EditorMetadataOriginalValues | 'tags' | 'shareProgressEnabled';
export type DraftValue = { reviewReason?: 'retired' | 'absent' | 'stale'; attribution?: { original?: unknown; replacementBase?: string }; replacementBase?: string; authoredRevision?: number; desired: Partial<MetadataDraft>; baseline: Partial<MetadataDraft>; original?: unknown; policyOriginal?: unknown };
export type DraftFields = Partial<Record<SettingsField, DraftValue>>;
export type DraftEntry = DraftValue & { generation: number };
export type DraftEntries = Partial<Record<SettingsField, DraftEntry>>;
type Settlement = { submitted: Record<string, number>; evidence: Evidence & { state: TerminalState } };
export type Custody = {
  account: string;
  tripId: string;
  generation: number;
  fields: DraftEntries;
  attempts: Attempt[];
  outcomes: Record<string, Settlement>;
  review: SettingsField[];
  structure?: StructureCustody;
  planning?: PlanningCustody;
};

type Change<T> = { next: Custody; value: T };

export class CustodyRefusal extends Error {
  constructor(readonly reason: 'stale' | 'held' | 'review') { super(reason); }
}

const same = (a: unknown, b: unknown): boolean => JSON.stringify(a) === JSON.stringify(b);
const asField = (key: string): SettingsField => key as SettingsField;

/** All settings displayed and adopted with Notes. Tags and sharing have separate submissions. */
export function notesGroup(fields: DraftFields): SettingsField[] {
  return fields.notesHtml ? Object.keys(fields).filter(key => key !== 'tags' && key !== 'shareProgressEnabled').map(asField) : [];
}

/** One IndexedDB transaction owns cross-tab generation and operation checks. */
export async function access<T>(account: string, tripId: string, update: (row: Custody) => Change<T>, write = true): Promise<T> {
  return custodyTransaction(account, 'drafts', write ? 'readwrite' : 'readonly', ({ get, put, result }) => {
    get('drafts', tripId, (stored?: Custody) => {
      const change = update(stored ?? emptyTrip(account, tripId));
      if (write) put('drafts', change.next);
      result(change.value);
    });
  });
}

/** A stale tab cannot replace or clear another tab's generation. */
export function requireGeneration(row: Custody, generation: number): void {
  if (row.generation !== generation) throw new CustodyRefusal('stale');
}

/** Publication compares policy and overlaps with sharing, including its derived privacy effect. */
export function overlapping(fields: readonly string[]): SettingsField[] {
  const effects = new Set(fields.map(asField));
  if (effects.has('isPublic')) {
    effects.add('shareProgressEnabled');
    effects.add('contributionPolicy');
  }
  return [...effects];
}

/** Includes pending effects and terminal observations still waiting for a fresh owner read. */
export const heldFields = (row: Custody): SettingsField[] => [...new Set(row.attempts.flatMap(attempt =>
  overlapping(Object.keys(attempt.submitted))).concat((row.structure?.dependents ?? [])
    .flatMap(item => item.footprint.effects.filter(key => key.startsWith('metadata/')).map(key => asField(key.slice(9))))))];

/** Compares the published identity set independent of display order and names. */
export const tagBase = (tags: EditorTag[]): { id: string; slug: string }[] =>
  tags.map(({ id, slug }) => ({ id, slug })).sort((a, b) => a.id < b.id ? -1 : a.id > b.id ? 1 : 0);

/** Sharing depends on both publication and the stored sharing flag. */
export const sharingBase = (snapshot: EditorTripMetadata) => ({
  isPublic: snapshot.isPublic, shareProgressEnabled: snapshot.shareProgressEnabled
});

/** Keeps comparisons independent of display values, including nullable coordinates. */
export function ownerOriginal(current: EditorTripMetadata, field: SettingsField): unknown {
  if (field === 'tags') return current.tags && tagBase(current.tags);
  if (field === 'shareProgressEnabled') return sharingBase(current);
  return current.originalValues?.[field];
}

export const readCustody = (account: string, tripId: string): Promise<Custody> =>
  access(account, tripId, next => ({ next, value: next }), false);

/** Reads account entries even when Trips or their graphs are unavailable. */
export async function listCustody(account: string): Promise<Custody[]> {
  const rows: Custody[] = await listRows(account, 'drafts');
  return rows.filter(row => row.attempts.length > 0 || Object.keys(row.fields).length > 0 ||
    !!row.planning && (Object.keys(row.planning.drafts).length > 0 || Object.values(row.planning.outcomes).some(result => result.state === 'retired')) ||
    !!row.structure && (row.structure.attempts.length > 0 || row.structure.dependents.length > 0 ||
      !!row.structure.earlierUnconfirmed?.length || Object.keys(row.structure.drafts).length > 0));
}

/** Commits only authored changes, giving changed fields the new durable revision. */
export const saveDraft = (view: Custody, fields: DraftFields, current?: EditorTripMetadata,
  revised: readonly SettingsField[] = []): Promise<Custody> =>
  access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    const nextFields: DraftEntries = {};
    const group = notesGroup(row.fields);
    let modified = Object.keys(fields).length !== Object.keys(row.fields).length;
    for (const [key, value] of Object.entries(fields)) {
      const prior = row.fields[asField(key)];
      const comparison = ['tags', 'shareProgressEnabled'].includes(key) ? undefined :
        prior ? prior.replacementBase : current?.replacementBase;
      const fieldsOnly = { desired: value.desired, baseline: value.baseline, original: value.original, policyOriginal: value.policyOriginal };
      // Attribution persists across adoption. Editing that proposal cannot carry consent to the new revision.
      const adopted = prior?.attribution && group.includes(asField(key));
      const entry: DraftEntry = prior && !revised.includes(asField(key)) && same(fieldsOnly, { desired: prior.desired, baseline: prior.baseline, original: prior.original, policyOriginal: prior.policyOriginal })
        ? prior : { ...fieldsOnly, reviewReason: prior?.reviewReason ?? (adopted ? 'stale' : undefined),
          attribution: prior?.attribution, replacementBase: comparison, authoredRevision: row.generation + 1,
          generation: row.generation + 1 };
      nextFields[asField(key)] = entry;
      modified ||= entry !== prior;
    }
    if (modified) {
      row.generation++;
      row.fields = nextFields;
      row.review = current ? fieldsForReview(row, current, new Set(heldFields(row))) : row.review.filter(key => row.fields[key]);
    }
    return { next: row, value: row };
  });

/** Freezes the attempt with its submitted generation before data can reach fetch. */
export const authorize = (view: Custody, fields: string[], frozen?: { permit: Permit; body: string }, current = () => true): Promise<Attempt | null> =>
  access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    if (!current()) throw new CustodyRefusal('stale');
    const effects = overlapping(fields);
    if (heldFields(row).some(key => effects.includes(key))) throw new CustodyRefusal('held');
    if (row.review.some(key => fields.includes(key)) || fields.some(key => row.fields[asField(key)]?.reviewReason)) throw new CustodyRefusal('review');
    if (!frozen) return { next: row, value: null };
    if (fields.includes('notesHtml') && !matchesBase(row, fields, JSON.parse(frozen.body).replacementBase))
      throw new CustodyRefusal('review');
    const submitted: Record<string, number> = {};
    for (const key of fields) {
      const entry = row.fields[asField(key)];
      if (!entry) throw new CustodyRefusal('stale');
      submitted[key] = entry.generation;
    }
    const bases = Object.fromEntries(fields.map(key => [key, row.fields[asField(key)]]));
    const attempt = { ...frozen, submitted, bases };
    row.attempts.push(attempt);
    touchPlanning(row, { target: { type: 'trip', id: row.tripId }, effects: effects.map(key => 'metadata/' + key) });
    return { next: row, value: attempt };
  });

/** Returns the validated historical dispositions whose owner comparison read is still pending. */
export const knownHistory = (row: Custody): TerminalState[] => {
  const history = Object.values(row.outcomes).map(result => result.evidence.state);
  if (Object.values(row.fields).some(field => field.reviewReason === 'retired')) history.push('retired');
  return history;
};

const isTerminal = (evidence: Evidence): evidence is Evidence & { state: TerminalState } =>
  evidence.state === 'applied' || evidence.state === 'checkedNoOp' || evidence.state === 'terminalUnapplied' || evidence.state === 'retired';

/** A qualified absence affects the retained save, even if an earlier operation is still pending. */
export const absentMetadata = (account: string, tripId: string): Promise<Custody> =>
  access(account, tripId, row => {
    if (row.fields.notesHtml) requireReview(row, Object.keys(row.fields), 'absent');
    return { next: row, value: row };
  });

/** Equality after readmission cannot resolve historical uncertainty. Separate submissions stay independent. */
function requireReview(row: Custody, fields: string[], reason: NonNullable<DraftValue['reviewReason']>): void {
  for (const key of fields.map(asField)) {
    const field = row.fields[key];
    if (!field || key === 'tags' || key === 'shareProgressEnabled' || field.reviewReason === 'retired') continue;
    if (field.reviewReason === reason) continue;
    field.reviewReason = reason;
    if (!row.review.includes(key)) row.review.push(key);
    row.generation++;
  }
}

/** Stores only terminal disposition and captured revisions. Proof/body stay immutable until the owner read succeeds. */
export const remember = (view: Custody, attempt: Attempt, evidence: Evidence): Promise<Custody> =>
  access(view.account, view.tripId, row => {
    const id = attempt.permit.operationId;
    if (!row.outcomes[id] && row.attempts.some(candidate => candidate.permit.operationId === id) &&
        isTerminal(evidence)) {
      row.outcomes[id] = { submitted: attempt.submitted, evidence };
      if (Object.hasOwn(attempt.submitted, 'notesHtml') && (evidence.state === 'retired' ||
          evidence.state === 'terminalUnapplied' && evidence.code === 'mutation-base-stale')) {
        requireReview(row, Object.keys(attempt.submitted), evidence.state === 'retired' ? 'retired' : 'stale');
      }
      if (Object.hasOwn(attempt.submitted, 'notesHtml') && ['applied', 'checkedNoOp'].includes(evidence.state)) {
        for (const [field, generation] of Object.entries(attempt.submitted)) {
          if (row.fields[asField(field)]?.generation !== generation) continue;
          delete row.fields[asField(field)];
          row.generation++;
        }
      }
    }
    return { next: row, value: row };
  });

/** Reconciles only the selected evidence and current revisions after a fresh owner read. */
export const reconcile = (view: Custody, current: EditorTripMetadata): Promise<{ row: Custody; settled: TerminalState[] }> =>
  access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    const settled: TerminalState[] = [];
    const observed = new Set(view.attempts.filter(attempt => view.outcomes[attempt.permit.operationId])
      .map(attempt => attempt.permit.operationId));
    const blocked = new Set(row.attempts.filter(attempt => !observed.has(attempt.permit.operationId))
      .flatMap(attempt => overlapping(Object.keys(attempt.submitted))));
    const reconciled = new Set<string>();
    for (const attempt of row.attempts) {
      const id = attempt.permit.operationId;
      const result = row.outcomes[id];
      if (!observed.has(id) || !result) continue;
      if (overlapping(Object.keys(result.submitted)).some(key => blocked.has(key))) continue;
      if (result.evidence.state === 'applied' || result.evidence.state === 'checkedNoOp') {
        for (const [key, generation] of Object.entries(result.submitted)) {
          if (row.fields[asField(key)]?.generation !== generation) continue;
          delete row.fields[asField(key)];
          row.generation++;
        }
      }
      touchPlanning(row, { target: { type: 'trip', id: row.tripId },
        effects: overlapping(Object.keys(result.submitted)).map(key => 'metadata/' + key) });
      reconciled.add(id);
      settled.push(result.evidence.state);
      delete row.outcomes[id];
    }
    row.attempts = row.attempts.filter(attempt => !reconciled.has(attempt.permit.operationId));
    row.review = fieldsForReview(row, current, blocked);
    return { next: row, value: { row, settled } };
  });

/** Flags changed owner originals only when relevant effects have settled. */
function fieldsForReview(row: Custody, current: EditorTripMetadata, blocked: ReadonlySet<string>): SettingsField[] {
  return Object.entries(row.fields).filter(([key, entry]) => {
    if (entry.reviewReason) return true;
    if (blocked.has(key)) return false;
    if (row.fields.notesHtml && key !== 'tags' && key !== 'shareProgressEnabled' &&
        (!validBase(current.replacementBase) || current.replacementBase !== entry.replacementBase)) return true;
    const original = ownerOriginal(current, asField(key));
    if (original === undefined || entry.original === undefined || !same(entry.original, original)) return true;
    return key === 'isPublic' && entry.desired.isPublic === true &&
      !same(entry.policyOriginal, current.originalValues?.contributionPolicy);
  }).map(([key]) => asField(key));
}

/** Updates only explicitly adopted comparison bases, preserving the desired values. */
export const adoptBases = (view: Custody, accepted: DraftFields, current = () => true): Promise<Custody> =>
  access(view.account, view.tripId, row => {
    requireGeneration(row, view.generation);
    const selected = Object.entries(accepted);
    const effects = overlapping(Object.keys(accepted)).map(key => 'metadata/' + key);
    const footprint = { effects, target: { type: 'trip' as const, id: view.tripId } };
    if (!current() || planningOverlap(row, footprint, new Set()).signature !== planningOverlap(view, footprint, new Set()).signature)
      throw new CustodyRefusal('stale');
    if (selected.some(([key]) => heldFields(row).includes(asField(key)))) throw new CustodyRefusal('held');
    // A single changed original can trigger review of the entire displayed submission.
    const group = notesGroup(row.fields);
    const combined = group.some(key => row.review.includes(key)) && group.every(key => Object.hasOwn(accepted, key));
    for (const [key, field] of selected) {
      if (!(combined && group.includes(asField(key))) && !row.review.includes(asField(key))) throw new CustodyRefusal('stale');
      const prior = row.fields[asField(key)];
      if (!prior || row.fields.notesHtml && key === 'notesHtml' && !validBase(field.replacementBase))
        throw new CustodyRefusal('review');
      row.fields[asField(key)] = { ...field, reviewReason: undefined,
        attribution: prior.attribution ?? { original: prior.original, replacementBase: prior.replacementBase },
        authoredRevision: prior.authoredRevision ?? prior.generation,
        generation: ++row.generation };
    }
    row.review = row.review.filter(key => !Object.hasOwn(accepted, key));
    return { next: row, value: row };
  });

/** All members of one mixed Notes request must come from the same authorized comparison. */
export function matchesBase(row: Custody, fields: string[], base?: string): boolean {
  return validBase(base) && fields.every(key => row.fields[asField(key)]?.replacementBase === base);
}
