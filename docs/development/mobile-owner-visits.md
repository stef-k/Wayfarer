---
title: Mobile owner Visit history and Progress
---

# Mobile owner Visit history and Progress

Use these read-only JSON POSTs to find and reopen a saved Visit at any age.
A Visit belongs to its owner even on a public Trip. No sharing setting,
Active Trip, provider connection or photo capability is required.

Use HTTPS, one strict `Authorization: Bearer <token>` header and UTF-8
`application/json`. Omit optional members. Query parameters, duplicate,
unknown, null and mistyped fields are invalid. Use nonzero hyphenated UUIDs
and exact camelCase. Never send an account selector to any Visit action.
Require HTTP 200, `contract: "owner-visits-1"`, the complete expected shape
and the current session's opaque `subjectId` before using a result.
Successful responses are limited to 4,194,304 uncompressed UTF-8 bytes.

## Find saved stays

```http
POST /api/mobile/visits/v1/history
Authorization: Bearer <token>
Content-Type: application/json

{}
```

This requests page 1 of size 20, newest UTC arrival first, then descending
Visit UUID for ties. Use a positive integer page and size 1–50. The zero-based
offset must fit a signed 32-bit integer. Keep the size and filters unchanged
as you advance. For example, request `{"pageSize":1}` to get one item.

```json
{
  "contract":"owner-visits-1","subjectId":"account","page":1,"pageSize":1,"hasMore":true,
  "items":[{
    "visitId":"81ab9200-171a-4f34-996d-e64773934393",
    "photoInstanceId":"80f81759-74f9-41e6-bc87-5bf698171cb0",
    "photoVersion":"047de197-2c2d-4c00-8353-d2fc116560b1",
    "tripIdSnapshot":"adde92c8-ff6d-44b2-9835-ddfce082464f",
    "tripInstanceId":"bbc7515d-741d-4c86-b854-78eb83682e53",
    "tripNameSnapshot":"Coast","regionNameSnapshot":"Crete","placeNameSnapshot":"Museum",
    "placeId":null,"arrivedAtUtc":"2023-02-01T10:00:00.123456Z",
    "lastSeenAtUtc":"2023-02-01T10:10:00Z","endedAtUtc":null,
    "latitude":35.3,"longitude":25.16,"iconNameSnapshot":null,"markerColorSnapshot":null,
    "shortenedFields":[]
  }]
}
```

Send `{"page":2,"pageSize":1}` next. Stop when `hasMore` is false, even on a
full page. If the second stay disappeared, the reply might already be
`{"contract":"owner-visits-1","subjectId":"account","page":2,"pageSize":1,"items":[],"hasMore":false}`.

Combine any of these filters with AND. Dates include both boundary days and
use arrival in UTC. Label that basis in the UI. Either date can stand alone.
Status is `open` for null end or `closed` for a recorded end. Nonblank Place
and Region strings match literal case-insensitive substrings of the complete
saved names, including literal percent signs and underscores.

```json
{
  "fromDate":"2023-02-01","toDate":"2023-02-28","status":"open",
  "placeName":"museum","regionName":"cret",
  "tripId":"adde92c8-ff6d-44b2-9835-ddfce082464f",
  "tripInstanceId":"bbc7515d-741d-4c86-b854-78eb83682e53"
}
```

- Supply the pair from My Trips or a saved row's `tripIdSnapshot` and
  `tripInstanceId` for that recorded association, even after deletion.
  A migration could match a Trip later. This does not prove which lifetime
  existed at arrival or whether a current Place gets credit.
- Send `{"tripId":"adde92c8-ff6d-44b2-9835-ddfce082464f"}` to group all
  lifetimes, including unknown associations. Label this broader scope.
  An instance alone is invalid. Never broaden an empty pair automatically.
- Each snapshot label or style has a 1,024 Unicode scalar preview. For
  `"shortenedFields":["placeNameSnapshot"]`, show a shortening indicator
  and open for detail. Never use a preview as an identifier. Pages omit Notes.

## Reopen one selection

