import { intersection, inventory } from './calendar.js';

/** Ignore display ordinals but never substitute a sibling or a changed saved value. */
export const destination = row => JSON.stringify([row.instance, row.key, row.title, row.name, row.context,
    row.description, row.entry, row.target.mode, row.target.estimatedDistanceKm ?? null, row.target.minutes ?? null,
    row.target.regionId, row.target.viewerMissing ?? false]);

/** Require a revealable agenda day, month collection or undated card in the fresh snapshot. */
export const revalidate = (snapshot, expected, date) => inventory(snapshot).find(row =>
    destination({ ...row, instance: snapshot.tripInstanceId }) === expected && !row.target.viewerMissing
    && (!row.anchors.length || intersection(row, date) || intersection(row, date.slice(0, 7), true)));
