import { openCustody } from './tripCustodyDb.js';
import { message } from '../../../localization/messages.js';

const kinds = ['trip', 'region', 'place', 'area', 'segment'];

/** Represents a whole-Trip replacement or deletion. */
export const allPlanning = kinds.map(kind => `planning-${kind}/*`);

/** Tests exact and wildcard overlaps within the same Planning family. */
export function planningEffectsOverlap(left, right) {
    return left.some(key => {
        const [kind, id] = key.split('/');
        return right.some(effect => {
            const [family, target] = effect.split('/');
            return kind === family && (id === target || id === '*' || target === '*');
        });
    });
}

/** Carries a localized known-unsent refusal back to the mounted lifecycle control. */
export const planningPreflightMessage = () => message('Editor.PlanningPreflightHeld',
    'Check server for the earlier Planning save and verify your current Trip before trying again.');

/** Checks all participating rows in one readonly transaction. Proofless callers never reserve custody. */
export async function requirePlanningPreflight(account, scopes, current) {
    if (!account || !current()) throw new Error(planningPreflightMessage());
    if (!scopes.length) return;
    const db = await openCustody();
    try {
        await new Promise((resolve, reject) => {
            const transaction = db.transaction('drafts');
            const store = transaction.objectStore('drafts');
            for (const [tripId, effects] of scopes) {
                const request = store.get([account, tripId]);
                request.onsuccess = () => {
                    const structure = request.result?.structure;
                    const holds = [...(structure?.attempts ?? []), ...(structure?.dependents ?? [])];
                    if (!current() || holds.some(hold => !Array.isArray(hold.footprint?.effects) || planningEffectsOverlap(effects, hold.footprint.effects))) {
                        transaction.abort();
                    }
                };
            }
            transaction.oncomplete = () => resolve();
            transaction.onabort = () => reject(new Error(planningPreflightMessage()));
        });
    } finally {
        db.close();
    }
    if (!current()) throw new Error(planningPreflightMessage());
}