```http
POST /api/mobile/visits/v1/open
Authorization: Bearer <token>
Content-Type: application/json

{"visitId":"81ab9200-171a-4f34-996d-e64773934393","photoInstanceId":"80f81759-74f9-41e6-bc87-5bf698171cb0"}
```

Always send the known lifetime. Only initial resolution of a notice lacking
one may use just the ID. The response is flat, with the item fields at root,
normalized Notes and nullable source. Here an oversized field was omitted.

```json
{
  "contract":"owner-visits-1","subjectId":"account",
  "visitId":"81ab9200-171a-4f34-996d-e64773934393",
  "photoInstanceId":"80f81759-74f9-41e6-bc87-5bf698171cb0",
  "photoVersion":"047de197-2c2d-4c00-8353-d2fc116560b1",
  "tripIdSnapshot":"adde92c8-ff6d-44b2-9835-ddfce082464f",
  "tripInstanceId":"bbc7515d-741d-4c86-b854-78eb83682e53",
  "tripNameSnapshot":"Coast","regionNameSnapshot":"Crete","placeNameSnapshot":"Museum",
  "placeId":null,"arrivedAtUtc":"2023-02-01T10:00:00.123456Z",
  "lastSeenAtUtc":"2023-02-01T10:10:00Z","endedAtUtc":null,
  "latitude":35.3,"longitude":25.16,"iconNameSnapshot":null,"markerColorSnapshot":null,
  "notesHtml":null,"source":"manual","unavailableFields":["notesHtml"]
}
```

A normal detail can include `"notesHtml":"<p>First visit</p>"` and
`"unavailableFields":[]`. Explain marked nulls and offer Web access.
Each authored field has a 256 KiB UTF-8 limit, including Notes before and
after normalization. HTML is never truncated. To fit 4 MiB of escaped JSON,
the server can omit additional whole fields, largest encoded value first,
breaking ties by ascending ordinal wire name. No omission changes storage.

Use UTC instants with fractional precision. Map only the saved coordinates.
Two nulls mean no usable pin. The nullable live Place link can disappear.
Never infer current membership from an old ID or substitute a new pin.

