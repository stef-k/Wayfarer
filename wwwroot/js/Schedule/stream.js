import { inventory, week } from './calendar.js';

/** Frame boundaries are independent of network chunks. An interrupted read is never complete. */
export async function* frames(response, signal) {
    if (response.redirected || [401, 403, 404].includes(response.status)) throw new Error('lost');
    if (!response.ok) throw new Error('interrupted');
    let pending = '';
    for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
        if (signal.aborted) return;
        const lines = (pending + chunk).split('\n');
        pending = lines.pop();
        for (const line of lines) {
            if (signal.aborted) return;
            const frame = JSON.parse(line);
            yield frame;
            if (frame.complete) return;
        }
    }
    throw new Error('interrupted');
}

/** Match viewer order even when a Region's own dates fall outside this month's projection. */
const rank = target => {
    if (target.type === 'trip') return [0];
    if (target.type === 'segment') return [2, target.displayOrder, target.id];
    const region = target.type === 'region';
    return [1, target.shadow || target.regionName === 'Unassigned Places' ? 0 : 1,
        region ? target.displayOrder : target.regionOrder, target.regionId ?? target.id,
        region ? 0 : target.type === 'place' ? 1 : 2, target.displayOrder ?? Infinity, target.id];
};
const byRank = (a, b) => {
    for (let i = 0; i < a.rank.length; i++) {
        if (a.rank[i] !== b.rank[i]) return a.rank[i] < b.rank[i] ? -1 : 1;
    }
    return 0;
};

/** Keep only display fields in memory and flatten each delivered aggregate once. */
export const combinedInventory = () => {
    const names = new Map(), trips = new Map(), galleries = new Map(), targets = new Map();
    return {
        trips,
        add(frame) {
            for (const trip of frame.trips ?? []) {
                trips.set(trip.id, trip);
                const same = names.get(trip.name) ?? [];
                same.push(trip);
                names.set(trip.name, same);
                // Disambiguate duplicate titles without adding identifiers to ordinary calendar cells.
                trip.label = trip.name;
                if (same.length > 1) {
                    if (same.length === 2) same[0].label += ' · 1';
                    trip.label += ' · ' + same.length;
                }
            }
            for (const { gallery, tripId, type, id, name, details, entries } of frame.targets ?? []) {
                if (gallery) {
                    galleries.set(gallery.kind + '/' + gallery.id, gallery);
                    continue;
                }
                const trip = trips.get(tripId);
                const target = { type, id, name, ...details, entries: entries.map(({ item, index }) => ({ ...item, ordinal: index })) };
                const rows = inventory({ tripId, title: trip.name, combined: true, targets: [target] });
                const media = galleries.get(type + '/' + id) ?? galleries.get(type + '-cover/' + id);
                rows[0].target.gallery = media;
                if (!targets.has(tripId)) targets.set(tripId, []);
                targets.get(tripId).push({ rank: rank(target), rows });
            }
        },
        rows() {
            const rows = [];
            for (const [id, group] of targets) {
                const trip = trips.get(id);
                group.sort(byRank).forEach((target, order) => {
                    for (const row of target.rows) {
                        row.order = order;
                        row.instance = trip.tripInstanceId;
                        row.attribution = trip.label;
                        rows.push(row);
                    }
                });
            }
            return rows;
        }
    };
};

/** One generation owns the reader, photo lifetime and every publication, including error states. */
export const progressive = (progress, fetcher = fetch) => {
    let request, coverage;
    return {
        get signal() { return request?.signal; },
        stop() { request?.abort(); },
        read({ day, view, search, trips }, publish, retry = false) {
            const days = view === 'week' ? week(day).filter(Boolean) : [day];
            const body = JSON.stringify({ trips, first: search ? null : days[0].slice(0, 7),
                last: search ? null : days.at(-1).slice(0, 7) });
            if (!retry && body === coverage && !request.signal.aborted) return false;
            request?.abort();
            coverage = body;
            request = new AbortController();
            const { signal } = request;
            const data = combinedInventory();
            progress('partial');
            // A quiet network must not strand the last batch. One timer belongs to this read.
            let timer, next = 0;
            const cancel = () => {
                clearTimeout(timer);
                timer = undefined;
            };
            const flush = (partial = true) => {
                cancel();
                if (signal.aborted) return;
                publish(data.rows(), data.trips, partial);
                next = performance.now() + 180;
            };
            signal.addEventListener('abort', cancel);
            const load = async () => {
                const response = await fetcher('/api/trips/planning/schedule', {
                    method: 'POST', headers: { 'Content-Type': 'application/json' }, body, cache: 'no-store', signal
                });
                for await (const frame of frames(response, signal)) {
                    if (signal.aborted) return;
                    data.add(frame);
                    if (frame.complete) {
                        flush(false);
                        progress('complete');
                        return;
                    }
                    if (!frame.targets?.length && !frame.trips?.length) continue;
                    const remaining = next - performance.now();
                    if (remaining <= 0 && frame.targets?.some(target => target.type)) {
                        flush();
                        await new Promise(resolve => setTimeout(resolve, 0));
                    } else {
                        timer ??= setTimeout(flush, remaining > 0 ? remaining : 180);
                    }
                }
            };
            load().catch(error => {
                if (signal.aborted) return;
                const lost = error.message === 'lost';
                // Keep interrupted results browsable for the same scope until explicit Retry.
                if (lost) {
                    coverage = null;
                    publish([], new Map(), true);
                } else if (timer !== undefined) flush();
                progress(lost ? 'lost' : 'interrupted');
            }).finally(() => {
                cancel();
                signal.removeEventListener('abort', cancel);
            });
            return true;
        }
    };
};
