import { inventory } from './calendar.js';

/** Ignore display ordinals but never substitute a sibling or a changed saved value. */
export const destination = row => JSON.stringify([row.instance, row.key, row.title, row.name, row.context,
    row.description, row.entry, row.target.mode, row.target.estimatedDistanceKm ?? null, row.target.minutes ?? null,
    row.target.regionId, row.target.viewerMissing ?? false]);

/** Compare a narrow match against a fresh Stage 1 owner snapshot. */
export const revalidate = (snapshot, expected) => inventory(snapshot).find(row =>
    destination({ ...row, instance: snapshot.tripInstanceId }) === expected && !row.target.viewerMissing);
