/** The account in a wire permit stays a string. Only the IndexedDB boundary uses a compound key. */
export function privateAccount(account) {
    const root = globalThis.document?.documentElement?.dataset?.applicationRoot ?? '/';
    const origin = globalThis.location?.origin;
    return ['trip-custody-1', origin ? new URL(root, origin).href : root, account];
}

/** Initial state shared by ordinary edits and lifecycle reservations. */
export const emptyTrip = (account, tripId) => ({
    account, tripId, generation: 0, fields: {}, attempts: [], outcomes: {}, review: []
});
