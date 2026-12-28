---
title: Public Trip downloads
---

# Public Trip downloads

A successful acquisition lets the signed-in traveller keep a permanent read-only
snapshot until they remove it. Only a deliberate Download or Refresh asks the
server for current permission. The server stores no download record and sends no
recall or expiry. This is the backend contract for [#1108](https://github.com/stef-k/Wayfarer/issues/1108).
[WayfarerApp #133](https://github.com/stef-k/WayfarerApp/issues/133) owns client support.

## Select and acquire

Read `GET /api/trips/{id}` normally. On a public 200 keep the single
`X-Wayfarer-Offline-Source` header with that reader selection. Viewing remains
anonymous and grants no storage rights. Ignore catalogue ownership hints.
For Refresh use the value stored with the saved copy.

Send `GET /api/trips/{id}/offline` to the same verified HTTPS deployment.
Keep the full deployment identity, including the exact case of any path
already retained by the client. Dropping a path can change the destination and mix
account data. This isolation rule does not imply support for hosting Wayfarer
[under a path prefix](../self-hosting/index.md#choose-a-public-address).

Use a nonzero UUID, no query string, the selected
source header and exactly one `Authorization: Bearer <token>`. Use one nonempty
token without whitespace or commas. Never follow redirects. Cookies cannot
grant access. A conflicting authenticated identity fails the request.

Treat the selector as opaque. It consists of 64 lowercase hex characters.
The server hashes UTF-8 `wayfarer-offline-1\n{tripId}\n{tripInstanceId}\n{ownerId}`
with SHA-256, literal LF separators, lowercase D-format UUIDs and the exact stored
owner ID. The lifetime and owner ID stay private. Edits and author display name
changes retain the selector. A replacement or change of owner requires reopening
the public Trip and making a separate download. Never retarget a saved copy.

The requester and the different author must both be active. The server checks
the original credential, lifetime, visibility and explicit grant under locks,
then reads one Repeatable Read graph and buffers the complete result. It
confirms authority before releasing the transaction and sending bytes. A later
withdrawal affects future acquisitions only. The 30-second preparation budget
includes database waits, projection and serialization. Client disconnects cancel
work. No provider lookup, image warming, range delivery or cache validators.

## Admit one complete response

Require `Cache-Control: private, no-store`, UTF-8 `application/json` and a
complete transfer. Validate exact case, required members, types, nested JSON,
identity and rights before committing. Reject duplicate keys. Persist only the
specified fields. The 200 envelope has six members.

| Member | Required content |
|---|---|
| `contract` | `public-trip-offline-1` |
| `subjectId` | Stable signed-in account ID matching the paired session |
| `source` | Exact requested header value |
| `author` | Author display name at capture, empty if absent |
| `mediaOmitted` | True for omitted authored covers or embedded images only |
| `trip` | Complete `ApiTripDto` with the requested `id`, `isPublic: true`, `contributionPolicy` of `CC-BY-4.0` or `CC0-1.0` and ordered `credits` |

Keep the full public detail field names, explicit nulls, empty arrays, typed IDs,
parentage, display orders and sequence. Preserve the full name, tags including IDs
and slugs, independent viewport components and informational `updatedAt`.
Retain unassigned Places, icons, colours, nullable WGS84 longitude/latitude pairs
and every ring of each Area Polygon in the `geometryGeoJson` string. Ordinary
addresses survive. Enriched addresses require an instant and persistent Geoapify
or permanent Mapbox storage. Unqualified tuples lose the address and metadata.

Sanitized Notes retain safe text and formatting across Trip, Region, Place,
Area and Segment. Both `coverImageUrl` and `liveCoverPreviewUrl` are null on
Trip and Region. Exclude images, image-only links, credentials, private and live
photo links. Private attachments never affect the omission flag. Exclude photo
hints and proofs, Planning, Schedule, Visits, Progress, raw lifetimes, private
origins, editor state, source account identifiers and provider secrets.

Show the captured author, full title, deployment, Trip ID and contribution licence
separately from up to 32 inherited records. Public detail and acquisition include
all seven members on each credit, even when null. Preserve `contributor`,
`sourceTitle`, `licence`, `licenceUrl`, `notices`, `modifications` and `sourceUrl`.
At least one of contributor and source title must be readable. Distinguish null
from empty text, preserve unfamiliar terms and show credits safely offline.
CC0 leaves inherited obligations intact. Never fill gaps from the current author.

## Saved routes

Retain titles, modes, profiles, nullable endpoints, loops, alternatives and
ordered waypoint IDs, positions and nullable vertex indices. The `routeJson`
string can contain a LineString or be null. `hasCustomRoute` distinguishes a
saved line from a fallback chain. Keep distance in km, fractional minutes,
exact ticks and Automatic or Manual intent without recalculation.

Ordinary routes have null provenance. Provider evidence requires a saved valid
custom line, `geoapify`, `persistent`, readable attribution and a supported
mapping if present. Preserve the historical profile, configuration ID and
version, generation time, mapping and terms. `routeInstructionsJson` is null
or a string containing a JSON array, including `"[]"`. A decoded example follows.

```json
[{"Text":"Continue","Type":"walk","FromIndex":0,"ToIndex":2,"DistanceMetres":14.5,"DurationSeconds":10},
 {"Text":"Turn left","Type":"turn","FromIndex":2,"ToIndex":3,"DistanceMetres":8,"DurationSeconds":6}]
```

Check the original array before defaults, conversion or leg selection. Require
exactly those six PascalCase members once each, strings of at most 500 and 80
UTF-16 units respectively, integer indices and finite nonnegative measurements.
Limit the decoded string to 65,535 UTF-16 units. Require
`0 <= FromIndex <= ToIndex < vertex count` and each next start at or beyond
the previous end. Point cues, gaps and shared endpoints are valid. Overlap or
unknown payload invalidates the entire snapshot.

Start requires the existing direction, anchor, leg and attribution checks.
Geoapify guidance needs “Powered by Geoapify” then “© OpenStreetMap contributors”
with the App's verified links. Display other permitted historical terms and
routes without Start. Never invent cues or assume tile coverage, new routing
rights or a separately saved Directions result.

## Failures and local ownership

Only a private, matching 404 with **exactly** `contract`, `subjectId`, `tripId`,
`source` and `code` set to `source_unavailable` confirms current refusal.
Check the same contract marker, subject, requested UUID and original selector.
Own, private, missing, replaced, deleted, inactive, view-only, legacy and
unknown grants yield the same refusal. Keep the copy and allow a later retry.

| Status | Meaning |
|---|---|
| 400 `invalid_request` | Empty UUID, query options, missing, repeated or malformed source |
| 401 `unauthorized` | Recover the active account and credential |
| 409 `source_changed` | Acquisition conflict, retry deliberately |
| 422 `snapshot_unavailable` | Content cannot transfer safely and completely |
| 503 `unavailable` | Temporary preparation failure, retry later |
| 429 or 503 with `Retry-After: 5` | Existing admission overload, respect the retry delay |

Apart from admission and confirmed refusal, the listed errors contain only
`code`. Missing selectors, generic 404/405, HTML, redirects, incomplete replies
and unknown contracts leave support unverified. Offer retry or upgrade guidance.
Never substitute viewer bytes, owner APIs, Web files or Clone.

Stage off the UI thread, check capacity including journal and recording reserves,
and count decoded bytes. Commit the validated graph, source, author, terms,
omissions, receipt time and version atomically under the same protected account,
deployment, download kind, Trip ID and source. Fence late results by session,
connectivity, action and expected version. Failure preserves the previous copy
and saved time. Hide it on account changes. Reopen locally after restart without
starting GPS. Withdrawal leaves eligible guidance intact. Refresh keeps the
active path and credits frozen. Confirm removal of the exact reviewed version,
retire pending requests and unload that copy alone.
