---
title: Mobile owner Schedule
---

# Mobile owner Schedule

For [#1082](https://github.com/stef-k/Wayfarer/issues/1082), send one
`Authorization: Bearer <token>` header over HTTPS. Both reads use POST with
UTF-8 `application/json` and return private, no-store JSON. Keep selections
and search out of URLs and logs. Cookies confer no access, even to public
Trips. Request bodies are limited to 262144 bytes. Use exact camel case and
nonzero UUIDs. Unknown, repeated or mistyped request members fail.

## Browse the visible month

`POST /api/trips/planning/schedule/v1`

```json
{"from":"2027-06-01","to":"2027-06-30","tripIds":[],"search":null,"page":1}
```

Supply both inclusive civil dates (0001–9999, ordered) and an array.
An empty array selects all owned Trips including undownloaded ones.
Use the distinct intersection with ownership for any nonempty list.
For the picker, page through unfiltered My Trips and filter names locally.
A missing choice stays unavailable. If the last custom choice is lost,
show no matches locally and never issue the All request.

A one-result page might look like this.

```json
{
  "contract":"owner-schedule-1","subjectId":"account","zoneRulesVersion":"TZDB: 2026e (mapping: 49)",
  "photoHints":"owner-photos-1",
  "targets":[{
    "tripId":"ea11c442-2f32-4e15-8503-883578b9fb31",
    "tripInstanceId":"34882c94-8a64-4904-b0f4-ea297ab563ec",
    "tripName":"Harbour","type":"place","name":"Museum",
    "id":"45dbf86d-dacc-41f0-a892-bc5fc344eccd",
    "details":{"regionId":"deb8d87d-a875-40b5-b68c-8cb94dbdeb0e","regionName":"Old Town","regionOrder":1},
    "entries":[{"index":1,"item":{
      "entry":{"id":"ad9f4789-1556-4423-a4e0-fcb848270402","when":{"form":"at","value":{"precision":"dateTime","local":"2027-06-12T23:30"}},"allocationMinutes":90},
      "continuous":true,"ambiguous":false,"derivedEnd":{"precision":"dateTime","local":"2027-06-13T01:00"}
    }}],
    "photoHint":{"instance":"c72df05e-8436-4d3a-8c76-3d795913356a","gallery":true,"cover":false}
  }],"nextPage":null
}
```

For no matches the same envelope has `"targets":[],"nextPage":null`.
For a dense month follow `"nextPage":2` with the identical body and
`"page":2`. Page defaults to 1 (positive Int32). Each page holds up to
12 whole matching targets in trip, region, place, area, segment order,
then ascending target UUID within each kind. Transport order differs
from agenda order. See [shared grouping](trip-planning.md#private-trip-schedule-and-offline-grouping-1079).
Treat ranks as optional where the source permits null. Trip details are
empty. Regions carry displayOrder, shadow and viewerMissing. Places and
Areas carry displayOrder and parent identity, name and order. Places
add iconName and markerColor, Areas add viewerMissing. Omitted
viewerMissing means false. Keep hidden rows readable without opening.
Segments have optional title in name, displayOrder, mode,
estimatedDistanceKm, minutes and ordered anchors with null placeholders.

Intersect precise endpoints and supported continuous interiors, including
carry-in. Month anchors such as `{"precision":"month","local":"2027-06"}`
belong in June's collection even for a day request. Preserve the month
on reveal. Include relevant flexible dates. Add `"includeLoose":true`
(default false) for separate undated and unplanned collections.
Only genuinely absent Planning produces `"entries":[]`. Preserve original
zero-based indices and typed format-1 facts including zero, diagnostics,
selected offsets, ambiguity and derived ends. Never expand one overnight
visit into separate identities.

## Search and abbreviated text

For example send
`{"from":"2027-02-28","to":"2027-03-01","tripIds":[],"search":" φώς "}`.
Trim the query, canonically decompose both sides (NFD), discard Mn, Mc
and Me by Unicode scalar, lowercase invariantly and map ς to σ. Match a
substring within one complete field before preview and paging. Kotlin
clients should iterate code points and use simple locale-independent
lowercase. Apply to complete local values offline and for pending changes.

| Input | Expected membership |
|---|---|
| ΦΩΣ, φώς, φώς, or U+00A0 followed by φώ U+1D165 ς without internal spaces | All fold to φωσ. A label hit on visit two alone returns index 1. |
| Whitespace or only U+0301 | No restriction |
| Crete | All relevant activities of Trip Crete, or independent stored names, titles, labels, modes or journeys containing Crete |
| walk | Segment with that mode even without title |
| B → A | Ordered A, null, B, A matches after removing placeholders and joining with space, arrow, space |
| Unlinked end, translated aliases, display suffixes, Notes or Check-only text | No match from those sources. Stored Unassigned Places remains searchable. A parent name alone does not select children. |
| Harbour after 199 α and 🚢 | Match even though the displayed name ends before the ship |

Each display string uses at most 200 UTF-16 units without splitting a
surrogate pair. Planning labels already fit and remain intact. For a long
name expect `"shortened":["name"]` and `"textMatch":{"name":"…"}` where
the ellipsis represents 64 uppercase hexadecimal SHA-256 digits over
original UTF-8. Keys also include tripName, regionName, mode and
`anchors[0]` etc. Style fields iconName and markerColor have no digest.
For more than 32 positions show the first 32 and mark `anchors` itself
shortened. Its digest covers all ordered positions, concatenating a zero
byte for null or a one byte and raw 32-byte name digest otherwise.
Compare these opaque values and shortening status on both reads.
Equal prefixes with Harbour and Crete endings must fail comparison.
Neither digests nor previews establish membership or authority.

## Open the selected second visit

`POST /api/trips/planning/schedule/v1/open`

```json
{"tripId":"ea11c442-2f32-4e15-8503-883578b9fb31","tripInstanceId":"34882c94-8a64-4904-b0f4-ea297ab563ec","type":"place","id":"45dbf86d-dacc-41f0-a892-bc5fc344eccd","entryId":"ad9f4789-1556-4423-a4e0-fcb848270402"}
```

All keys required. Trip targets repeat tripId as id. Send explicit
`"entryId":null` only for unplanned. A 200 repeats contract, subjectId,
tripInstanceId and optional photoHints at root, with the full owner
`trip`, `planning` and one `target` like the card above containing just
the selected item at its current index. Qualify that snapshot and check
target membership, index and facts against it. Fence by server, account,
session generation and selection. Require exact subject, root lifetime,
typed ID and occurrence. Compare all saved entry facts, raw names, parent
ID and name, shadow and eligibility, mode, distance, minutes, ordered
journey and applicable equality evidence. Ignore ranks, styling, imagery,
unrelated entries and public freshness.

If visit one disappears, index 0 with the same second UUID can still
open. A changed allocation of 60 instead of 90 returns 200 but needs
refresh and reselection. Recheck the intended June 13 reveal, endpoint,
month or loose collection using current server facts. Never switch days
or namesakes. A native rebuild retaining the root and matching typed keys
can still agree. A new root lifetime, missing entry or hidden target
gives 409 `{"code":"selection_stale"}`. Missing or foreign roots give
404 `{"code":"destination_unavailable"}`. Neither authorizes navigation
or proves withdrawal of a download.

Use this same qualified snapshot for the reader. For example a June 12
label search may omit another entry with
`{"form":"at","value":{"precision":"dateTime","local":"2027-06-12T23:30","zone":"Europe/Athens"}}`
and allocationMinutes 90. Apply G11-A2 to that other entry from Planning,
showing its June 13 agenda through 01:00 and correct Map destination.
Use elapsed zoned minutes, preserve selected offsets and diagnostics.
With incompatible rules keep anchors and allocation visible with explicit
uncertainty and incomplete coverage. Never mix in earlier pages. Preserve
Map, guidance, drafts and Active Trip. Restore period, filters, highlight,
scroll and focus on return. Reuse a download only after current agreement.

## Compatibility and recovery

- Require 200 JSON, the exact marker and a valid complete shape on each
  read. Ignore compatible additions. A missing route (generic 404/405),
  HTML or unsupported marker gives no capability proof. Offer update or
  connection guidance and explicit downloads-only mode. No cookie,
  public, stream or bulk-download fallback.
- 400 invalid request, 413 too large, 415 unsupported media, 401 lost
  authority, 429/503 capacity (honor Retry-After) or temporary 5xx are
  distinct. Discard failed, malformed or interrupted responses entirely.
  Retain earlier valid pages as incomplete and retry just the failed
  page while current. Never navigate on failed open. Each page is fresh.
  Deduplicate by root lifetime, type, target and entry or unplanned status.
  Edits can shift pages. Restart on conflicting facts, known changes or
  explicit refresh. Discard obsolete generations.
- Negotiate `photoHints:"owner-photos-1"` independently on each response.
  Missing or unknown marker means unknown even on 200. With support,
  absence on a represented eligible object means empty. Omission of the
  object says nothing. Trip and ordinary Region allow independent gallery
  and cover flags, Place and Area gallery only, shadow and Segment neither.
  Both flags required, never both false. Bind Trip hints to root instance
  and children to that root and their own photoInstanceId in the graph.
  Require agreement throughout open. Changed child instance invalidates
  media context alone. Only visible cards request images, deduplicated
  across days, one gallery candidate then at most one independent cover.
  Follow [photo authority and retention](mobile-owner-photos.md), including
  disconnected uses. No purge or access grant follows from a calendar.

## Response measurements

The calendar buffers up to a 4 MiB delivery budget (4194304 uncompressed
JSON bytes). Preparation including lookup has a 30-second deadline.
A preparation or budget failure returns 503 before publishing a page.
Never adjust page stride or skip an expensive target. Open buffers the
ordinary full owner graph separately. The calendar limit does not apply
to that graph. [#1091](https://github.com/stef-k/Wayfarer/issues/1091)
tracks extreme authored values and full-graph costs.

Guarded PostgreSQL and TestServer produced these sample sizes. The
five-to-nine commands include bearer lookup and transaction settings.
Deep pages and sparse searches can still scan prior or unmatched rows.
A narrow read still needs full source text for matching and comparison.

| Fixture | JSON bytes | Commands |
|---|---:|---:|
| One Trip with five loose targets | 1638 | 9 |
| June page of 12 single-entry Trips among 100 | 5187 | 5 |
| Last mixed page with eight targets | 3072 | 9 |
| No matching text across 100 | 199 | 8 |
| 12 Trips × 128 zoned entries with 200 Greek letters per label | 2411651 | 5 |
| Native import with 10400000 Greek letters in a repeated endpoint, seven cards | 7758 | — |
| Same import filtered to the loop journey | 3353 | — |

The loop card itself occupied 3154 bytes. Both endpoints still matched
the full source. Measurements describe these fixtures only. Paired
Android and iOS memory, interruption, recovery and return checks remain
with WayfarerApp #136 and #164 under #1060.