After negotiating [owner photos](mobile-owner-photos.md#open-photos-for-a-saved-visit),
copy the three fields from the same authorized detail to
`POST /api/mobile/photos/v1/list`.

```json
{"subjectId":"account","target":{"kind":"visit","id":"81ab9200-171a-4f34-996d-e64773934393","instance":"80f81759-74f9-41e6-bc87-5bf698171cb0","version":"047de197-2c2d-4c00-8353-d2fc116560b1"}}
```

Follow that protocol for cursors, expiry and previews. Refresh detail and
restart discovery on changed evidence. A tuple grants no media access.
Visit and journal photos are online only. Discard at presentation end and
never substitute a downloaded Trip image. Keep ordinary facts usable if
photos fail. A Notes edit alone can leave the journal version unchanged.

## Current Trip Progress

Use the current My Trips search result (`GET /api/trips/search` fields
`id` and `tripInstanceId`). Both UUIDs are required. No history page or
photo header is needed.

```http
POST /api/mobile/visits/v1/progress
Authorization: Bearer <token>
Content-Type: application/json

{"tripId":"11111111-1111-4111-8111-111111111111","tripInstanceId":"22222222-2222-4222-8222-222222222222"}
```

A second stay at the same Place increases its count to two. The other
Place has no stays, so one of two Places is visited.

```json
{
  "contract":"owner-visits-1","subjectId":"account",
  "tripId":"11111111-1111-4111-8111-111111111111",
  "tripInstanceId":"22222222-2222-4222-8222-222222222222",
  "totalPlaces":2,"visitedPlaces":1,"percentVisited":50,
  "placesComplete":true,
  "places":[
    {"placeId":"33333333-3333-4333-8333-333333333333","placeInstanceId":"44444444-4444-4444-8444-444444444444","visitCount":2},
    {"placeId":"55555555-5555-4555-8555-555555555555","placeInstanceId":"66666666-6666-4666-8666-666666666666","visitCount":0}
  ]
}
```

All current Regions count, including Unassigned. Every linked owner stay
counts, including open and backfilled stays. An unlinked stay remains in
history even if its recorded Trip pair matches. It earns no credit.
Use the server's one-decimal Web calculation. For example, 15 of 40 is
37.5%. A small positive fraction can round to zero.

These response fragments keep the same envelope and root identity.
An empty Trip returns

```json
{"totalPlaces":0,"visitedPlaces":0,"percentVisited":0,"placesComplete":true,"places":[]}
```

Through 25,000 Places expect every entry in ascending Place UUID order.
Above that limit show the full server totals and explain that badges are
unavailable. Never synthesize zeros or apply a partial list.

```json
{"totalPlaces":25001,"visitedPlaces":12500,"percentVisited":50,"placesComplete":false,"places":null}
```

### Match the downloaded plan

Before showing badges verify the session, requested root pair and
[marked owner Planning graph](mobile-owner-photos.md#establish-trip-membership).
Match the root's `photoInstanceId` to `tripInstanceId`. Require a complete
list with exactly `totalPlaces` distinct IDs and identical membership by
Place ID and Planning `photoInstanceId` (returned as `placeInstanceId`).
For example, after replacement the first entry could become

```json
{"placeId":"33333333-3333-4333-8333-333333333333","placeInstanceId":"77777777-7777-4777-8777-777777777777","visitCount":0}
```

Discard the old badge even if every ID and the aggregate totals still
match. A historical `placeId` alone cannot select a current Place. With
pending local changes or an outdated or unverifiable graph, withhold
badges and label verified totals **Server Progress** separately. Refresh
through normal Planning when safe. Preserve unsaved edits.

After corrections, deletion, reconnect, foreground or explicit refresh,
reload visible Progress alongside the independent history and selection
reads below. Deleting the last linked stay clears that Place's credit.
A wrong Trip lifetime, deleted, missing or foreign Trip returns HTTP 404

```json
{"contract":"owner-visits-1","code":"target_unavailable"}
```

Clear the affected overlay and refresh My Trips. Never retry by UUID alone
or silently select a replacement. An unmarked 404 or HTML on an older
server leaves Progress unsupported. Retain other supported features.
A failed refresh leaves current credit unknown. Never infer it from
downloaded pages or present it as a historical percentage.

## Coverage, recovery and isolation

- A complete page covers its requested slice at one read. Only an empty
  first page proves no matches then. An empty later page means exhaustion.
  A contiguous traversal from page one through the end covers matches
  under unchanged data. Concurrent changes can silently skip rows.
  Gaps, failed or outstanding pages leave coverage incomplete.
- On foreground, reconnect, refresh or detected change, restart filtered
  page one even without a selection or recent event. Invalidate old tails
  and late replies. Restore the visible range and anchor where valid.
  Deduplicate by server, subject, Visit ID and lifetime. Keep unverified
  same-session facts visibly stale or unavailable. Never announce historical
  arrivals or change Active Trip.
- Independently reopen the selected lifetime, including on map return.
  Show corrected facts even if the stay moved outside the filters or closed.
  Preserve valid camera state. On a marked 404
  `{"contract":"owner-visits-1","code":"target_unavailable"}`, clear that
  selection and media, refresh affected lists and counts, and never retry
  by ID alone. Missing, foreign, deleted and replaced stays look identical.
- All responses are private and no-store. Fence requests and clear private
  views, media and map context on denial, sign-out or server/account change.
  Keep no new durable Visit store. Older servers may give an unmarked 404,
  HTML or an incompatible shape. Show unsupported history and retain
  existing supported features. Neither these replies nor empty recent
  polling establish historical absence.

Application errors carry `contract` and `code`. Handle 400 `invalid_request`,
401 `unauthorized`, 403 `forbidden`, 413 `request_too_large` above 262,144
request bytes and 415 `unsupported_media_type`. Respect `Retry-After` on
429/503 `busy`. Preparation has a 30-second budget. On 503 `unavailable`
or transport failure offer retry and keep coverage unknown.
