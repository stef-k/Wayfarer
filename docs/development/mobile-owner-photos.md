---
title: Mobile owner photos
---

# Mobile owner photos

[#1087](https://github.com/stef-k/Wayfarer/issues/1087) supports
Trip, Timeline Location and Visit photos. A signed-in owner can view saved private Immich photos even
on a public Trip. Web galleries, picker, settings and changes keep their
cookie requirements. Visitor images still require publication and independent
sharing checks. Keep ordinary authored cover URLs on their existing path.
Never pass a mobile preview to the image proxy, interchange or a shared cache.

## Negotiate before use

Use HTTPS and exactly one `Authorization: Bearer <token>` header. The scheme
is case-insensitive. Supply one nonempty token without whitespace or commas.
The photo endpoints ignore cookies and accept no query options. They return
`Cache-Control: private, no-store`, including on failures. HEAD returns 405.
Keep credentials, proofs and private contexts out of logs.

`GET /api/mobile/photos/v1` returns JSON like this.

```json
{"contract":"owner-photos-1","subjectId":"account","domains":["trip","location","visit"],"enabled":true}
```

Check the marker, active subject and domain. Enabled describes installation
policy. Listing remains available during outages and on disabled installations.
Capability, owner context and listing make zero provider requests.

| Pairing | Client behavior |
|---|---|
| Existing client and updated server | Ordinary Planning, recent Visits and history retain their wire shapes and status codes. Existing personal exports omit live photo uses. |
| Updated client and older server | Missing route, domain or marker, HTML or incompatible shape gives no usable photo contract. Keep core data and ordinary permitted imagery. Never use cookies, visitor impersonation or direct Immich access as fallback. |
| Updated client and Trip support | Negotiate, read complete owner context, list each needed slot and request its images individually. Errors leave membership unknown. |
| Updated client and Location support | Select an owned stop through history detail and request attached images on demand while online. A Trip-only server leaves the Timeline usable without photos. |
| Updated client and Visit support | Open attached journal photos online with both Visit generations. Missing support or a partial list leaves Visit data usable and gives no evidence of removal. |

Roll out server support first. [WayfarerApp #164](https://github.com/stef-k/WayfarerApp/issues/164)
owns protected downloads and browsing storage. [#1060](https://github.com/stef-k/Wayfarer/issues/1060)
requires paired Android and iOS checks at pinned revisions, including offline
restart, storage pressure, account changes, interrupted refresh and late replies.
[Schedule pages and exact open](mobile-owner-schedule.md) negotiate
`photoHints` separately on each read. A missing marker leaves attachment
state unknown. Reconcile downloads only through full owner discovery. Device qualification remains open.
Use [saved Visit history](mobile-owner-visits.md) for historical selection. Public acquisition remains separate.

## Establish Trip membership

Send `X-Wayfarer-Photo-Context: 1` once on the full owner
`GET /api/trips/{id}/planning`. A conflicting cookie identity fails with 401.
Require both response headers, including when interpreting errors.

```http
X-Wayfarer-Photo-Context: 1
X-Wayfarer-Photo-Contract: owner-photos-1
```

In `trip`, read `photoInstanceId` on the root, ordinary Regions, Places and
Areas. Only targets with saved uses have a `photoHint`, for example
`{"instance":"<same UUID>","gallery":true,"cover":false}`. Both flags count
saved attachments even if disconnected. Segments and the Unassigned Places
Region have neither field. Its saved Places remain eligible. The structure
comparison projection omits enrichment and markers. Only a complete marked
graph can establish a missing target or absent slot. Ignore filtered calendars
and interrupted reads for that purpose.

`POST /api/mobile/photos/v1/list` is a read query. Use UTF-8 application/json,
exact keys, no duplicates or extras, and nonzero hyphenated UUIDs. Example
with abbreviated UUIDs for readability follows.

```json
{"subjectId":"account","target":{"kind":"region","id":"R","instance":"RI","tripId":"T","tripInstance":"TI"}}
```

Use `trip`, `region`, `place` or `area` for galleries and `trip-cover` or
`region-cover` for independent Immich covers. Both root kinds repeat the Trip
ID and lifetime as the target ID and lifetime. An authored cover leaves the
Immich slot empty. A successful response echoes the subject and typed target.

```json
{
  "contract":"owner-photos-1",
  "subjectId":"account",
  "target":{"kind":"region","id":"R","instance":"RI","tripId":"T","tripInstance":"TI"},
  "items":[
    {"useId":"U","state":"candidate","reference":"opaque"},
    {"useId":"V","state":"unavailable","reference":null},
    {"useId":"W","state":"retired","reference":null}
  ],
  "next":null
}
```

Keep saved order, up to 30 gallery uses or one cover. Only a successful
complete list with empty items and null next certifies an empty list.
A candidate needs live verification. Unavailable preserves existing copies.
Retired confirms deliberate disconnection or replacement of that connection.
Remove all sizes for just that use from both storage classes. Reconnection
after disconnect creates a new connection. Same-account credential renewal
on the same endpoint preserves uses but requires fresh proofs.

## Open photos for a Timeline Location

Require the `location` domain and current User role. Select the stop through
owner detail with its required viewer zone and exactly one opt-in header.

```http
GET /api/location/history/123?viewerZone=Europe%2FAthens
Authorization: Bearer <token>
X-Wayfarer-Photo-Context: 1
```

Check the returned subject and record ID. Use the root `photoInstanceId`
(Location lifetime) and `photoVersion` (position version) from this same
response. A conflicting cookie identity or cookie alone fails with 401.
No generations appear in ordinary responses, collections or public data.
History retains its own error format. Send the following body to
`POST /api/mobile/photos/v1/list` as JSON with the same bearer.

```json
{"subjectId":"account","target":{"kind":"location","id":123,"instance":"80f81759-74f9-41e6-bc87-5bf698171cb0","version":"047de197-2c2d-4c00-8353-d2fc116560b1"}}
```

The response echoes that subject and target. Each item contains only
`useId` (placement revision), `state` and `reference`. Attached manual photos
qualify even without GPS. Suggestions, dismissals and detached uses are absent.
A disconnected or mismatched connection yields `unavailable` and a null
reference. Request a candidate with its five-minute reference, for example

```http
GET /api/mobile/photos/v1/preview
Authorization: Bearer <token>
X-Wayfarer-Photo-Reference: <reference>
X-Wayfarer-Photo-Size: preview
```

Never send the Trip confirmation header for a Location. It returns 400.
Owner access grants no visitor rights. Public Location eligibility and
individual photo sharing and eligibility are checked independently, including
on previously used visitor URLs.

## Open photos for a saved Visit

Require the `visit` domain and current User membership. For recent activity use

```http
GET /api/mobile/visits/recent?since=60
Authorization: Bearer <token>
X-Wayfarer-Photo-Context: 1
```

The same last-seen window applies (30 seconds by default, clamped to 1–300).
Each event adds `photoInstanceId` (JournalLifetime) and `photoVersion`
(JournalVersion) alongside `visitId`. Ordinary polling and SSE omit both.
Copy these three fields together into a private discovery request.

```http
POST /api/mobile/photos/v1/list
Authorization: Bearer <token>
Content-Type: application/json

{"subjectId":"account","target":{"kind":"visit","id":"81ab9200-171a-4f34-996d-e64773934393","instance":"80f81759-74f9-41e6-bc87-5bf698171cb0","version":"047de197-2c2d-4c00-8353-d2fc116560b1"}}
```

Use the same item shape and preview GET shown above with this Visit's own
reference. Trip confirmation returns 400. Only deliberate attachments count.
Repeated stays at one Place have independent lists. Open and unlinked saved
Visits qualify at any age. Use [exact opening](mobile-owner-visits.md#reopen-one-selection)
to refresh the Visit ID and both generations together after corrections.
Recent polling, Place identity and progress cannot supply that history.
The routed backend test follows history through open to discovery. Paired Android
and iOS history-to-photo journeys remain required under #1060.

Owner access requires no publication. Show Visit Progress and Show Journal
Photos remain independent. A public Trip's flat journal gallery still needs
current individual approval and applicable privacy checks or reviewed
exceptions. The gallery discloses no Visit history.

## Continue or restart Location and Visit lists

Each page reads the parent and up to 31 placements in a fresh local snapshot.
Results contain at most 30 items in ascending PostgreSQL UUID order. Repeat
the same body with top-level `"cursor":"<next>"` while `next` is non-null.
This separate five-minute proof binds the subject, exact target, generations
and last returned revision. Only a successful first page with no items and
null `next` proves emptiness. An interruption leaves coverage unknown.

Concurrent edits can move uses across a page boundary. Deduplicate by scoped
`useId` within one refresh only. Restart from fresh detail and page one on
changes, expiry or refresh. A correction can retain a placement with new
evidence. A move, removal or replacement invalidates the previous use.
Never carry a selection across lifetimes on the strength of the ID.

**Online only.** Discard Timeline and Visit images when presentation ends or authority
is lost. Reauthorize on foreground return, reference expiry and refresh.
Never save Timeline or journal photos offline or substitute a downloaded Trip copy of
the same image. Leave ordinary Visits, history and Notes readable during outages.

## Retrieve or confirm

Send `GET /api/mobile/photos/v1/preview` with exactly one
`X-Wayfarer-Photo-Reference` and one `X-Wayfarer-Photo-Size`. The unpadded
base64url reference lasts five minutes and covers any size for one use.
The server checks ownership, active credential, lifetimes, saved revision,
connection and policy before releasing the result. It reads owned IMAGE
metadata before and after the unedited Immich preview, verifies the approved
digest and never requests originals. No provider work runs under final locks.

| Size | Maximum box | JPEG quality |
|---|---|---|
| thumbnail | 320 × 320 | 75 |
| preview | 800 × 800 | 82 |
| detail | 1280 × 1280 | 86 |

A successful ordinary read returns 200 image/jpeg with the size echoed,
preserving aspect ratio without enlargement. Range and validators are ignored.
For an intact retained Trip detail only, add `X-Wayfarer-Photo-Check: 1`. A match
still costs two metadata reads and one preview transfer upstream. It skips
decoding and normalization and returns 204 with the detail header and zero
body bytes. A lost file needs an ordinary request.

List limits are 16 KiB input and 160 KiB output. Opaque values are bounded
to 4096 ASCII bytes. Local capability and listing preparation have five seconds.
Preview preparation has twenty seconds including admission, four concurrent
reads per subject and twelve total. Transport has twelve slots and six seconds
per call. Preview input is capped at 8 MiB and JPEG output at 2 MiB.

## Reconcile a saved Trip

Isolate storage by server, account, Trip and target IDs and lifetimes, slot,
use ID and size. Exclude private derivatives from backups and exports. Keep
pending local edits independent. Download every eligible detail automatically
for an explicit owner Trip. Protect those copies from expiry and browsing
eviction. Report storage and incomplete downloads while keeping the Trip
usable. Browsing may retain only requested sizes in its separate cache.
A larger image can serve a smaller display for the same use.

On reconnect, reacquire full context and re-list relevant nonempty slots even
when flags match. Compare ordered use IDs. Reorder alone preserves copies.
Check each intact candidate detail once per refresh with a fresh proof.
Fetch missing or replacement download details normally. Resume partial work
from fresh context. Remove confirmed losses only within the affected scope.
Public unsharing alone preserves owner access. Discard old-session replies.
Hide prior content when switching accounts or servers and purge a removed
account. Release a removed download without deleting independent uses.

## Mobile photo errors

Errors carry one JSON field, for example `{"code":"refresh_required"}`.

| Status and code | Meaning and response |
|---|---|
| 400 invalid_request, 413 request_too_large, 415 unsupported_media_type | Correct syntax, size or content type. |
| 401 unauthorized | Suspend private display. Preserve copies and reconfirm the bearer for the same subject without cookies. |
| 403 forbidden | Current User membership is required for Location and Visit photos. Keep independent Trip access. |
| 404 target_unavailable | Missing and foreign targets are indistinguishable. Only a recognized marked owner Planning 404 retires that Trip's photos. Withhold a list or preview target pending fresh context and discovery. |
| 409 refresh_required | Discard expired or stale proofs and rediscover. Never transfer authority across lifetimes. |
| 409 preview_changed | Retire the representation for that use pending Web reselection. Requires a complete changed HTTP 200 image, isolated validation and successful final checks. |
| 503 preview_unavailable | Missing, partial, malformed, unverifiable or unavailable provider evidence. Preserve prior Trip copies labelled as saved. |
| 429 busy or 503 busy | Caller or global capacity. Respect Retry-After of five seconds. |
| 503 unavailable | Local fault or preparation budget exhausted. No deletion evidence. |
