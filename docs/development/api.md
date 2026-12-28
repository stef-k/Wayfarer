---
title: API and SSE
---

# API and SSE

Wayfarer's API is implemented by the controllers under `Areas/Api/Controllers/`. It serves the web application, the Vue Trip Editor, integrations and the separate mobile client. Treat the live controllers and DTOs as the contract; this page groups the current surface by responsibility rather than duplicating every action signature.

Development exposes Swagger UI at `/swagger`. Swagger is not enabled by the normal Production middleware path.

Optional profile-photo owner/Group/public-Trip routes, mutation preconditions,
cache policy and client recovery are specified in [Profile photos](profile-photos.md).
The separate cookie-only gallery and revocable visitor routes are described in
[Immich Trip photos](trip-photos.md). For bearer discovery, opted-in Planning,
online Timeline and Visit photos, private gallery and cover delivery, Trip confirmation and older-server
fallback see [Mobile owner photos](mobile-owner-photos.md).

For [saved Visit photos](mobile-owner-photos.md#open-photos-for-a-saved-visit),
send `X-Wayfarer-Photo-Context: 1` on bearer `GET /api/mobile/visits/recent`.
Only this opt-in adds journal generations to events. The feed retains its
300-second maximum. For [saved Visit history and exact selection](mobile-owner-visits.md),
use bearer JSON `POST /api/mobile/visits/v1/history` and
`POST /api/mobile/visits/v1/open` at any age. Both include journal generations.
For [current owner Progress](mobile-owner-visits.md#current-trip-progress),
send both `tripId` and `tripInstanceId` to bearer JSON
`POST /api/mobile/visits/v1/progress`. Read full totals independently of
history and lifetime-bound Place counts through 25,000 Places.

For [mobile owner Schedule](mobile-owner-schedule.md), use bearer JSON
`POST /api/trips/planning/schedule/v1` for one date-range page and
`POST /api/trips/planning/schedule/v1/open` for a current owner graph
and exact occurrence. The Web stream remains cookie-only.

## Authentication modes

Wayfarer has three API access patterns:

- **Cookie Identity**: browser requests authenticated by ASP.NET Core Identity. `[Authorize]`/role policies and normal MVC ownership checks apply.
- **API token/bearer**: integration and mobile endpoints resolve the `Authorization` value through the request-scoped `IncomingApiTokenResolver`. Current Wayfarer tokens are generated once for the user, stored as SHA-256 hashes and require an active account.
- **Dual cookie/token endpoints**: selected legacy/general API actions can resolve the active cookie user first and otherwise fall back to an API token. The endpoint still owns resource/role checks.

`api/mobile/*` controllers use the shared incoming token authority, normally via the mobile token accessor, and are bearer/API-token paths. They do not create an ASP.NET authentication principal merely from the token.

### Active Trip selection

Bearer clients discover the account via `GET /api/mobile/me` and the owned Trip
pair (`id`, `tripInstanceId`) via `GET /api/trips/search`. Read the current
`{revision, trip}` from `GET /api/trips/active`. Freeze the UTF-8 JSON bytes of
`{"expectedRevision":"…","trip":{"id":"…","tripInstanceId":"…"}}`, or supply
`"trip":null` to clear. POST those bytes to `/api/trips/active/operations`.
Check the returned digest and persist the permit and bytes before sending PUT
to `/api/trips/active` with the same bytes and `X-Wayfarer-Trip-Attempt` proof.

Recover using that proof at `GET /api/trips/active/operations/{operationId}`.
Match both the operation ID and digest. A retained receipt describes that
operation's commit. Refresh current state independently after settlement.
Keep pending attempts scoped to server origin and account. My Trips uses the
same service at `/api/web/trips/active` with a current cookie and antiforgery
on writes. The [wire contract and digest vector](https://github.com/stef-k/Wayfarer/issues/1030)
describe refusal, replay, expiry, retention and retirement.

### Acquire and replace a connection token

Users obtain the canonical incoming credential through
[Settings → Connect apps](../user/connect-apps.md#get-a-connection-token). This is
a User-role **cookie Identity** surface, with an active database owner, HTTPS and
MVC antiforgery; a bearer header cannot authorize credential issuance. GET shows
only safe metadata. Create returns 201, Replace returns 200, and a stale/competing
state returns 409 without a secret. Replacement checks the observed row ID and
issuance timestamp atomically and invalidates the previous canonical verifier.

The successful JSON contains only `token`, `tokenId` and `issuedAt`. Plaintext is
revealed once after commit, never recovered from storage. Page/response outcomes
are no-store; Done/navigation clears browser token and QR state without revocation.
If the response is lost, refresh safe status and require another explicit replacement;
do not automatically retry credential POSTs. Existing extra administrative tokens
remain separate from this single-credential User workflow.

### Prove the current bearer account

`GET /api/mobile/me` is the additive account-proof contract for successor clients
(#844). Send exactly one `Authorization: Bearer <connection-token>` header to the
verified, trusted HTTPS server origin. The scheme is case-insensitive; cookie
sessions and arbitrary authorization schemes cannot authorize this route. It uses
the same stored hash/legacy incoming-token matching and active-account checks as
existing mobile APIs, with a fresh lookup on each HTTP request.

Success is HTTP 200 with `Content-Type: application/json` and exactly:

~~~json
{ "userId": "<ApplicationUser.Id>" }
~~~

Treat `userId` as an opaque, case-sensitive string scoped to the verified server
origin/instance. Two valid tokens for the same active account return the same ID;
different accounts return different IDs. No username, display name, email, roles,
token value/hash, token metadata or other profile fields are returned. This is a
read-only proof: it does not ingest locations, update last-use counters, rotate
credentials, invoke visits/providers or broadcast SSE. Existing infrastructure
still performs request logging, bounded lookup admission and database reads.

| Outcome | HTTP contract | Consumer interpretation |
| --- | --- | --- |
| Missing, malformed, invalid, revoked token; inactive/deleted account; cookie only | 401 JSON `{"message":"Invalid or missing API token."}`, no login redirect | No bearer account proof |
| Per-IP / global lookup capacity exhausted | 429 / 503 JSON `{"message":"API token lookup capacity exceeded."}`, `Retry-After: 5` | Temporary overload; honor retry hint, do not reject credentials |
| Store/server failure | Existing generic API 500 envelope, including `requestId` | Transient/unproved outcome; do not classify as invalid credentials |
| Cancellation / lost response | No usable proof; the existing API error boundary may emit a generic 500 if still writable | Preserve the candidate as unverified |
| Older backend without this route | Usually 404 (possibly an incompatible response) | Unsupported/unverified candidate, not invalid credentials |

Responses from the action, including authentication, overload and handled lookup
errors, carry `Cache-Control: no-store`. The endpoint adds no token/profile logging;
deployment must retain the existing HTTPS, trusted-proxy/origin and secret-safe
logging configuration. These routed server tests do not establish production
deployment, Android or iOS behavior.

This initial wire contract does not require a new API namespace, application version
or client change in published WayfarerMobile. A successor must require a successful,
well-formed account proof before committing candidate credentials or claiming
same-owner continuity. Offline, unsupported, malformed or otherwise unproved
responses must preserve existing credentials/data and hold or isolate candidate
work. Public Trip success, anonymous settings, URL equality and token hashes are
not identity proof. Account partitions, in-flight fences, atomic credential
replacement and delivery eligibility remain WayfarerApp #5 responsibilities; this
GET never authorizes transferring old work to a new account/server.

## Observation history and current presence (#855)

Check-in keeps three independent clocks: `timestamp` becomes stored UTC
`LocalTimestamp` (human final-submit time for deliberate Check In), nullable
`observedAtUtc` is the original sensor fix instant, and `Timestamp` remains server
receipt time. Ordinary `log-location` retains its capture-time and accuracy/time/
distance filtering semantics, including legitimate filtered-ping visit detection.

New clients can add `coordinateOrigin` (`sensor`, `manual-map`, or `unknown`),
`observedAtUtc` (an offset/UTC instant) and `observedAgeAtEventMs` (a nonnegative
integer representing reliable monotonic fix age at the frozen event). Omit age
when reboot or clock change makes it uncertain. These assertions are not sensor
attestation. Accuracy, provider, source and `isUserInvoked` keep their meanings;
queued automatic check-ins retain `isUserInvoked=false` and automatic SSE labels.
The check-in route does not change passive `log-location` admission thresholds.

Only affirmative sensor evidence with known age, consistent event-minus-fix age
(at declared millisecond precision), fix <= event <= receipt, and receipt-minus-fix
within the effective positive `LocationTimeThresholdMinutes` window can advance
presence. The default is five minutes. **Future/clock-skew tolerance is zero**:
no existing time contract grants drift. Clock disagreement or a disabled/nonpositive
window fails closed; it never widens freshness. This does not reject valid history
for age, accuracy, manual coordinates or missing evidence. Syntactically malformed
new JSON values use existing MVC 400 handling. Unknown bounded origin text and
negative age remain historical-only assertions.

The nullable server-owned `PresenceObservedAtUtc` records an admitted observation.
Clients and portable files cannot set it. PostgreSQL serializes postcommit current
selection; observation instant then row ID provide deterministic non-regressing
order, including equal-time fixes. A late-finishing older request cannot replace
current state. Cache entries are advisory; automatic admission queries the same
durable current selection used by both authorized Group latest adapters. Admitted
points remain last-known after aging; live styling expires from this UTC observation
clock, independently of displayed event time. All owner/public/embed and User/Manager
Group maps share that expiry rule; idle Group markers transition to last-known
without waiting for another upload and cancel expiry when removed. Existing public/Group audience and
hidden-area/delay rules still govern reads and protected SSE delivery.

Historical-only check-ins persist and acknowledge the immutable account/UUID winner,
including legacy clients and pre-migration unknown rows. They can send a non-live
owner history refresh hint, but no Group presence hint or arrival-time visit
candidate, open/update/close, cooldown or visit notification. Arrival-time Visit
location/count associations exclude them; explicit historical backfill remains
separate. Replays return the first winner without repeating effects. A successful
acknowledgement does not promise completed visit work or notification delivery.

Migration `LocationObservationEvidence` adds four nullable columns and an ordering
index, without rewriting stored rows. Native CSV/GeoJSON properties and GPX/KML
metadata retain the three raw evidence fields; absent/malformed optional import
metadata stays unknown. Imports always remain historical. Owner receipt, search,
export and database recovery retain raw evidence; shared Group/public DTOs expose
only derived presence. Coordinate/event edits clear coordinate-bound evidence and
admission. This release changes legacy live semantics and must be coordinated with
successor WayfarerApp readiness; it does not establish that old clients are retired.

## Antiforgery boundary

Browser mutations that rely on cookie Identity use MVC antiforgery, normally through `[ValidateAntiForgeryToken]`. This includes the Trip Editor mutation family and many group/invitation/backfill/browser mutations.

`POST /api/location/{id}/mutations/{baseId}/{actionId}` is the protected dual-auth boundary: `CookieFirstAntiforgeryAttribute` requires antiforgery whenever an authenticated cookie selected the request, even if a bearer header is also present. Only a successfully resolved bearer request with no selected cookie authority is token-free.

Bearer-only mobile/integration mutations do not require MVC antiforgery. Do not remove antiforgery from a browser mutation merely because a bearer path exists elsewhere.

## Route families

| Family | Current responsibility | Typical authority |
| --- | --- | --- |
| `/api/version` | Application version | anonymous |
| `/api/icons`, `/api/tags`, `/api/settings` | UI/reference data | endpoint/controller rules |
| `GET /api/activity` | shared catalog, ordered by Name, `[{id,name,description}]` | active Identity cookie first, otherwise existing opaque Bearer token; direct 401 on missing/invalid/inactive identity |
| `/api/users` | user lookup, caller/self statistics from cookie Identity claims, authenticated activity/management actions | endpoint rules; statistics use the caller's `NameIdentifier`; cookie roles and ownership for management |
| `/api/trips` | trip reads/search, public trip discovery/images and legacy trip mutations | public where explicitly exposed; otherwise token/cookie ownership |
| `/api/trips/{tripId}/editor` | Vue Trip Editor state, metadata, regions, areas, places, segments, tags, share progress and geocode search | User cookie + ownership; mutations antiforgery |
| `/api/trip-editor/{tripId}/segments/{segmentId}/route-proposals` | external route proposal generation | User cookie + ownership + antiforgery |
| `/api/location` | location ingestion, queries, edits, deletion and stats | token/cookie depending on action; ownership required |
| `GET /api/location/history`, `/history/overview`, `/history/{locationId}` | unsampled owner pages/candidate inspection, independent aggregation and complete detail | strict active-owner bearer only |
| `/api/visit`, `/api/backfill` | visit queries/mutations and visit backfill | authenticated/owned browser API |
| `/api/groups`, `/api/invitations` | group membership, visibility, location sharing and invitations | authenticated membership/role; browser mutations antiforgery |
| `GET /api/mobile/me` | minimal stable current-account proof, no writes | active bearer/API token only |
| `/api/mobile/groups` | mobile Group and membership workflows, scoped invitations and locations | bearer/API token |
| `/api/mobile/invitations` | addressed invitation inbox, sharing disclosure and responses | bearer/API token |
| `/api/mobile/visits` | mobile recent-visit recovery | bearer/API token |
| `/api/mobile/routing` | routing profiles, capability and route requests | bearer/API token |
| `/api/sse`, `/api/mobile/sse` | live/reload-hint streams | public eligibility, cookie Identity or bearer according to stream family |

The Trip Editor controller is intentionally split across `TripEditorController.cs` and partial files for areas, places, segments and tag/share-progress behavior. Add an editor endpoint to that cohesive family rather than creating an unrelated controller.

## Mobile routing geometry and instructions (#930)

`POST /api/mobile/routing/route` returns instruction `fromIndex` and `toIndex` as
zero-based, inclusive positions in the exact returned `geometry`. Each span satisfies
`0 <= fromIndex <= toIndex < geometry.length`; point/destination instructions may
have equal indices. Optional provider instructions may be absent; instruction
coverage need not partition the entire route.

Leg flattening, exact anchor restoration, anchor insertion, repeated-coordinate
removal and simplification preserve instruction boundary identity. Required
instruction vertices are retained alongside anchors, then indices are remapped
without changing instruction text, type, distance or duration. Interior boundaries
retain their coordinates; boundaries at snapped semantic anchors follow the existing
exact requested-anchor restoration contract.

The existing geometry limits remain: simplify above 1,000 coordinates, prefer 500,
never return more than 1,000, and keep deviation within 25 metres. If required
boundaries and fidelity cannot fit, return `succeeded:false`, `outcome:"invalid-response"`
without partial geometry or instructions. Already consumed provider credit remains
consumed. Trip Editor route proposals and their protected contexts use the same
remapped instructions and existing `provider-route-budget-unsatisfied` failure.

## Trip Editor Place address metadata

`PUT /api/trips/{tripId}/editor/places/{placeId}` uses the prepared, original-aware
combined contract documented in [conditional Place structure](trip-place-structure.md).
Coordinate-only intent preserves Address. Changed coordinates clear the complete
five-field enrichment tuple; unchanged coordinates retain it. Explicit Web Address
and trusted metadata choices keep their existing compatibility/replacement rules,
including consumed provider admission if domain persistence fails. All intended
and necessary derived effects commit together. Unknown outcomes remain held;
prepare, refresh and matching values do not establish noncommit.

## Ownership and role checks

Authentication establishes a caller, not resource access. Controllers/services also enforce trip ownership, group membership/management, target-user constraints and role requirements such as `Admin`, `Manager` or `User`.

For token APIs, resolve the user through the existing request-owned resolver/mobile accessor. Do not re-query raw token values or cache authenticated identities across requests.

## JSON and spatial conventions

Controller JSON is case-insensitive on input and permits named floating-point literals where the configured serializer allows them. API/publication DTOs should still sanitize values before emission.

`PointJsonConverter` writes NetTopologySuite `Point` values as:

~~~json
{ "longitude": 23.72, "latitude": 37.97 }
~~~

The converter does not implement Point deserialization. Input endpoints use their own DTO shapes; do not send arbitrary NTS geometry JSON unless that endpoint explicitly defines it.

Spatial persistence uses longitude as X, latitude as Y and SRID 4326.

## API errors and request IDs

`ApiErrorResponseMiddleware` normalizes terminal `/api` 401, 403 and 404 responses that reach it into JSON with `status`, `error` and `message` while preserving the HTTP status. Unhandled API exceptions become a generic 500 envelope and include `requestId = HttpContext.TraceIdentifier`; the same request ID is placed in Serilog context by `RequestIdLoggingMiddleware`.

Individual actions may return narrower domain errors or compatibility response shapes. Do not assume every non-success response has one universal schema.

API-token lookup admission can return an overload response with `Retry-After: 5`. Location-ingestion admission can return its bounded overload response with `Retry-After: 12`. Clients should honor the status and `Retry-After` instead of tight-loop retrying.

## Location ingestion and idempotency

Send `Content-Type: application/json` and `Authorization: Bearer <connection-token>`
to `POST /api/location/log-location` for automatic capture or
`POST /api/location/check-in` for an intentional check-in. The
[ordinary connection guide](../user/connect-apps.md#use-gpslogger) owns the GPSLogger
configuration; these endpoints accept JSON POST, not GET/query-token logging.

`GpsLoggerLocationDto` accepts:

| Fields | Meaning |
| --- | --- |
| `latitude`, `longitude` | Both required for a new observation: finite decimal degrees in [-90,90]/[-180,180]. Explicit `(0,0)` and zero on either axis are valid. |
| `timestamp` | Capture DateTime; ISO UTC `Z` and numeric offsets preserve the capture instant. No-offset local time is converted using coordinates. Non-nullable DTO defaults are not required-field validation. |
| `originalLocalTimestamp`, `originalTimeZoneId`, `originalUtcOffsetSeconds`, `submittedAtUtc` | Nullable original phone facts, independent of effective event/receipt/fix. Exact local ISO calendar text (0–9 fraction digits, max 29); exact ASCII zone token `[A-Za-z0-9_+./:~-]{1,128}` including fixed offsets; integer offset ±64800 seconds; explicit-offset submission instant. Unknowns stay null. |
| `accuracy`, `altitude`, `speed` | Optional metres, metres, metres/second respectively. |
| `locationType`, `notes`, `activityTypeId` | Optional capture description, notes and existing activity ID. |
| `source`, `isUserInvoked`, `provider`, `bearing` | Optional origin, invocation flag, sensor/provider and bearing in degrees. |
| `appVersion`, `appBuild`, `deviceModel`, `osVersion`, `batteryLevel`, `isCharging` | Optional capture metadata; battery percentage is 0–100. |

For both check-in and log-location, `2026-08-22T10:00:00+02:00` and
`2026-08-22T08:00:00Z` store capture `LocalTimestamp` as `08:00Z`. An offset-free
`2026-08-22T10:00:00` at Athens coordinates retains coordinate-local interpretation
and stores `07:00Z`; invalid or ambiguous coordinate-local times retain their
existing conversion error. MVC normalizes numeric offsets to UTC before `DateTime` binding,
independently of the host timezone; the literal offset text is not retained.
`TimeZoneId` still comes from coordinates, independently of the supplied offset.
`Timestamp` remains server receipt UTC time, separate from capture `LocalTimestamp`.

Shared explicit instants validate 0–9 fractional digits and offsets up to ±14:00,
convert to UTC and truncate the fraction to six digits **before** .NET date binding.
There is no rounding/carry: `2026-11-08T12:59:59.999999950+03:00` becomes
`2026-11-08T09:59:59.999999Z`. Event, fix, submission, archived receipt and
provenance use this boundary; original local text keeps all supplied digits.
For example, original tuples `Europe/Athens` / `2026-11-08T14:00:00` / `7200`
and `GMT+03:00` / `2026-11-08T15:00:00` / `10800` are independent descriptive
facts. Identifiers retain case/spelling and need not resolve in backend TZDB.
Owner detail publishes `originalLocalTimestamp`, `originalTimeZoneId`,
`originalUtcOffsetSeconds`, `submittedAtUtc`. Effective edits preserve these and
unrelated device facts; position/event edits retain existing fix/live invalidation.

Omit unavailable measurements. Both APIs require finite `accuracy`, `altitude`,
`speed` and `bearing` for new work; null, zero and other permitted finite scalars
retain their values. Nonfinite values (including JSON numeric overflow) receive
400 before accuracy/time/distance filtering, provider contact, persistence or live
effects. This shared DTO check runs inside new-work admission after owner/UUID
winner/deleted-key lookup, so successfully bound retries preserve their prior
200/410 outcome. Transport/model-binding failures retain their existing precedence.
No historical measurement is rewritten.

Metadata does not change endpoint filtering:
`isUserInvoked` on log-location is not a check-in bypass. Automatic capture applies
accuracy, time and distance thresholds and duplicate-timestamp rules. A 200 can
be `{ "success": true, "skipped": true, "locationId": null }`, with no new row.
A saved automatic point returns `skipped: false` and its integer `locationId`.
Check-in success returns `message` and the publication-safe `location` object.
Check actual saved history rather than equating HTTP success with persistence.

New observations with missing, null, blank, malformed, non-finite or out-of-range
coordinates receive 400 and create no Location, enrichment or Visit effects.
No absent axis defaults to zero. Binding errors (including malformed JSON or an
unconvertible coordinate) fail before the action. After successful binding, an
existing owner/UUID winner or deletion marker retains priority over new-work
coordinate validation: an incomplete or null-coordinate retry can acknowledge
the winner or return the terminal 410 without creating anything. Coordinate
validation remains inside existing new-work admission, so capacity limits can
still return 429/503 before business validation. Valid geography alone establishes
neither live presence, Visits, successful enrichment nor a named address; the
existing event/fix evidence and provider authority rules still apply.

Anonymous `GET /api/settings` exposes the effective configured time, distance and
accuracy thresholds. Defaults are **5 minutes, 15 m and 50 m** respectively;
configured values take precedence. The real settings service loads persisted row
ID 1 or throws if it is missing; the controller's defensive null-result fallback
is not the shipped accuracy default.

`POST /api/location/check-in` and `POST /api/location/log-location` accept an optional `Idempotency-Key` header containing a GUID. The key is unique per user. A persisted replay returns the prior success before new-work admission; concurrent duplicate persistence is reconciled against the same database invariant.

For a new UUID-keyed create, the Location winner commits before optional personal
provider admission/contact. Only the newly inserted winner attempts immediate
geocoding; a losing insert, persisted replay or failed initial insert consumes no
creation-geocoding admission/contact. Keyless requests retain their existing
enrich-before-insert sequence. Different keys and accounts remain independent.

Successful immediate enrichment saves the complete address/provenance tuple before
the winning response and SSE publication. The short post-HTTP save checks the same
owner and numeric row, unchanged coordinates, untouched address fields and current
provider, credential, verification, consent and selection generations. Owner edits
or another retained result take precedence; responses and publication use saved
state. No database transaction spans provider HTTP. A concurrent replay can observe
the committed winner before its optional address is saved.

Provider failure, request cancellation, process death or an enrichment-save failure
after the initial commit can leave a valid Location without an optional address.
Normal provider unavailability retains a successful create; request cancellation
propagates, and other errors can still return 500 after persistence. A same-key
retry acknowledges that row without contacting again. Admissions already consumed
remain charged even when no address is saved. Creation adds no automatic enrichment
workflow or durable attempt: eligible wholly missing addresses can be processed
through the existing explicit [missing-address enrichment controls](../user/location-providers.md#address-enrichment-controls),
or a history import's user-wide enrichment opt-in. An already enabled workflow may
also select eligible rows during reconciliation. With no such opt-in, the
post-commit/pre-enrichment gap has no automatic recovery or globally exactly-once
external-contact guarantee.

Before any automatic threshold or duplicate-timestamp skip, a supplied valid key
gets a fresh database check under the account deletion fence. A deletion marker
returns the terminal 410 described below, before any Visit decision. If the keyed winner
is already persisted, log-location returns `success: true`, `skipped: false` and
its numeric `locationId`, preserving the first writer's data. Otherwise the skip
remains `success: true`, `skipped: true`, `locationId: null`. This check proves only
what is persisted at lookup time; a later commit is acknowledged on a keyed retry.
A lookup failure is an error, never evidence of an unpersisted skip.

Automatic keyed captures selected for persistence enter visit detection only
after their Location insert succeeds. Failed inserts, losing keyed conflicts and
persisted replays add no visit hit. Genuine time/distance/duplicate-timestamp
filtered pings still feed visit detection; a skip that instead finds a persisted
same-account keyed winner adds no hit. Accuracy rejects stay outside visit detection.
Unpersisted filtered pings have no durable creation receipt, so repeated deliveries
and hard crashes carry no universal once-only visit guarantee. Keyless automatic
pings and manual check-in retain their existing visit behavior.

Use a new key for a new logical location write and retain the same key when retrying that write. An invalid GUID is a 400.

Manual check-in intentionally bypasses automatic accuracy/time/distance filtering;
both paths retain authentication, coordinate validation, bounded admission,
persistence and immediate post-write work. Admission can return 429/503: honor
the actual `Retry-After` header. Invalid credentials need correction, and malformed
JSON/coordinates need a corrected request. Basic GPSLogger setup does not require
an idempotency key or claim its queue implements Wayfarer's retry strategy.

### Queued check-in batch (#951)

Use `POST /api/location/check-in/batch` with `Authorization: Bearer <connection-token>`
and `Content-Type: application/json`. Send UTF-8 with no content encoding or
`Content-Encoding: identity`. Supply 1–8 independent queued check-in creates in
processing order, at most 65,536 bytes including the envelope. Each `key` is a
nonempty canonical hyphenated UUID, unique by value in the batch and scoped to the
authenticated account. Do not send a batch-level `Idempotency-Key`.

~~~json
{
  "items": [
    {"key":"d20b0bf9-1059-4ad0-9e0f-a0ab138f5344","capture":{"latitude":37.98,"longitude":23.72,"timestamp":"2026-12-01T10:00:00Z","isUserInvoked":false}},
    {"key":"a32df939-a62e-4d64-b4b2-c23a24cd7e03","capture":{"latitude":38.02,"longitude":23.89,"timestamp":"2026-12-01T11:00:00Z","isUserInvoked":true}}
  ]
}
~~~

The only envelope member is `items`. Each wrapper contains exactly one `key` and
one `capture` object, with exact lower-camel-case names. The server checks the
entire envelope before admitting any item, including duplicate decoded member
names anywhere, compared case-insensitively. For example, `latitude` and
`Latitude` in one capture are a whole-request error. Invalid framing, wrapper,
count, keys or batch-level idempotency header return **400**, oversized bodies
**413** even without Content-Length, and unsupported media or encoding **415**.

Embed each frozen check-in payload without restamping it. New work requires
`timestamp`, `latitude` and `longitude` and accepts the same optional fields and
precision as individual check-in. Deferred GPS captures carry
`"isUserInvoked":false`. Manual check-ins carry `true` or use the existing
default if omitted. Fresh passive GPS still uses `log-location`. Keep previously
bound single sends, file imports, corrections and deletions on their original
routes. Only batch records that qualify under every relevant outcome of the
earlier items. If two stops both pass against yesterday's last confirmed stop
but are too close to each other, send the first and then re-evaluate the second.

A complete response is **200** with `application/json` and
`Cache-Control: no-store`. There is exactly one result per input key, in input
order. A mixed response to the example could be:

~~~json
{
  "results": [
    {"key":"d20b0bf9-1059-4ad0-9e0f-a0ab138f5344","state":"stored","locationId":42},
    {"key":"a32df939-a62e-4d64-b4b2-c23a24cd7e03","state":"notAttempted","code":"account-capacity"}
  ],
  "retryAfterSeconds":12
}
~~~

| `state` | Other fields | Meaning and recovery |
| --- | --- | --- |
| `stored` | `locationId`, positive integer | The owner's key had a committed winning row. This proves identity, not matching field values. An earlier individual or file winner may have different fields. |
| `deleted` | None | A committed owner/key deletion marker was observed. Suppress this original's creation retry. |
| `rejected` | `code: "invalid-capture"` | New work failed validation or a known input constraint, such as a missing activity after a confirmed rollback. Retain the original for deliberate handling. The next independent item may proceed. |
| `notAttempted` | `code` is `account-capacity`, `server-capacity`, `time-budget` or `stopped` | This request admitted no work for the item. Preserve the binding for a later eligible send. Other transports may already have recorded its key. |
| `unknown` | None | The item commit is uncertain. Use key-status. Untouched items after it report `notAttempted` with code `stopped`. |

Items commit independently. Deletion wins over an existing row, and both are
classified before new-capture validation. On shared ingestion saturation, the
unadmitted item and remaining suffix report the applicable capacity reason and
the envelope includes `retryAfterSeconds: 12`. Honor a longer applicable server
delay. The server stops starting items after four seconds of item processing,
but an admitted item may finish later. There is no filtered skip or batch receipt.
Invalid bearer authority returns **401** without per-key evidence, even after a
prefix committed. Initial token lookup overload can return **429** or **503**
with `Retry-After`.

Persist possible attempts for all items before sending. Validate the entire reply
before acknowledging any item, including decoded duplicate member detection and
each state's exact fields, types and allowed values. A repeated `results` or
`state`, `stored` without a positive integer `locationId`, or any missing,
duplicate, reordered or mismatched key invalidates the entire exchange. The same
applies to a disconnect, truncated JSON or unexpected HTTP status. Acknowledge
zero items, retain every submitted binding, and query **all** submitted keys on
the original server and account using the
[published key-status request and response shapes](#deleted-location-identities-and-key-status).
For the example above, a lost reply requires sending:

~~~json
{"keys":["d20b0bf9-1059-4ad0-9e0f-a0ab138f5344","a32df939-a62e-4d64-b4b2-c23a24cd7e03"]}
~~~

`present` proves identity, `deleted` suppresses resurrection, and `unknown` is
inconclusive. Retry eligible unresolved items only with the original owner, key,
operation and frozen capture object. Original batch items may be regrouped, but
do not issue a fresh key or switch operations. A single oversized original can
use individual check-in **before** any batch handoff. No delivery acknowledgement
settles a separate correction or authorizes discarding the only original.
Never log coordinates, notes, tokens or raw request bodies.

### Web creation and native files (#971)

Web Create uses the shared first-winner creation owner with one owner-bound UUID
per logical form intent. Definite initial validation permits correction under the
same key. An uncertain attempt retains its first attempted values; newer input
remains visibly unsaved. Replay displays the actual current winner and offers
protected Edit with a fresh owner base. Deleted keys cannot be restored, and only
an explicit separate new form allocates another key. Manual Web history records
`Source=web-create`, `IsUserInvoked=true`, `CoordinateOrigin=manual-map`; it supplies
no phone clocks, fix, device context, presence or visits. Manual address fields
trim/blank-to-null and suppress optional creation enrichment. Confirmation survives
optional notification failure. Form values do not enter logged notifications.
Create preserves posted Notes text for both creation and winner comparison: empty
is distinct from null. A response without owner proof leaves the save unconfirmed;
the existing account recheck restores Retry only with original-owner and antiforgery
proof from a successful, nonredirected recheck. Foreign or unverifiable responses
fence the entire private draft, including the selected map, Clear and Notes controls;
open Notes dialogs close. A static accessible warning and recheck remain available.
Rechecks are serialized and a detached recovery cannot apply a late proof. Failed
proof keeps the draft fenced and recoverable; permitted verification restores the
same Notes, coordinates, map, UUID and frozen attempt. Affirmative foreign-owner
evidence reports the session change.

Canonical CSV and Wayfarer GeoJSON carry `WayfarerRecovery` version 1 with
`kind`, `nullFields`, `unavailableFields` and optional finite keyless App
`sourceRecord`. The durable field/role contract remains [#971](https://github.com/stef-k/Wayfarer/issues/971).
Export describes effective history from typed values; no arbitrary metadata bag
is stored. Every required applicable field is present. `OriginalServer` and
`OriginalAccountId` are independently optional descriptive text in both original
and effective files. They follow the same text/null rules and never select a
destination server, owner or row, grant authority or cause network requests.
CSV blank with null membership is
known null; other text blanks are empty. JSON known null must agree with the
null list. Unavailable values use blank/null placeholders plus a bounded reason,
never null membership. Unsupported, missing or contradictory native evidence is
held before insertion; a completed job or UUID match alone is not content proof.
Descriptor-qualified CoordinateOrigin retains null, empty and bounded text;
no-descriptor legacy empty/missing or overlength origin still normalizes to null.

Address and FullAddress are independent. Only absent legacy FullAddress falls back
to Address; present null/empty/CSV blank does not. Activity transfers catalog meaning,
never foreign catalog authority. Assigned IDs without portable names are unavailable,
not unassigned. GeoJSON emits 2D Point plus flat Altitude; native 3D input needs
finite Z agreeing with present nonnull flat Altitude. Zero/false, independent
address components and nullable Source/invocation survive native imports; capture
endpoint defaults and legacy import defaults retain their separate meanings.
Original files make no receipt claim: compatibility TimestampUtc repeats event
and TimeZoneId is UTC; import assigns a fresh receipt and preserves original zone
separately. Imported history grants no live or mutation authority.

Anonymous legacy files retain disclosed proximity/identity limits. Validated App
sourceRecord is descriptive and is not persisted as backend root identity. Backend
re-export cannot certify preservation of App local lineage, immutable originals,
unknown precision or native deletion eligibility. Mobile codecs, charging producers,
cached-UUID refresh and native acceptance are separately owned.

## Deleted location identities and key status

Owner deletion of a stored UUID-keyed Location retains a minimal
`LocationDeletionMarkers(UserId, IdempotencyKey)` decision. Bearer single deletion,
Web cookie/antiforgery bulk deletion and owner cookie/antiforgery delete-all all
record markers atomically with row removal. Unknown or foreign IDs cannot create
markers. Deleting all Locations retains existing markers; a genuinely new UUID
can still be stored. There is no automatic restore or replacement-key bypass.

Both individual ingest routes return HTTP **410** for a confirmed deleted owner/key:

~~~json
{"success":false,"code":"location_deleted","message":"Location was deleted."}
~~~

The response contains no `location`, `locationId`, successful skip or `Retry-After`.
Deletion takes precedence over passive thresholds and ingestion saturation.
Ordinary persisted replay, keyless writes and genuine filtered skips keep their
existing response shapes. A marker is account-owned metadata, not anonymous data;
it contains no coordinates, notes, device data, old integer ID or deletion time.

Keyed creation, each import batch, owner deletion and relevant provider/presence
effects acquire the same transaction-scoped PostgreSQL account lock before other
locks. Marker/winner decisions use subsequent READ COMMITTED statements after
lock acquisition. Provider admission is atomic with retained-row validation;
provider HTTP runs outside the transaction, and results are revalidated before
saving. Deletion during that HTTP returns 410 without stale Location publication
or Visit effects. An already admitted external contact cannot be recalled.

`POST /api/location/key-status` is a read-only bearer operation using the existing
active-account token resolver, with no target-owner, Group or role override:

~~~json
{"keys":["18c8818c-24d5-46cd-a370-c238ff7e8126"]}
~~~

Supply 1–100 entries, using the existing parseable UUID domain, including a
historical singleton zero UUID. Malformed, missing, non-string or oversized input
returns whole-request 400. UUID aliases collapse to one distinct result. HTTP 200
returns `success: true` and `results`, with one of these shapes per requested key:

~~~json
{"key":"18c8818c-24d5-46cd-a370-c238ff7e8126","state":"deleted"}
{"key":"18c8818c-24d5-46cd-a370-c238ff7e8126","state":"present","locationId":123,"localTimestamp":"2026-10-19T12:00:00Z"}
{"key":"18c8818c-24d5-46cd-a370-c238ff7e8126","state":"unknown"}
~~~

The bounded indexed query uses one coherent database statement snapshot. Responses
use `Cache-Control: no-store`; request bodies and keys are not logged. No UUIDs
are added to public or Group projections. A foreign UUID reports only the caller's
own state, normally unknown. Authentication failures remain request errors.

`present` survives date moves and edits; its canonical UTC event timestamp locates
the ordinary owner day projection, and is not an edit revision. `unknown` includes
never-uploaded, filtered and pre-marker-era absence. It authorizes neither local
erasure nor blind replay of an ambiguous attempt. Missing or sampled day/Group
results are never deletion evidence. Keyless history has no portable exact-key
discovery guarantee. Devices query their own keys in chunks of 100; there is no
history enumeration, durable cursor or change feed.

Markers last for the account's lifetime, including normal backups/restores, with
no TTL, quota eviction or cleanup. Complete account erasure cascades markers and
credentials. Coverage starts at deployment: earlier deleted UUIDs cannot be
reconstructed and remain unknown. Restoring an older whole-database backup cannot
preserve deletion intent absent from that backup. Deliberate restore requires a
separately accepted contract.

Successor clients must persist deleted/410 as terminal under the original
**server + account + UUID**, hide the observation from ordinary Timeline, and stop
matching replay and incompatible mutations. A late 200, import Completed, date
move or account-switch callback cannot reverse that decision. Never automatically
mint another UUID to bypass deletion. Keep unsent originals on unknown and retain
necessary scoped cancellation/recovery evidence or user work requiring explicit
resolution. WayfarerApp integration remains a separate acceptance gate; unfamiliar
410 retry handling is not guaranteed in released clients.

## Personal history bearer reads (#918 I918-B)

The UTC history index includes capture status after migration
`20261024172605_LocationHistoryUtcStatusCoverage`, enabling covered capture
membership/uncertainty reads where the planner selects them. This changes no
request, response, filter, coverage, readiness or timeout semantics. Use the
[maintenance procedure](../maintainer/history-preparation.md#utc-index-status-coverage-correction)
and [bounded measurements](history-final-qualification.md#status-coverage-delivery);
the sub-second performance target remains pending maintainer disposition.

`GET /api/location/history` and `GET /api/location/history/overview` require one
strict `Bearer` header and the current active owner. Cookies cannot authorize
these collection reads. Owner detail, `GET /api/location/history/{locationId:int}`,
also accepts active-owner cookie-first authentication for protected editing;
when cookie authority is present, bearer credentials cannot replace it. There is
no owner parameter. Missing/revoked credentials or an inactive account return the
existing normalized API 401; missing and foreign detail share the same generic 404. Authority
is checked at request time (#907); an already authorized read may finish after
revocation/deactivation. Every success/error is `Cache-Control: no-store`.

For [mobile Timeline photos](mobile-owner-photos.md#open-photos-for-a-timeline-location),
send `X-Wayfarer-Photo-Context: 1` on detail with the required `viewerZone`.
This opt-in requires HTTPS, one strict owner bearer and current User membership.
A conflicting cookie fails with 401. Invalid or repeated opt-in values return 400.
The same detail query adds root `photoInstanceId` and `photoVersion`. Revalidation
precedes release with private, no-store caching. No provider lookup is needed.

These are live browsing reads, not backup, synchronization or deletion evidence.
One read-only repeatable-read database view covers preparation, data, counts and
publication per response. Later requests can observe changes. Stable identity is
trusted normalized server origin + `subjectId` + `locationId`; nullable UUID is an
additional portable alias in D format. Absence, exhausted paging and detail 404
never establish keyed deletion (#838 retains that authority).

### Collection request and exact predicates

Both collection routes share one normalized SQL scope, echoed in `scope`, and a
subject/rules-bound `scopeKey`. Values must be URL encoded. Unknown keys, repeated
scalars, conflicting/irrelevant parameters, invalid Unicode/NUL, nonfinite numbers,
empty/reversed intervals and unsupported precision are controlled 400 errors.
Operational query input is bounded by 8192 UTF-8 bytes and the serving request-target
limit. There is no history-retention or one-/two-year range cap.

| Parameter | Meaning |
| --- | --- |
| `timeBasis` | Required `utc`, `capture`, `viewer`. |
| `timeMode` | Required `interval`, `days`, `daily`; UTC supports interval only. |
| `viewerZone` | Required serving NodaTime IANA zone for display in every mode; aliases echo the canonical zone. Never the host zone. |
| `startUtc`, `endUtc` | UTC interval only: explicit-offset RFC3339, normalized UTC `[start,end)`. |
| `fromLocal`, `untilLocal` | Capture/viewer interval: offset-free ISO datetime, `[from,until)`. |
| `fromDate`, `throughDate` | Days/daily: inclusive ISO calendar dates. |
| `fromTime`, `untilTime` | Daily only, `HH:mm[:ss[.ffffff]]`; equal values invalid. |
| `q` | Optional literal whole phrase, at most 256 Unicode scalars before normalization. Whitespace-only means no predicate. |
| `activityIds`, `includeUnassigned` | Comma-separated positive catalog IDs (OR) and boolean. Resolve retained redirects, deduplicate/sort/echo canonical IDs. Null activity is distinct from an activity named Unknown. Omission means all; `includeUnassigned=true` alone means null only. Empty/false-only selections are invalid. |
| `west`, `south`, `east`, `north` | All four or none: exact WGS84 rectangle, no padding. West greater than east wraps; equal longitude/nonpositive latitude spans are invalid. Longitude `[west,east)` canonicalizes recorded +180 to -180; latitude `[south,north)`, including +90 at the world maximum. |

Calendar years are 0001–9999, with at most six fractional digits; next-day bounds
must be representable. Event UTC is `LocalTimestamp`, not `Timestamp` or presence
admission. Continuous wall intervals include intervening daytime. Days mean whole
calendar days, independent of elapsed-day length. Recurring overnight dates name
start days: 10–12 October 22:00–02:00 includes early 13 October and excludes early
10 October. Both fold occurrences match, gaps/skipped dates create no records,
and historical offsets can include seconds. Capture predicates use I918-A's stored
facts. Viewer predicates use serving NodaTime transition segments with wall arithmetic
inside PostgreSQL, independently of PostgreSQL's installed TZDB.

Time AND text AND activity AND area apply before paging/aggregation. Text searches
Notes and Address, FullAddress, ProviderAddressLine1, AddressNumber, StreetName,
PostCode, Place, Region, Country, ResolvedFeatureName. It uses the exact I918-A
[normalizer and equivalences](../maintainer/history-preparation.md#text-equivalences-and-matching):
visible sanitized Notes, compatibility normalization, selected Latin/Greek accent
folding, invariant case and collapsed whitespace. `cafe` matches `café`; `%`, `_`
and backslash are literal. No phrase crosses fields; no fuzzy/stemming/translation
or script transliteration. Short/punctuation phrases use exact `strpos`; useful
trigrams use escaped literal LIKE over prepared C-collated text. No raw Notes
history scan, per-row coordinate conversion, provider lookup or mutation occurs.

### Pages, overview and coverage

Common envelope: `{subjectId,profile,scopeKey,scope,derivationVersions,observedAtUtc,
consistency:"live-request",coverage,...}`. `observedAtUtc` is observation time, not
a commit/revision watermark. `coverage` has `membership:"complete"|"incomplete"`,
`resultExtent:"page"|"aggregation"|"candidatesPage"` and
`unresolvedCandidateCount` as a decimal string. This exact conservative candidate
count covers the entire scope before continuation. It is not a confirmed match
count. Reliable false predicates exclude rows; otherwise unevaluable required
time/area evidence remains unknown. Zero known matches plus candidates is not
“no history”. Complete membership is not exhaustive retained history or sync proof.

History adds `pageSize` (default 100, max 500), `continuation` and
`resultSet=matches|unresolvedCandidates` (default matches). Response adds
`{items,nextContinuation}`. Matches use `owner-summary-1` and
`(eventUtc DESC,locationId DESC)` at microsecond precision. Candidates use
`owner-unresolved-1`, ID descending, `filterMembership:"undetermined"` and safe
`reasonCodes`. They are inspection records, not matching history. The two cursors
are independent. No full match total is attached to every page.

Continuations are protected with a dedicated Data Protection purpose and bind
subject, complete normalized predicate, interpretation/derivation versions,
profile, result set, order and page size. They do not require a surviving anchor.
Tampered/retired/unknown-version/foreign/changed-scope tokens return generic
400 `continuationInvalid`, without silently restarting. A new valid credential
for the same owner may resume. Page size, result set and overview grid do not
change matching scope; their cursors still bind applicable controls.

Inserts below an anchor may appear later; above-anchor inserts need refresh.
Event edits can repeat seen records moved below or miss unseen records moved
above; deduplicate by stable identity and refresh. Text/activity/coordinate edits
change membership/cells. Deletes remove later results; previous positives may be
stale. Neither absence nor a repeated record authorizes deletion.

Overview uses `owner-overview-1` and accepts `grid` only beyond common filters (integer 1–16, default 16).
It independently groups every definite match, with no sampling/top-N/chronology
prerequisite. It adds decimal-string signed-64-bit `knownMatchCount`,
`mappedMatchCount`, `unmappedMatchCount`, plus `grid` and `cells` (at most 256).
Known=mapped+unmapped; cell counts sum to mapped. In world UTC/viewer scope,
unknown positions may be definite unmapped matches. With an area filter unknown
position instead contributes a candidate. Candidates never enter matching cells.

Each cell contains `{cellKey,bounds,occupiedBounds,displayPoint,recordCount,
earliestEventUtc,latestEventUtc,singleton}`. Bounds partition the selected area;
wrapping areas use an unwrapped longitude internally and canonical bounds on the
wire. Membership and published bounds use the same representable numeric edges,
retaining parent endpoints exactly. Shared edges belong to the cell beginning
there, with the existing north-pole exception. Preserve the returned numeric
precision when requesting choices; counts and choices agree on unchanged data,
while separate reads retain live-request semantics.
Occupied bounds enclose actual matching coordinates; displayPoint is their
synthetic midpoint. Extrema do not assert continuous presence. Singleton has actual
ID/UUID only for count=1; multiple records have no arbitrary representative.
Cells are aggregates, not recorded Locations, routes or Visits. Dense clusters,
distant sparse destinations and coincident records all remain reachable.

Request a cell's exact bounds on overview or history for refinement/paged choices,
keeping time/text/activity, then use direct detail. This works with chronology
closed. These requests create an explicit new area scope; a page never changes
map geography. Consumers fence stale session/query/viewport replies and preserve
selection by identity independently of matching. No automatic camera reset follows
refresh. The routed composition below qualifies backend responses; consumer camera,
selection/merge fences and native interaction remain separately owned.

### Map-first composition and reproducible choices (#918 I918-C)

`IndependentOverviewRetainsDistantAndCoincidentRecords` executes the production MVC
routes against PostgreSQL with the main chronology initially unused. Its unchanged
2025 fixture has 65 Athens home records, three coincident Tokyo records and one
New York record. World `grid=4` returns three occupied cells, with counts `65`, `3`,
`1`; known/mapped counts are `69` and unmapped is `0`. Both sparse destinations
survive. Tokyo's returned bounds are successively refined with grid 4 and 16:

~~~http
GET /api/location/history/overview?timeBasis=utc&timeMode=interval&viewerZone=Europe%2FAthens&startUtc=2025-01-01T00:00:00Z&endUtc=2026-01-01T00:00:00Z&grid=4
GET /api/location/history/overview?timeBasis=utc&timeMode=interval&viewerZone=Europe%2FAthens&startUtc=2025-01-01T00:00:00Z&endUtc=2026-01-01T00:00:00Z&west=90&south=0&east=180&north=45&grid=4
GET /api/location/history/overview?timeBasis=utc&timeMode=interval&viewerZone=Europe%2FAthens&startUtc=2025-01-01T00:00:00Z&endUtc=2026-01-01T00:00:00Z&west=135&south=33.75&east=157.5&north=45&grid=16
GET /api/location/history?timeBasis=utc&timeMode=interval&viewerZone=Europe%2FAthens&startUtc=2025-01-01T00:00:00Z&endUtc=2026-01-01T00:00:00Z&west=139.21875&south=35.15625&east=140.625&north=35.859375&pageSize=2
~~~

Send `Authorization: Bearer <active-owner-token>` on every request. These numeric
bounds are the actual fixture's returned `bounds`, not its coincident
`occupiedBounds`. In general, copy all four returned numbers without rounding,
padding or reconstructing edges. Keep the other common filters. Follow the exact
choice page's URL-encoded `nextContinuation` with the same page size and scope;
this yields the third Tokyo identity. Coincident points still produce one cell
with count `3` and `singleton:null`; further spatial zoom cannot choose a record.
Choose an actual `items[].locationId`, then request:

~~~http
GET /api/location/history/<selected-locationId>?viewerZone=Europe%2FAthens
~~~

The complete detail example below is a captured fixture response. Fixture IDs,
UUIDs, subject, scope hashes, observation time and continuations vary per run.
After detail, the test opens chronology with those same final bounds and page size
1. Its independently obtained pages return the same three IDs exactly once in
order, retain the choice `scopeKey`, and leave refreshed overview count `3`.
Changing page size requires a new first page, not reuse of a differently bound
cursor. This demonstrates backend composition, not a mounted UI or native client.

Counts/choices agree because no writes occur between these calls. Real later
requests can observe inserts, edits or deletes; refresh and identity deduplication
remain necessary. A selected detail's `not-evaluated` does not add it to counts.

### Profiles and complete owner detail

`owner-summary-1` declares locationId, nullable uuid, eventUtc, position,
captureTime, viewerTime, nullable activityTypeId, activityNamePreview and labelPreview.
Each preview is `{text,truncated}` capped at 160 Unicode scalars; it is not a full
retained field. Position has `{status:"available",longitude,latitude}` or
`{status:"unavailable",reason}`. Time facts have `{status,local,zoneId,offsetSeconds,
version}` when available; unavailable/pending facts carry a safe reason and version,
without invented wall values. Viewer facts use the serving rules. Capture uses
prepared versioned facts; stored TimeZoneId is preserved separately and does not
override coordinate derivation. An unresolved event is an unavailable status object
in candidate inspection. Summaries/candidates cannot clear richer retained detail.

Detail accepts only `viewerZone`, and remains independent of active filters,
list traversal, overview and collection preparation. Envelope:
`{subjectId,profile:"owner-detail-1",observedAtUtc,derivationVersions,record,
unavailableFields,filterMembership:"not-evaluated"}`. `record` includes every field
below, including known nulls. Unrepresentable stored numeric/time fields are omitted
with an `unavailableFields` reason, never serialized as nonfinite JSON or fabricated
null. Other unavailable evidence has explicit position/time status objects.

| Detail fields | Stored authority |
| --- | --- |
| locationId, uuid, eventUtc, storedTimestampUtc, storedTimeZoneId | Id, IdempotencyKey, LocalTimestamp, Timestamp, TimeZoneId. Timestamp can be imported; it is not universally receipt/modified time. |
| coordinateOrigin, observedAtUtc, observedAgeAtEventMs, presenceObservedAtUtc | Retained fix/event/admission evidence. No invented clocks. |
| position, accuracy, altitude, speed, bearing, locationType | Stored coordinates/type/measurements: accuracy/altitude meters, bearing degrees, legacy speed may be m/s or km/h (no stronger unit guarantee). |
| activityTypeId, activityName, notesHtml | Nullable catalog ID/current joined name; complete non-mutating RichNotes.Normalize publication, without a new truncation cap. |
| address, fullAddress, providerAddressLine1, addressNumber, streetName, postCode, place, region, country | Complete corresponding stored text. |
| resolvedFeatureName, resolvedFeatureType, reverseGeocodingProvider, reverseGeocodingStorageMode, reverseGeocodedAt | Complete retained enrichment/provenance. |
| source, isUserInvoked, provider, appVersion, appBuild, deviceModel, osVersion, batteryLevel, isCharging | Corresponding private owner metadata. |
| captureTime, viewerTime | Explicit evidence status and version provenance, as above. |

No original submitted offset/device-local zone or modification revision is invented.
No credentials, navigation entities or internal derivation/search columns are
published. Detail can select an out-of-filter ID; `not-evaluated` proves neither
matching nor outside status. Consumers preserve originating scope, richer retained
facts, immutable originals, drafts and absorbing known-key deletion under their
session/query/record fences. Detail must not add a selected record into filter counts.

A complete `owner-detail-1` example from the map-first fixture (all declared fields
are present, including known nulls):

~~~json
{
  "subjectId": "migration-fixture-869fc504af0548c39d018ac9f9269d98",
  "profile": "owner-detail-1",
  "observedAtUtc": "2026-10-24T06:20:46.970730Z",
  "derivationVersions": {
    "time": "history-time-1;GeoTimeZone-6.1.0;TZDB: 2026c (mapping: 48.2)",
    "text": "history-text-1;RichNotes-2;AngleSharp-1.7.1.0;runtime-10.0.13;unicode-31129-0000799900000000000000000000007f",
    "interpretation": "history-query-1"
  },
  "record": {
    "locationId": 69,
    "uuid": "93ff5f6c-ec4c-4dce-bd30-a106ba7c005b",
    "storedTimeZoneId": "imported-zone",
    "coordinateOrigin": null,
    "observedAgeAtEventMs": null,
    "locationType": null,
    "activityTypeId": null,
    "address": "Tokyo station",
    "fullAddress": null,
    "providerAddressLine1": null,
    "addressNumber": null,
    "streetName": null,
    "postCode": null,
    "place": null,
    "region": null,
    "country": null,
    "resolvedFeatureName": null,
    "resolvedFeatureType": null,
    "reverseGeocodingProvider": null,
    "reverseGeocodingStorageMode": null,
    "source": "import",
    "isUserInvoked": null,
    "provider": null,
    "appVersion": null,
    "appBuild": null,
    "deviceModel": null,
    "osVersion": null,
    "batteryLevel": null,
    "isCharging": null,
    "eventUtc": "2025-10-10T03:00:00.123456Z",
    "storedTimestampUtc": "2026-01-01T00:00:00.000000Z",
    "observedAtUtc": null,
    "presenceObservedAtUtc": null,
    "reverseGeocodedAt": null,
    "accuracy": null,
    "altitude": null,
    "speed": null,
    "bearing": null,
    "notesHtml": "<p>café station</p>",
    "activityName": null,
    "position": {
      "status": "available",
      "longitude": 139.76,
      "latitude": 35.68
    },
    "captureTime": {
      "status": "available",
      "local": "2025-10-10T12:00:00.123456",
      "zoneId": "Asia/Tokyo",
      "offsetSeconds": 32400,
      "version": "history-time-1;GeoTimeZone-6.1.0;TZDB: 2026c (mapping: 48.2)"
    },
    "viewerTime": {
      "status": "available",
      "local": "2025-10-10T06:00:00.123456",
      "zoneId": "Europe/Athens",
      "offsetSeconds": 10800,
      "version": "history-time-1;GeoTimeZone-6.1.0;TZDB: 2026c (mapping: 48.2)"
    }
  },
  "unavailableFields": {},
  "filterMembership": "not-evaluated"
}
~~~

`CompleteDetailPreservesFieldsAndClassifiesUnrepresentableValues` separately proves
873,632 UTF-8 bytes of distinct multilingual Notes survive complete publication
(1,203,277 response bytes with JSON escaping). It also checks every stored address
component, retained feature/provider/storage/time provenance, UUID, event/fix/
admission clocks and the imported zone. This is an observed supported payload,
not a maximum Notes size or a promise about arbitrary process memory capacity.

In its exceptional legacy witness, `speed:null` is a known null; nonfinite
`accuracy` and an unrepresentable `storedTimestampUtc` are absent from `record`
and instead appear as `"accuracy":"unrepresentableStoredValue"` and
`"storedTimestampUtc":"unrepresentableStoredValue"` in `unavailableFields`.
A stale capture generation produces `captureTime.status:"pendingPreparation"`,
without overwriting the canonical event, UUID or stored zone. The distinct candidate/
preparation test qualifies incomplete counts and 503 gates. The reviewed inherited
finite year-0001 capture derivation limitation remains classified as unresolved;
valid UTC/viewer/detail facts remain usable. No broader fix is claimed here.

### Preparation and protective limits

The [I918-A runbook](../maintainer/history-preparation.md) remains upgrade authority.
Capture collections require all-owner ready time generation; nonempty q requires
all-owner ready text generation, including matching target/active/writer versions,
physical indexes and zero pending work in the response snapshot. Affected operations
return 503 `historyPreparationRequired`. UTC/viewer nontext reads and direct detail
remain available with explicit pending capture evidence when applicable. Exceptional
current-version unresolved evidence instead returns labelled incomplete 200.

Time/text generation IDs are independent semantic contracts, separate from actual
runtime/package/globalization provenance reported by `history-data status`.
Qualified compatible servicing retains rows, readiness/checkpoints and cursor
binding; a real or unjustified semantic change changes the affected ID and retires
old continuations. #937 changes both historical timezone and parser behavior;
**both old generations require controlled rebuilding**. Exact already-qualified R1
IDs are retained as opaque names, including their historical embedded versions.
The earlier fixture example above records its original pre-R1 generation names;
it is historical evidence, not the current serving profile.

Missing environment qualification is a distinct 503 `historyQualificationRequired`
for capture/viewer predicates or nonempty searches that require it. It cannot be
repaired by rebuilding. UTC nontext collections and direct detail stay usable;
unqualified capture/viewer facts say `unavailable` with reason
`historyQualificationRequired`, retaining stored capture-version provenance.
`derivationVersions.time` / `.text` is null when that serving generation lacks
qualification, never a false current-data claim. The failure is neither an unresolved
record nor `pendingPreparation`. Qualified but stale row publication keeps its
existing `pendingPreparation` semantics. Canonical fields and safe detail Notes
remain available. See [admission and upgrade rules](../maintainer/history-preparation.md#environment-qualification-versus-preparation).

Collections use separate nonwaiting admission at two reads per owner/four globally,
independently of ingestion. Detail has an independent four-owner/sixteen-global pool.
A fifteen-second collection end-to-end budget (detail thirty seconds) covers lookup,
SQL, projection and buffered JSON before success; remaining-time cancellation also
reaches SQL through a transaction-local statement timeout. This ceiling follows the
24 October 2026 maintainer decision in #918; the sub-second query-plus-projection
target remains unchanged. These are protective engineering limits, not a production
latency/capacity promise. Disconnects cancel work; incomplete evaluation never
becomes a partial successful page/overview. The
[final operating-range report](history-final-qualification.md) records the
new 25-year fixture and modest mixed use. Earlier five-second performance receipts
below remain historical evidence. I918-C proves the complete large-detail
witness above. The bounded query correction completes all 158 repeated routed
observations, including full-period overviews at both agreed scales and all twenty
concurrent reads. Warm broad overviews take 570–580 ms for 210,240 records and
1,892–1,918 ms for 1,051,200 records. The under-one-second target remains partly
unmet: 78 observations exceed it, including recurring/combined workloads and all
concurrent/post-write observations. Backend #918 performance acceptance remains
pending that measured limitation and the separate review/CI/maintainer gates;
see the [full results and resource observations](../maintainer/history-preparation.md#routed-qualification-and-readiness-limitation-918-i918-c).
Five-second completion and small-fixture plans do not override the target misses.

Controlled 400 codes are `parametersInvalid`, `activityInvalid`,
`continuationInvalid`. Owner admission is 429 `historyOwnerAdmissionExceeded` with
`Retry-After: 5`; global admission is 503 `historyAdmissionUnavailable` with that hint.
Token lookup retains its existing admission behavior. Other controlled 503 codes
are `historyPreparationRequired`, `historyQualificationRequired`, `historyBudgetExceeded`, `historyStoreUnavailable`.
Errors use fixed messages, without SQL, credentials or private query content;
unexpected failures retain the generic API 500 path. No provider/media acquisition,
presence/Visit, queue, ingestion or persistent read effects are introduced.

## Mobile Group membership

Issue [#982](https://github.com/stef-k/Wayfarer/issues/982) specifies the Group
creation, invitation, Leave and My sharing requests. The new routes use the
same single `Authorization: Bearer …` header as `GET /api/mobile/me`. Decline
and Revoke require an empty payload. The My sharing POST returns `404` for a
non-GUID Group path before binding the body. The released scalar request still
accepts `{}` as `disabled: false` and checks Group policy before membership.
Presence of `membershipRef` selects the reviewed sharing contract, which
requires a nonblank reference and an explicit boolean. Leave and My sharing
use the same membership reference. A rejoin changes it.

After a confirmed write or an ambiguous reply, Refresh rebuilds the view with
the documented current-state GETs. Restart affected lists on their first page.
A successful write stays confirmed if readback fails. Accept and Leave compare
the reviewed consequences in the write transaction. Show a fresh preview and
require deliberate confirmation after a changed-review response. Opening
Groups with a new credential requires verification of the active account and
server. Family, Friends and Organization disclosure reflects the current
sharing audience, including access to eligible pre-join and absence-period
locations.

### Family and Friends Leave choices

An actual Family or Friends owner with eligible successors receives
`successorCandidates` in the Leave preview. The list includes `userId` and
nullable `displayName` for each active member with an active account. It is
ordered by join time and membership ID. Request
`GET /api/mobile/groups/{groupId}/leave?successorUserId={userId}` to preview a
selected member's effect. The preview echoes `selectedSuccessorUserId`.
Send the optional top-level `successorUserId` together with `expected` on
the Leave POST to confirm that selection. A changed candidate or impact
returns `409 leave_changed`. A matching blocked preview uses its blocked
reason. Without an explicit selection the first eligible member supplies the
default preview, which is recomputed on confirmation. Organization continues
to use its Manager successor and last-management-role rules.

If the actual Family or Friends owner is the only active account and other
Active membership rows remain for deactivated accounts, the preview offers
`DisbandGroup`. Cancel by returning without sending a request. Confirm by
posting the returned review. The server rechecks account and membership state
before deleting the Group and its membership and invitation rows. Members'
original locations remain. An actual owner alone in the Group still sees
`DeleteEmptyGroup`. The cookie Leave route retains its existing departure
workflow.

## Owned location history and corrections

Legacy bearer history helpers include `GET /api/location/chronological` and
`chronological-stats` with `dateType` (`day`, `month`, `year`), `year`, and the
corresponding `month`/`day`; `has-data-for-date` and `check-navigation-availability`
provide date/navigation information. Ownership derives from the resolved account.
Cookie-only search, bulk-delete and Web location-management endpoints are separate.

Owner chronology returns all period rows for a day. Dense month/year queries may
sample map markers, while owner `totalItems` still counts the full period. This is
a map selection, with no complete-history cursor or snapshot guarantee. Use the
[owner table](../user/timeline.md#search-and-filter-locations) and
[export tools](../user/import-export.md#export-location-history) for finding and
exporting stored history.

Group history has a different selection/count contract. Cookie Web
`POST /api/groups/{groupId}/locations/query` returns its unpaged selection as
`totalItems/results`; it ignores `pageSize`/`continuationToken` and returns no
pagination flags. Bearer `POST /api/mobile/groups/{groupId}/locations/query` pages
the selected markers. Date-query `totalItems` counts bbox-filtered selected
markers before paging; the viewport fallback retains its underlying bbox count.

Both history adapters reuse the unpaged selection in `GroupTimelineService`.
Web retains raw exact subject IDs and subject blocks in the existing reader's
order. Mobile retains blank removal/ID trimming and global server timestamp/ID
ordering before paging.
For either adapter, multiple authorized subjects restrict history to a day.

Each location returned by the cookie and bearer Group latest and history routes,
including viewport history, includes `eventUtc`. It is the stored effective event
instant as an ISO 8601 UTC string ending in `Z`, with all stored fractional-second
precision. Use it for event chronology and the UTC day of a selected location.
For example, an Athens location displayed as 14 November at 01:30 with
`eventUtc: "2026-11-13T23:30:00Z"` opens UTC 13 November and keeps the same Group,
source and location ID. If the field is missing or unusable, keep the selection
and disable the day shortcut. `localTimestamp` remains coordinate-local display
time. `timestamp` and ID still govern bearer history ordering and continuation.

Each Group latest or history request reads the unarchived Group policy and
active memberships in one PostgreSQL SELECT. Current sharing rules determine
which sources participate in selection, sampling, counts and paging. Permitted
members can see pre-join and absence-period records. Leaving or removal ends
access, and rejoining restores it under current sharing. An authorized HTTP
response can finish after a later membership or policy change. Protected SSE
location and deletion frames still check authorization at delivery.

For example, the [Phase C PostgreSQL same-cell month witness](https://github.com/stef-k/Wayfarer/issues/825#issuecomment-6089538971)
stored **3,001 rows**: owner chronology returned **five markers** with owner total
**3,001**; Group history returned **five markers**, `totalItems=5`, `hasMore=false`
and `isTruncated=false`. Those flags exhaust the selected markers, not stored
history. Bearer `hasMore` describes remaining selected markers, and
`nextPageToken` is null on the final page. `isTruncated` is true when `hasMore` is
true or the whole selection exceeds the current page; it can remain true on the
final page, as in a six-marker selection returned across two three-marker pages.

Bearer continuation searches a freshly recomputed selected-marker set on every
request. Malformed tokens or vanished anchors restart from the beginning. Keep
the same Group, users, date, viewport and zoom scope, and defensively deduplicate
across changing selections: this provides neither snapshot stability,
exactly-once iteration nor complete stored-history pagination.

`chronological-stats` and `check-navigation-availability` accept case-insensitive
date types without trimming, years 1–9999, applicable months 1–12, and valid
calendar days (including leap days). Invalid supplied components return 400 after
bearer resolution; missing/inactive bearer authority remains 401. MVC binding
errors return the framework's 400 response before action-level authentication.
Statistics errors use `{ "success": false, "message": "..." }`; navigation errors
use `{ "success": false }`. Unexpected statistics failures remain 500.

Statistics requires month/day for day mode and month for month mode. Navigation
retains optional month/day inputs and its existing fallback flags; a supplied day
without a month must be 1–31. Both actions ignore numeric components irrelevant to
the selected mode. Statistics filters capture/event `LocalTimestamp` over an
inclusive UTC period, including the final day/month of year 9999. Navigation uses
the server-local current date, retains all previous-navigation flags, and disables
future or unrepresentable next periods.

Cookie Web `GET /User/Timeline/GetChronologicalStats`, `GetChronologicalStatsDetailed`
and `CheckNavigationAvailability` validate semantic calendar components after
cookie authorization and current-user resolution. They recognize day/month/year
case-insensitively without trimming, accept years 1–9999 and valid applicable
months/days, and return 400 for invalid bound selections. Statistics keeps its
required-component-first errors and `{ "success": false, "message": "..." }`
body; navigation uses `{ "success": false }`. The summary counters and detailed
visit arrays remain distinct DTOs. Genuine downstream statistics failures retain
their distinct safe 500 messages. Login/AccessDenied redirects, anonymous XHR 401
and missing-user 401 take precedence over calendar validation.

These conventional Web MVC actions intentionally preserve optional binding
fallbacks: empty/unparseable month/day binds to null, causing the existing
statistics required-component error or navigation partial-selection fallback.
Missing/unparseable year binds to 0 and receives the semantic year 400. Ignored
mode-irrelevant extras remain ignored, including unparseable strings; there is no
blanket ModelState rejection or framework error envelope. Navigation still allows
day mode with neither optional field, month only or day only (day 1–31), and month
mode without a month. All six flags, month/leap-day clamps and the server-local
clock retain their meanings; unrepresentable next periods are unavailable.

Shared chronology and day/month availability queries, and Web/bearer statistics
and navigation, no longer fail solely because constructing the next query or
navigation period overflows. December 9999 and 9999-12-31 remain valid selections.
History preserves inclusive UTC `LocalTimestamp` predicates, owner filtering,
sampling and projection; Group selection and response contracts are unchanged.
Npgsql still maps `DateTime.MaxValue` to PostgreSQL infinity: maximum upper bounds
include infinity and PostgreSQL timestamps beyond year 9999, rather than imposing
a strict finite cutoff. The finite final PostgreSQL microsecond is
`9999-12-31 23:59:59.999999` UTC. Extreme stored timestamps/zones may still fail
coordinate-local projection (for example, that final finite UTC microsecond at
Athens coordinates). This existing conversion limitation is outside the bounded
successor-arithmetic correction; timestamps are not clamped or rewritten (#849).

Single-record editing and deletion use the approved
[protected Location protocol](location-mutations.md). Owner detail publishes
same-snapshot originals, signed 15-minute execution authority and raw damaged-row
delete proof. Commands compare selected originals and commit effects plus a
recoverable terminal receipt atomically. Moving coordinates preserves the exact
capture instant, replaces obsolete addresses through optional authorized lookup
and preserves explicit Web manual input. Unknown outcomes retain drafts and
immutable attempts; finite server receipts never expire phone work.

Old `PUT /api/location/{id}`, `DELETE /api/location/{id}` and unconditional Web
Edit POST refuse with `protectedMutationRequired`. Current Web Edit, inline
Activity and per-row deletion use protected commands. Genuine cookie/antiforgery
bulk tools require explicit `operationScope:bulk`; they use Apply-time membership
and final locked Notes for append, without automatic uncertain replay or
single-record receipts. Web Create retains its existing full-form validation.

## Private Trip planning (#789 WB1/WB3)

See [typed planning, coherent owner snapshots and protected Set/Clear](trip-planning.md)
for the format-1 contract, privacy, mutation originals, migration and separately
owned mobile companion. The optional cookie/antiforgery
`POST /api/trips/{tripId}/editor/planning/check` reads one coherent saved owner
snapshot and returns `planning-check-1` inventory, independent findings and
revalidated private setup. It performs no planning write or provider call.
The reply includes current read-only `estimateSources` and per-pair
`movementEvidence`; relevance confirmation retains the displayed dependency.
Optional transfer `arrivalDeadline` uses the structured value contract only in
private check setup. Results distinguish saved intended arrival from arrive by;
stored End never becomes a deadline. No planning mutation/export schema changes.
See [check request/response, bounds and reuse](trip-planning.md#optional-web-checks-wb3).
Public full Trip reads retain their reusable audience.

### Mobile Check plan

`POST /api/trips/{tripId}/planning/check` requires HTTPS, a valid owner bearer
and the User role. Send `{}` as `application/json` to assess the current saved
Trip. Use WB3 setup for a repeat check (256 KiB maximum). A complete 200
`mobile-planning-check-1` response uses shared `parentWindowLists` and required
zero-based `inventory[].parentWindowListIndex`. The uncompressed JSON limit
is 4 MiB inclusive. HTTP 503 `planning-check-too-large` has no assessment.
The endpoint rechecks authority before disclosure and always uses private,
no-store responses. See [wire examples, confirmation and error handling](trip-planning.md#mobile-owner-check-plan-1083).

## Owned Trip Region and Place integrations

The general Trip API supports selected **bearer-owned** plan operations used by
Mobile and custom integrations. `GET /api/trips` lists the caller's Trips;
canonical public GET routes are discovery `/api/trips/public`, images
`/api/trips/public/{id}/images`, detail `/api/trips/{id}` and boundary
`/api/trips/{id}/boundary`. Public Trips permit anonymous reads. Discovery and
images expose only public Trips, even to an owner; private images return 404.
Private detail/boundary reads require a valid API token belonging to the Trip
owner; cookie ownership alone is insufficient for those actions.
Holding a token does not supply User cookie authority for the Vue editor.

Full detail reads use a fresh context and one read-only PostgreSQL Repeatable Read
snapshot for the root, all children and private bearer token/account resolution.
Public detail skips token lookup. Its 200 response adds the opaque
`X-Wayfarer-Offline-Source` selector from the same snapshot. It proves neither
bearer identity nor storage permission. Use a separate authenticated
`GET /api/trips/{id}/offline` for a deliberate read-only download or refresh.
See [Public Trip downloads](mobile-public-trip-offline.md) for wire fields,
saved route checks, permanent retention, omission rules and failure handling.
A concurrent visibility change can leave an in-flight read authorized for the old
public snapshot, but cannot expose later private children through that authority.
Absent Trips remain 404 before token lookup; private denials remain 401. Lookup
admission retains 429/503 with `Retry-After: 5`.

The complete supported graph is eagerly projected and buffered with the configured
MVC JSON options before a successful response. Missing required loaded content,
unusable Area/custom-route geometry or projection failure gives a whole-read 500
(`The trip could not be loaded.`), without a reduced graph. Legitimate empty
collections, unlocated Places, nullable endpoints/orders, Area holes, cross-Region
waypoints, fractional measurements and null legacy provenance remain supported.
`centerLat` and `centerLon` remain independently numeric or null, including both
asymmetric combinations. The graph read performs no repairs or domain saves.
Public detail can check live cover previews after the snapshot. Offline
acquisition skips all provider work.

A linked 30-second budget covers connection acquisition, queries, projection and
JSON preparation, with transaction-local `transaction_timeout = '30s'` as a server
backstop. The snapshot and fresh context end before response transfer; cleanup has
an independent five-second budget. Deadline/database failures cannot qualify as
200. Caller cancellation propagates from the action; delivery after disconnect
is not guaranteed. This read does not repair already committed writer anomalies
or establish a client revision/conditional-write protocol (#853).

Trip detail exposes the stored `updatedAt` as a **best-effort freshness hint**:
a changed value can justify refetching, but equality does not prove every nested
field is unchanged. Wall-clock stamping is not a universal, guaranteed monotonic
aggregate revision. No `version`, ETag, optimistic concurrency condition or
synchronization cursor is promised.

| Operation | Route | JSON input |
| --- | --- | --- |
| Create Region | `POST /api/trips/{tripId}/conditional/regions` | Complete original Region/canonical identity/order set and `value`; see [checked creation](trip-creation.md). |
| Update Region | `PATCH /api/trips/{tripId}/conditional/regions/{regionId}` | Authored `name`/`notes` with matching client originals; see [Region scalars](#protected-region-scalars-853-slice-4). |
| Order Regions | Prepared `PUT /api/trips/{tripId}/conditional/regions/order` | Complete original normal-Region material/vector and canonical identity/order; see [protected Region ordering](trip-region-order.md). |
| Delete Region | Preview/confirmed POST `/api/trips/{tripId}/regions/{regionId}/deletion-preview` and `/deletion` | Explicit four-way Place/Area disposition and expiring content approval; see [Region deletion](region-deletion.md). |
| Create Place | `POST /api/trips/{tripId}/conditional/places` | Original destination and complete nullable Place order set; absent fallback additionally needs Region-set proof. See [checked creation](trip-creation.md). |
| Update Place | Conditional scalar PATCH or prepared coordinate/move/order actions | [Supported Place contracts](trip-place-structure.md); unconditional Place PUT rejects without mutation. |
| Delete Place | Preview/confirmed POST `/api/trips/{tripId}/conditional/places/{placeId}/deletion-preview` and `/deletion` | Content-bound confirmation even without dependents; see [Place deletion](trip-place-deletion.md). |
| Delete Area | `POST /api/trips/{tripId}/conditional/areas/{areaId}/deletion-preview`, then the typed `/deletion/receipt` routes | Exact Area and sibling originals, then a separate confirmation bound to the reviewed survivor order. |

The supported Web and bearer creation contracts, examples, acknowledgement rules,
atomic footprints and unknown-outcome holds are documented in
[checked Region/Place creation (BD2-06/07)](trip-creation.md). Both older bearer
POSTs reject unconditional creation. Current Web uses the protected creation URLs;
no new client falls back to unconditional creation. Server-generated identities
are not durable retry receipts.

The bearer Area deletion preview accepts `expected.area` with the exact owner
`id`, `regionId`, `displayOrder`, `name`, `notes`, `fillHex`, `geometry`, and
`planning` (use `geometryIdentity` for `geometry`). Include every sibling,
including the target, with `id` and nullable `displayOrder` in `expected.areas`. Input order is
irrelevant. The private, no-store preview rechecks the incoming bearer and
returns a ten-minute `confirmation` and `survivingAreaIds`. The latter excludes
the target and uses saved numeric order with nulls last, then database Name
collation, then ID. It is empty for the last Area. A late credential denial
returns `401 mutation-authority-unavailable` without impact or confirmation.

Under the same Area path, issue a permit with `POST deletion/receipt/operations`,
then submit the frozen `receiptContract: "trip-region-place-area-receipt-1"` and
`confirmationToken` with `X-Wayfarer-Trip-Attempt` to `POST deletion/receipt`.
Do not submit `survivingAreaIds`. A changed surviving sequence or an eligible
pre-change approval returns `409 area-deletion-preview-stale`. Saved photo loss
requires Web review (`409 photo_loss_web_review_required` on bearer). Web keeps
its existing preview keys and binds the order internally. Successful deletion
preserves the Region and commits `result.areaOrder.items` with positions 1 through
N. Exact replay and `GET deletion/receipt/operations/{operationId}` recover the
recorded result and freshness, including retained pre-change receipts.

Trip/Region/Place IDs are GUIDs. The authenticated account must own the Trip and
related Region. Same-Trip Place moves, coordinates and complete ordering use
[prepared conditional actions](trip-place-structure.md). Web conditional Region
center edits use one `center` coordinate pair with its
original evidence. Values must be finite and in inclusive WGS84 bounds. Bearer
Region scalars select Name/Notes only. Returned coordinate arrays use
`[longitude, latitude]`; absent or historically nonfinite Points project as null
without repairing storage.

PostgreSQL enforces one exact-name `Unassigned Places` Region per Trip,
independently of owner/order. Creation preserves existing canonical stored order;
historical repair requires separate authority. See
[database rollout](database.md#canonical-unassigned-places-region-rollout-842).

Web Trip creation commits the Trip and one server-owned order-0 fallback in one
graph save. Form child graphs are excluded. Failed/cancelled graphs are cleared
before the normal error audit can save again. Image warm-up runs after commit;
a scheduling failure retains the created Trip and redirect with a warning.
Native/generic imports reject duplicate exact-name fallbacks with the existing
422 `validation_failed` envelope before replacement or graph mutation. Cloning
rejects such malformed source aggregates before creating a destination. Native
v2/v3 and clone compatibility still permit missing fallbacks; existing canonical
orders, metadata and ordinary Region names retain their meaning.

Unconditional Region PUT rejects all owned payloads with 409
`mutation-originals-required`, including canonical metadata and empty/no-op
requests. Supported bearer conditional Region editing permits canonical Notes
while protecting its name and order. The Web editor retains its restriction on
canonical Region edits; canonical deletion remains forbidden (403).

Place scalar edits use selected originals and exact dirty intent. Coordinate,
move, complete vector and combined Web contracts, atomic effects and safe
conflict/unknown semantics are documented in [conditional Place structure](trip-place-structure.md).
No supported client falls back to an unconditional Place writer.

Place and Region destruction require nonmutating preview followed by an explicit
confirmed POST, including targets without dependents. Approval binds material
content, ordering and actual lifecycle effects, and expires after ten minutes.
The participating unconditional DELETE adapters reject without mutation; an
identity-only header cannot authorize them. Known precommit rejection requires
fresh review; lost/unclassified replies remain unknown without blind replay.
See [Place deletion and mobile requests](trip-place-deletion.md),
[four-way Region deletion](region-deletion.md), [checked creation examples](trip-creation.md)
and [prepared Place examples](trip-place-structure.md).

Supported bearer scalar edits use the original-aware Trip metadata, Region,
Area Notes and Segment Notes contracts below. Public discovery, public-Trip
cloning, Mobile Group, recent-visit, hosted-routing and SSE families retain
membership, ownership,
visibility and provider gates. These are limited API contracts, not unrestricted
account access or full Web editor parity; Web invitations, provider backfill,
account/admin tools and editor mutations keep their cookie/role/antiforgery rules.

## Trip replacement protection

An owner updating an existing Trip from a personal native file starts a new
comparison even if IDs and text survive unchanged. Ordinary saves keep the
comparison. The database supplies a marker for new Trips and rotates it on
each committed native replacement. Exact historical replay does not rotate it.
The private `replacementBase` combines this marker with a scope bound to the Trip,
its lifetime and the installation's proof authority. Never put it in export
files or use it for authorization, freshness or proof of consent.

### Capture with the displayed originals

Send exactly one `X-Wayfarer-Trip-Replacement: 1` on these authorized GETs.
A supporting response includes one top-level `replacementBase` in the same
private, non-cacheable snapshot, including for empty collections. Here
`T` means `/api/trips/{tripId}` and `C` means `/api/trip-compositions`.

| Editor | Qualified reads |
|---|---|
| Web owner | `T/editor`, `T/editor/metadata/conditional` (both contracts) |
| Bearer owner | `T/planning` (also with photo context), `T/planning?contract=trip-region-place-area-receipt-1`, `T/conditional/segments/originals` |
| Destination of Apply or Copy | Web `C/{id}`, `C/{id}/current`, `C/copy-preview`. Bearer `/api/trips/compositions/{id}`, `/api/trips/copy-preview` |

Require `r1.`, 64 lowercase hex characters, a dot and a lowercase nonzero
hyphenated UUID. Compare the whole string exactly. Equal scope with a different
marker identifies replacement. A changed or unavailable scope means continuity
is unknown. Neither a public read nor a preview of a move, route, Schedule or
Check plan establishes this comparison. Combine originals only with matching
bases and compatible context. Recheck source access separately for Copy.

### First execution and recovery

These rules extend the field contracts below, including their older examples
and session-only descriptions. First-party editors use receipts. Retained
plain conditional calls still need the same base for affected changes.

* Protect selected Notes on Trip, Region, Place, Area and Segment, including
  explicit clears, mixed metadata, moves and combined saves. Preserve field
  spelling (`notes` on bearer scalars, `notesHtml` on Web). An independent
  route with no Notes intent stays independent. A complete Segment aggregate
  can replace even nullable Notes. Protect every Planning Set or Clear.
* Protect Apply and Copy when reusing an existing destination object with a
  Notes or Planning choice, including edits, clears, nested selections and
  Apply's Trip root. Keep the destination base alongside the original context.
  New objects and unselected fields remain independent. Native import itself
  keeps its own review, consent and receipt rules.
* Freeze exactly one top-level `replacementBase` alongside `receiptContract`
  in the affected JSON body before hashing. Retain all original values,
  dependencies, confirmations and size limits. Use the existing operation
  identity, digest and scope. Add exactly `"replacementCheck":1` to the issue
  JSON. Require that literal numeric echo and the complete validated 200 permit
  before dispatch. Strip only the validated echo for existing permit readers.
  Unknown or duplicate keys, invalid versions and malformed values fail closed.
  Use current authorization, Web antiforgery and dispatch requirements, and
  `X-Wayfarer-Trip-Attempt` with the original proof. Plain calls omit the
  receipt and issuance steps.
* For a valid affected first attempt a missing or unequal base yields private
  HTTP 409 `mutation-base-stale` with correlated terminal unapplied evidence.
  This includes no-ops and older permits. No sibling change applies. Plain
  calls get 409 `trip-write-upgrade-required` for omission or
  `mutation-base-stale` for mismatch, without a receipt. Existing access,
  missing-target and retired-route rules still apply. Stale alone cannot
  identify the cause. Retain the draft for explicit review and a new Save.
* For uncertain delivery use the original proof on GET at the issuance path
  plus `/{operationId}`. Issue at the write path plus `/operations`, or beside
  lifecycle `/write`. Current-authority history precedes graph, expiry and
  new intent checks on exact replay. Match the entire identity and settle only
  that submitted generation, even after disappearance. Keep later input.
  A saved result describes the past. Read current values separately. Expiry,
  refusal by an older server and lost replies do not establish non-execution.
  Retirement only rules out future effects. After database restore prior
  proofs cannot settle or authorize retries against the new authority.

### Kotlin client example

For bearer subject `u`, use Trip `11111111-1111-4111-8111-111111111111` and
PATCH `T/planning/place/22222222-2222-4222-8222-222222222222/receipt`.
This illustrative Clear has no trailing newline.

~~~json
{"receiptContract":"trip-planning-receipt-1","replacementBase":"r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444","expected":{"parentId":"33333333-3333-4333-8333-333333333333","planning":null},"operation":"clear"}
~~~

Hash each UTF-8 frame prefixed by its four-byte big-endian byte count in
order of contract, `planning-save`, `bearer`, subject, Trip ID, `place`, target
ID and exact body. POST the following to the PATCH path plus `/operations`.

~~~json
{"contract":"trip-planning-receipt-1","requestDigest":"sha256:7cf16533a0bfc6ed3823e8fed67f2f1772ef4328164d2f99c888543fc1cd3162","replacementCheck":1}
~~~

WayfarerApp owns offline custody and device qualification separately. Decode
strictly before mapping JSON to Kotlin types that collapse duplicate keys.
Keep the original owner envelope with the draft, scoped by installation and
account. Persist the exact encoded bytes, route, permit and generation before
sending. Never rebuild them from a refreshed DTO. Without a supported read
or issuance echo, browse and keep input unsent. Never downgrade. Preserve
drafts and uncertain attempts across omission, restart and sign-out, isolating
other accounts. Distinguish missing content from deliberate discard. Recheck
ownership and show current versus proposed values before explicit adoption.
An intervening change invalidates that review.

## Protected Trip metadata (#853 Slice 3)

Two opt-in routes share one PostgreSQL original-value comparison and dirty-field
commit. This slice protects Trip Name/Notes and the existing Web Trip settings
form; it does not qualify other entity mutations or finish #853.

| Writer | Protected route | Selected fields and authority |
| --- | --- | --- |
| Bearer | `PATCH /api/trips/{tripId}/conditional` | `name`, `notes`; current active incoming token and Trip owner. Cookie alone is insufficient. |
| Web settings | `PATCH /api/trips/{tripId}/editor/metadata/conditional` | `name`, `notesHtml`, `isPublic`, `coverImage`, `center`, `zoom`; active User cookie, ownership and antiforgery. |

Send `expected` and `changes` with the [applicable comparison](#trip-replacement-protection). Include only authored
fields, with a separately present **original** value for every effective changed
field. Unknown, duplicate, wrongly cased or malformed keys and empty effective
changes return 400 `mutation-request-invalid`. New names are trimmed and contain
1–200 characters. Omitted/null desired Notes means Unchanged; present `""` means
Clear. Original Notes can be null, and null differs from empty. Rich HTML uses the
existing shared sanitization/normalization; data-image input is rejected.

For example, clearing originally null Notes uses:

~~~http
PATCH /api/trips/{tripId}/conditional
Authorization: Bearer <token>
Content-Type: application/json

{"replacementBase":"r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444","expected":{"notes":null},"changes":{"notes":""}}
~~~

Web metadata responses add `originalValues`, preserving normalized nullable
`notesHtml`, exact original cover URL and both nullable center coordinates.
The existing non-null display `notesHtml` and all other display fields remain
compatible. Pin each edited field's `originalValues` when editing starts; never
infer an original from an empty display default or replace it merely because
props refreshed. Web expected/changed cover uses `{rawUrl: ...}` or null. Expected
center can contain independently nullable latitude/longitude; a desired center
is a finite WGS84 pair or null to clear both. Zoom remains nullable or 0–19.
Publication becoming private atomically disables ShareProgress; both existing
share-progress toggles guard their final write against current publication.

Comparison uses fresh state after the final Trip row lock, with current owner,
active account and, for bearer, a still-valid locked incoming credential. A stale
selected field returns 409 `mutation-base-stale`, with zero domain writes or
thumbnail/warm-up effects and no disclosure of current values. Disjoint dirty
fields survive in either save order. Definitively unapplied database contention
can return `mutation-contention`. Missing or non-owned targets remain concealed
404; unavailable authentication is 401. Existing role/antiforgery denials remain.

Bearer 200 contains `contract: "bd2-1"`, `success`, `applied` and canonical
`trip: {id,name,notes,updatedAt}` after commit. An equal desired value can return
`applied:false`; it does not prove a new Clear occurred. Web retains the existing
`EditorMutationResult` metadata/affected slices, URLs and warnings. Thumbnail
invalidation and the respective Web/bearer image warm-up policies follow a
confirmed successful commit. `updatedAt` is advisory and is never the condition.
These responses are neither a coherent full Trip baseline nor durable receipts.

On conflict, the current Vue form retains authored fields, original comparisons
and the visible error through refreshes. New edits or map captures made during a
save survive its older response. An explicit resolution must review and adopt
a new base and compare again; there is no force-overwrite or automatic rebase.
A missing route/original-value contract holds the save without falling back to
an unconditional endpoint. A lost reply or cancellation does **not** prove no
effect and must not trigger blind replay.

The metadata owner retains an immutable snapshot of each submitted conditional
request separately from confirmed originals and the latest authored fields
(#853 F2). Pending or uncertain metadata keeps the draft/navigation obligation
even when a newer reversal equals the old baseline. Transport/server failures,
unreadable bodies and unusable or wrong-Trip acknowledgements show **Trip settings
change not confirmed**. Save, Save & Exit and Cancel / Reset are held; parent
refresh and closing/reopening settings cannot erase the attempt or latest values.
A fresh read cannot establish that the predecessor is terminal. A valid reply
correlated with that request advances confirmed originals and preserves newer
edits, which can then be saved explicitly. Before adoption, the reply must match
the immutable submitted Name, cover, publication, center and zoom changes with
.NET whitespace trimming for Name/desired cover, nullable center clearing and
the derived sharing disable when making private. Unsubmitted fields
may reflect disjoint concurrent edits; newer draft values never validate an older
attempt. Mismatches in these comparable fields retain uncertainty without replay
or Saved. Notes must supply typed, complete originals consistent with their display
projection, within the same Trip and correlated immutable attempt. The client and
server HTML policies can still differ for historical/raw input (for example,
unsupported tags or image-proxy canonicalization). The shared Tiptap authoring
surface now uses the server's finite link schemes, fonts and alignment choices.
The response supplies no canonical submitted-Notes echo or digest, so it does not
establish exact submitted-Notes equality for nonempty HTML. An explicit empty
Clear must return empty Notes. Otherwise, client validation uses the existing
display/original consistency check rather than duplicating the server sanitizer.
For nonempty submissions, an internally consistent unrelated same-Trip Notes
reply remains a synthetic M1 limitation; no emitting server path is demonstrated. Malformed or
inconsistent Notes replies still hold before adoption.
Cover display validation follows the server's Unicode whitespace rule: U+0085
projects to null, while U+FEFF remains material. Blank stored covers display as
null, separately from exact `originalValues.coverImage`; acknowledgement validation never
normalizes those originals. These checks are defensive client validation, not
evidence that the server emits inconsistent submitted values. Validation, authentication,
authorization, unavailable-route/scope and conditional-conflict rejections from
this endpoint are definitive no-write failures and remain correctable. No
automatic retry or synthesized originals are used.

In the older session-only workflow, **Leave without saving** abandons retained metadata and other unsaved
edits after a warning: the earlier request may still finish, and leaving does
not undo it. Staying retains the hold. Refresh/reset is not abandonment. This
state exists only in the mounted editor; leaving/reloading loses it, with no
durable cross-reload recovery. A superseded Save & Exit continuation cannot
navigate over another draft, even when its delayed acknowledgement succeeds.
The conditional metadata endpoint and database transaction are unchanged.

The existing Web Trip Settings sharing owner also retains its submitted sharing
attempt separately from the confirmed baseline and latest checkbox choice
(#853 C3). An in-flight or uncertain attempt keeps navigation protection active
even if a newer disable equals the old baseline. Network/server failures or an
unusable sharing acknowledgement show **Sharing change not confirmed**; subsequent
Save and Save & Exit cannot dispatch again, report Saved or navigate. Metadata
refresh, reset and closing/reopening the settings surface do not retire that
attempt or overwrite the latest choice. Explicit validation/authentication or
authorization rejection remains an ordinary correctable save failure.

The bounded available action is **Leave without saving**, with confirmation that
the earlier request may still finish and the retained choice will be lost.
Staying preserves the hold; leaving is deliberate abandonment, not reconciliation
or remote rollback. There is no cross-page/reload persistence, retry, corrective
replay, receipt or terminality guarantee. A fresh read, timeout, fetch abortion
or reopened surface does not supply terminal evidence. A genuine successful
sharing reply advances the baseline while retaining a newer disable; its next
explicit save still works. The sharing endpoint and database write are unchanged.
Discarding or closing the initiating settings session revokes its pending
Save & Exit continuation without retiring the sharing attempt or rejecting a
valid acknowledgement. A still-current save uses the shared navigation check
against all current unsaved editor drafts before exiting.

### Rejected unconditional writers (#853 reconciliation F1)

The coordinated new backend/Web and rewritten mobile release uses the protected
contracts below. Each retained route in this inventory rejects an authenticated,
owned request with **409** `mutation-originals-required`, including empty/no-op
payloads. Rejection performs no domain save, freshness stamp, warm-up or thumbnail
invalidation and returns no current private values. Missing or foreign scope is
concealed with 404; invalid/missing authority still rejects, and Web mutations
still require the User cookie and antiforgery. Malformed bearer DTOs can reject
with 400 before the action. No originals are synthesized or unprotected fallback
performed.

| Rejected route | Supported original-aware replacement |
| --- | --- |
| `PATCH /api/trips/{tripId}/editor/metadata` | `PATCH /api/trips/{tripId}/editor/metadata/conditional` |
| `PUT /api/trips/{tripId}` | `PATCH /api/trips/{tripId}/conditional` |
| `PUT /api/trips/{tripId}/editor/regions/{regionId}` | `PATCH /api/trips/{tripId}/editor/regions/{regionId}/conditional` |
| `PUT /api/trips/regions/{regionId}` | `PATCH /api/trips/{tripId}/conditional/regions/{regionId}` |
| `PUT /api/trips/{tripId}/editor/areas/{areaId}` | `PATCH /api/trips/{tripId}/editor/areas/{areaId}/conditional` |
| `PUT /api/trips/areas/{areaId}` | `PATCH /api/trips/{tripId}/conditional/areas/{areaId}` (Notes) |
| `PUT /api/trips/segments/{segmentId}` | `PATCH /api/trips/{tripId}/conditional/segments/{segmentId}` |

The current Vue callers already select these protected routes. Trip publication,
cover and map view; Region cover and center; and Area Name, Fill and Polygon remain
authored through their existing Web conditional contracts. Original-aware complete
Region ordering and existing Area ordering remain separate actions. Segment
route/Notes combined saves retain their single protected transaction. Rejecting
these seven adapters does not widen bearer fields or change excluded standalone
Area geometry behavior. There is no old-client compatibility adapter or notice.

F2's mounted-client correction is described above. The F1 route disposition alone
does not accept C1/C2/C5 or close #853; fresh independent review remains required.

## Protected Region scalars (#853 Slice 4)

The current Web Region form and opt-in bearer scalar action share one locked
compare/apply authority. Only authored fields enter `changes`; every effective
field needs its pinned original in `expected`. `UpdatedAt` is not a condition.

| Writer | Protected route | Allowed fields and authority |
| --- | --- | --- |
| Bearer | `PATCH /api/trips/{tripId}/conditional/regions/{regionId}` | `name`, `notes`; active incoming bearer, active account and owned Trip/Region. |
| Current Web form | `PATCH /api/trips/{tripId}/editor/regions/{regionId}/conditional` | `name`, `notesHtml`, `coverImage`, `center`; User cookie, active account, ownership and antiforgery. |

For example, changing Notes without replaying an untouched Name, cover or center:

~~~json
{"replacementBase":"r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444","expected":{"notes":null},"changes":{"notes":"<p>New notes</p>"}}
~~~

Omitted/null desired Notes means Unchanged; present `""` means Clear. Originals
distinguish null from empty and use the shared normalized rich HTML. Names are
trimmed and nonblank; ordinary Regions cannot adopt `Unassigned Places`, ignoring
case and surrounding whitespace. Bearer can edit the reserved Region's Notes
only. The reserved Web Region remains noneditable. Order and children are never
writable through these scalar operations.

The Web Region DTO adds `originalValues` containing `name`, nullable `notesHtml`,
the exact stored `coverImage: {rawUrl}` or null, and `center: {latitude,longitude}`
or null. Existing display fields remain compatible. Cover changes use a trimmed
absolute HTTP(S) URL or null to clear; center changes use a finite WGS84 pair or
null to clear. The Vue draft owner pins originals per field, adopts only clean
fields on refresh, and retains newer authored edits across a delayed reply.
Conflict feedback and dirty originals survive unrelated updates. Reset/discard
explicitly adopts the current visible base; the next save still compares it.

The server locks Region then parent Trip in lifecycle order, uses fresh persisted
values, and locks/revalidates the current active account and incoming credential
after waits. It updates only requested Region properties and a current-safe Trip
timestamp in one transaction. No Region order, child, route, provenance or
measurement is changed. Missing/foreign scope returns concealed 404; changed
original parent scope returns 409 `mutation-scope-stale`; stale selected fields
return 409 `mutation-base-stale`; confirmed unapplied contention can return
`mutation-contention`. Invalid/duplicate/unknown/ambiguous input is 400. Rejected
operations perform no image/cache work. Bearer retains its existing post-commit
warm-up policy; Web Region saves retain their existing lack of external warm-up.

Bearer success returns `contract: "bd2-1"`, `success`, `applied` and a canonical
`region` DTO. An already equal desired value can return `applied:false`. Web keeps
`EditorMutationResult` with the changed Region in `data` and `affected.regions`.
These plain responses have no durable receipts. Current Web writes use the receipt route. Lost replies and
cancellation remain uncertain to the client and never authorize blind replay.
For a plain Region call, an uncertain save holds the draft and
further saves until explicit review/reset or discard. It supplies no durable
receipt, cross-reload recovery or settlement of the separate Trip-sharing debt.

**Writer disposition:** the bearer and complete Web Region PUTs reject without
mutation; see the [seven-route inventory](#rejected-unconditional-writers-853-reconciliation-f1).
Current Vue uses the conditional PATCH and fails closed for missing original
evidence. Region ordering uses the [paired BD2-11 contract](trip-region-order.md);
individual unconditional order writes reject. Protected canonical Region rules
and current-safe freshness are unchanged. No native mobile qualification is claimed.

## Protected Area editing (#853 Slice 5)

Current Web Area saves and opt-in bearer Notes share one PostgreSQL compare/apply
boundary. Supply original Region identity and only authored dirty fields:

| Writer | Protected route | Selected fields and authority |
| --- | --- | --- |
| Bearer | `PATCH /api/trips/{tripId}/conditional/areas/{areaId}` | `notes`; active incoming token, account and current owned Area → Region → Trip. |
| Current Web form | `PATCH /api/trips/{tripId}/editor/areas/{areaId}/conditional` | `name`, `notesHtml`, `fillHex`, `geometry`; active User cookie, current ownership and antiforgery. |

~~~json
{"replacementBase":"r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444","expected":{"regionId":"original-region-guid","notes":null},"changes":{"notes":"<p>Authored notes</p>"}}
~~~

Each effective changed field requires an independently present original. Notes
originals use the shared normalized rich HTML while preserving null versus empty;
desired Notes omitted/null means Unchanged, `""` means Clear. Data-image sources
are rejected and desired rich HTML is sanitized. Web Name remains trimmed and
nonblank; Fill uses the existing `#RRGGBB` validation and lowercase persistence.
Unknown/duplicate fields, empty effective changes and writable parent/order fields
are rejected with 400 before any domain writes or cache work.

The compatible editor Area projection adds `originalValues`: original `regionId`,
`name`, nullable `notesHtml`, exact stored nullable `fillHex`, and `geometry`
comparison evidence. Display Notes/Fill keep their existing empty/default values.
Geometry evidence is `area-polygon-1:` followed by uppercase SHA-256 of fixed
little-endian EWKB with SRID. It retains every XY double, exterior/interior ring,
hole, vertex order and orientation; no rounding or topological normalization is
performed. It is a narrow persisted Polygon comparison, not authorization or an
aggregate revision. For a geometry change, put that original string in
`expected.geometry` and the full authored GeoJSON Polygon in `changes.geometry`.
Desired geometry retains finite paired `[longitude,latitude]` WGS84 positions,
closed rings and existing Polygon validation. Notes-only saves need no geometry
evidence and neither replace nor normalize the current Polygon.

The transaction locks Area → current Region → current owned Trip, consistent with
#848 keep/delete ordering, then locks/rechecks the active account and incoming
bearer credential after waits. It compares original parent identity and selected
fields using fresh untracked rows. Only selected Area columns plus a current-safe
Trip `UpdatedAt` are written in the same commit; sibling orders, Region scalars,
Places, Segments, waypoints, provenance, measurements and visits remain unchanged.
An Area kept in canonical Unassigned Places remains editable; its old parent base
returns 409 `mutation-scope-stale`, never a move back. Stale selected fields return
409 `mutation-base-stale`; confirmed unapplied contention can return
`mutation-contention`. Missing/foreign scope is concealed with 404 and unavailable
current authority returns 401. Known failures write no domain rows or warm-up work.

Bearer 200 returns `contract: "bd2-1"`, `success`, `applied` and canonical `area`;
Web retains `EditorMutationResult`, with the Area in `data` and `affected.areas`
and no order replacement. A desired value already equal to current can return
`applied:false`. Bearer image warm-up runs only after an applied commit; Web Area
saves continue to schedule no external work. These are committed results, without
durable receipts: cancellation or commit/reply loss remains uncertain to callers.

The Vue Area owner pins field originals independently of props, adopts only clean
fields on refresh and retains newer draft/map Polygon edits and explicit reversals
across a delayed acknowledgement. Parent drift cannot silently adopt a new Region.
Conflicts/validation preserve drafts; uncertain results hold further saves in the
current session until explicit current-state review/reset or discard. Neither
reset nor discard proves that an earlier uncertain write failed. Existing polygon
map-work Done/Cancel and Area create/delete/order workflows remain in place.
Missing originals or an unsupported conditional route fail closed with no PUT
fallback.

**Writer disposition:** bearer and complete Web Area PUTs reject without mutation;
see the [seven-route inventory](#rejected-unconditional-writers-853-reconciliation-f1).
The separate cookie/antiforgery `PUT /api/trips/{tripId}/editor/areas/{id}/geometry`
remains ownership/parent scoped and writes only Geometry plus Trip freshness,
preserving Notes. It remains unprotected for competing Geometry replacements,
as excluded from the fixed Area Notes operation. Current-form combined scalar/
Polygon saves use the conditional route atomically. No schema migration or native
mobile qualification is included; #853 remains incomplete and open.

## Protected Place scalars (#853 Slice 7)

| Writer | Route | Authority / write intent |
| --- | --- | --- |
| Opt-in bearer | `PATCH /api/trips/{tripId}/conditional/places/{placeId}` | Active incoming bearer and account; selected `name`, `notes`, `iconName`, `markerColor`. |
| Current Web scalar-only form | `PATCH /api/trips/{tripId}/editor/places/{placeId}/conditional` | User cookie plus antiforgery and current active owner; `notesHtml` maps to the same canonical Notes. |
| Current combined Web edit | `PUT /api/trips/{tripId}/editor/places/{placeId}` | [Prepared original-aware lifecycle save](trip-place-structure.md), including authored scalars. |
| Unconditional bearer Place PUT | `PUT /api/trips/places/{placeId}` | Rejected with `mutation-originals-required`; supported callers use conditional actions. |

~~~json
{
  "replacementBase": "r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444",
  "expected": {
    "regionId": "f948ab48-615c-4eb4-abbb-fbf226402281",
    "notes": null,
    "iconName": null
  },
  "changes": {"notes": "<p>Authored notes</p>", "iconName": "marker"}
}
~~~

`expected.regionId` is required original-parent evidence, never writable. Each
selected scalar needs its own present original. Notes compare the exact published
`RichNotes.Normalize` value, preserving null versus empty; icon/color originals
preserve nullable storage rather than rendered `marker` / `bg-blue` defaults.
Desired Notes omitted/null means Unchanged; `""` clears; nonempty HTML is sanitized.
Names are trimmed, nonblank and contain no null characters; PostgreSQL text has
no length cap. Invalid Unicode escapes also reject with 400.
Desired icons/colors must belong to the existing editor catalogs. Explicit
`marker` / `bg-blue` resets are valid; omitted fields never normalize storage.
Duplicate, unknown, wrong-case, nested, malformed, structural or empty-effective
requests return 400 without effects. No protected client falls back to PUT.

Both PATCH routes share one PostgreSQL transaction: Place → live Region → Trip,
then current account and incoming bearer credential validation after waits. This
uses the child/parent suffix of the lifecycle/Segment lock order without taking
profile/Segment locks. Compare selected originals and original parent, update only
authored scalar columns plus current-safe maximum Trip `UpdatedAt`, and commit
once. Same-field or parent drift is a nonleaking, definitively unapplied 409;
foreign/missing Place/Region/Trip remains concealed with 404. Disjoint edits survive
both orders. Unrelated coordinates, Address, enrichment, routes, orders and visits
do not cause scalar conflicts while the parent remains valid. #848 keep-to-
Unassigned invalidates the old parent proof; an explicitly reviewed new parent
can be used there.

No geometry, Address, enrichment/provenance, membership/order, sibling, visit,
Segment/waypoint, route/provider or measurement columns are written; no geocoding
or provider lookup occurs. Existing bearer Place image warm-up runs only after an
applied commit. The Web path retains its existing no-warm-up behavior. Bearer
success returns `contract: "bd2-1"`, `success`, `applied`, and canonical `place`
(`id`, `regionId`, `name`, `notes`, `iconName`, `markerColor`). An accepted no-op
returns `applied:false` without mutation SQL or warm-up. Web returns the existing
complete `EditorMutationResult<EditorPlaceDto>` with matching `data` and
`affected.places`, unchanged orders/IDs/visits and the normal warnings contract.

Editor Place publication adds `originalValues` with `regionId`, `name`, nullable
canonical `notesHtml`, nullable `iconName` and nullable `markerColor`. The draft
owner pins these separately from parent props, follows clean-field refreshes and
retains dirty/newer intent and in-flight reversals. Coordinate picks stay temporary
until Done; Cancel preserves clean refreshed coordinates and existing authored
fields, so a subsequent Name-only save still uses conditional PATCH.

Before any parent/original/preview/Saved adoption, the client validates the matching
complete Place, including nullable `resolvedFeatureName` / `resolvedFeatureType`
when present. All Place saves reject Region/Area/Tag mutations and unrelated
metadata, options or orders. Complete lifecycle saves may publish unique Place
orders, dependent Segments, unique Segment order and visit progress; scalar PATCH
cannot publish those effects. Create requires only its target Region's Place order.
Prepared combined updates require the exact submitted source/destination vectors
and every changed Place DTO; unrelated-only, omitted-member, duplicate or oversized
footprints reject. Source membership and the target's full material original must
match the edited base. Coordinate effects require complete Segment order and visit
progress projections, even when no Segments are affected. Malformed success replies
retain intent and the prior comparison baseline under an unknown-outcome hold,
without Saved or another HTTP attempt.

Late replies from discarded/superseded sessions are retired. Correctable 400/409
retains originals and content; network/408/500/incomplete-200 outcomes hold the
draft against blind replay. Explicit Reset/discard never proves an earlier
operation failed to commit; neither response nor `UpdatedAt` is a durable receipt.

Structural/combined Web saves now use the [BD2-08/09/10 prepared lifecycle
contract](trip-place-structure.md), compare applicable scalar/parent/content/order
and material dependency originals, and commit once. Participating unconditional
Place writers cannot bypass those protections. Final #853 C1/C2/C5 reconciliation,
independent review and maintainer acceptance remain separate gates.

## Protected Segment Notes (#853 Slice 6 and C4)

| Writer | Route | Selected intent |
| --- | --- | --- |
| Opt-in bearer | `PATCH /api/trips/{tripId}/conditional/segments/{segmentId}` | `expected.notes` and `changes.notes`; current active incoming token/account and owned Segment → Trip. |
| Current Web Notes-only form | `PATCH /api/trips/{tripId}/editor/segments/{segmentId}/conditional` | `expected.notesHtml` and `changes.notesHtml`; User cookie, current active account/ownership and antiforgery. |
| Current Web route/combined edit | `PUT /api/trips/{tripId}/editor/segments/{segmentId}` | Strict `segment-route-notes-1` dialect with `originalRouteToken` and optional authored Notes; one existing transaction. |
| Rejected bearer writer | `PUT /api/trips/segments/{segmentId}` | 409 `mutation-originals-required`; no mutation. Use the protected Notes PATCH. |

~~~json
{"replacementBase":"r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444","expected":{"notes":null},"changes":{"notes":"<p>Authored notes</p>"}}
~~~

Both PATCH routes use the same server-owned compare/apply authority. Originals
must be independently present, exactly matching published normalized Notes,
including the distinction between null and empty. Editor Segment publication
adds `originalValues.notesHtml`; display `notesHtml` still defaults to `""`.
Neither a preview nor `UpdatedAt` nor the aggregate token substitutes for the
original Notes. Desired `""` explicitly clears; null/omitted desired Notes means
Unchanged, rejected here as an empty effective change. Unknown, duplicate,
wrong-case or malformed keys and all non-Notes fields return 400. Desired HTML
uses existing rich-Notes sanitation and data-image rejection.

The PostgreSQL transaction locks Segment → owned Trip, a subset of the existing
profile → Segment → Place/Area → Region → Trip order used by route/lifecycle and
#848 deletion owners. It rereads scope, account activity and incoming bearer
credential after waits. Only Segment Notes and a current-safe maximum Trip
`UpdatedAt` are written, without EF aggregate replay or provider/cache warm-up.
Route geometry, waypoint rows/indices, profile, provider provenance, measurements,
orders and unrelated Trip metadata remain intact. Stale Notes/scope returns a
nonleaking known-unapplied 409; foreign/missing scope is concealed with 404;
revoked/inactive authority cannot write. Precommit contention is reported as 409
only after successful rollback. Cancellation and lost commit/HTTP acknowledgements
are not no-effect receipts and are never automatically retried.

Bearer success returns `contract: "bd2-1"`, `success`, `applied` and `segment`
containing exact `id` and canonical `notes`. A matching desired value can return
`applied:false` without SQL writes. Web keeps `EditorMutationResult` with the
complete Segment in `data`/`affected.segments`, no order replacement, exact nullable
originals, a fresh opaque aggregate token and separate `originalRouteToken`. Tokens expose no raw xmin and are
neither authorization nor durable receipts; token strings can differ even when
their protected row versions match.

The Vue owner selects PATCH only for truly Notes-only intent, pins original
evidence independently of display/props and retains later Notes edits/reversals
across acknowledgements and reactive App/TripSidebar updates. Feedback and parent
slice adoption belong to the originating editor session: explicit discard
retires late success/failure and cannot overwrite a newer completed save.
Uncertain undiscarded attempts remain dirty and held from blind replay; 400/409
remain correctable. Missing original evidence or unsupported PATCH fails closed.
Explicit Reset/reload adopts current displayed server state; discard/reset does
not prove an earlier uncertain attempt failed.

Complete create/PUT acknowledgements, including the confirmed route-clear PUT,
must validate the entire Segment mutation envelope before adopting any draft,
proposal, preview, parent or Saved state. The complete `data` must match the
authoritative `affected.segments` entry, expected Trip/target, nullable Notes
originals, opaque aggregate token and nonempty original route token. Any supplied Segment order must contain
unique IDs; creation requires an order containing the created ID exactly once.
The authoritative order is not compared with possibly stale client membership.
Missing or inconsistent acknowledgements are unknown outcomes even with
HTTP 200. Keep authored Notes, route/proposal, waypoints, manual duration and the
original dependency token, and require explicit review/reset before another save.

If route, proposal or semantic edits begin during a Notes PATCH, their desired
state and original dependency token remain pinned. The acknowledgement holds
further saves for explicit review/reset rather than silently rebasing that route
intent. The same hold preserves later route/proposal edits and reversals begun
during a complete PUT, including through delayed acknowledgements and parent
refresh. The older acknowledgement can publish its committed parent slice but
cannot replace later intent or silently supply it a new route base.

## Independent Segment route and Notes (#853 package R / C4)

The current Web editor sends route/combined edits to the existing PUT using this
strict dialect. Creation retains its complete-draft contract. No bearer route
authoring endpoint is added.

~~~json
{
  "contract": "segment-route-notes-1",
  "originalRouteToken": "server-issued-original-route-proof",
  "fromPlaceId": null,
  "toPlaceId": null,
  "waypointPlaceIds": [],
  "waypointRouteVertexIndices": [],
  "mode": null,
  "estimatedDistanceKm": null,
  "estimatedDurationMinutes": 12,
  "estimatedDurationSource": "Manual",
  "route": null,
  "expected": {"notesHtml": null},
  "changes": {"notesHtml": "<p>Independently authored Notes</p>"}
}
~~~

`originalRouteToken` is purpose/version/user/Trip/Segment-bound evidence from the
original authoritative view. Its fixed material projection covers Segment scope
and order, endpoints, ordered waypoint identities/positions/vertex indices,
geometry, mode/profile identity, exact saved distance/duration/source, complete
provider provenance, and saved anchor Region/Trip scope and geometry. It excludes
Notes and physical xmin. Current profile eligibility/calculation inputs and
proposed anchors still undergo the existing locked validation. A later parent
refresh or proposal preparation never exchanges an old draft's route base.

Notes use their independently pinned exact nullable `originalValues.notesHtml`.
Omit `expected`/`changes` for route-only saves. Missing/omitted/null desired Notes
is Unchanged and never assigns or normalizes stored Notes, including historical
null. A desired string is Set; `""` explicitly clears. Both require an independently
present exact nullable original. Originals are not sanitized into a match;
desired HTML uses the existing sanitizer and rejects embedded data images.

Route and authored Notes originals are compared before mutation in the existing
Serializable transaction with the established lock order and current owner/account
checks. Independent route and protected Notes edits from one original view can
commit in either order, including queued lock waits. Combined edits commit route
effects, Notes and required freshness once. Stale route/dependency evidence returns
`409 segment-route-stale`; stale authored Notes returns `409 segment-notes-stale`.
Either conflict, validation failure, proposal/consent failure or rolled-back
application failure leaves both sides, children and freshness unchanged. Keep the
draft and explicitly review/reset the authoritative base before resolving a
conflict. No automatic rebase or PATCH-then-PUT decomposition occurs.

The new proposal-generation POST uses `contract`, `originalRouteToken` and
`providerMode`, omitting `aggregateConcurrencyToken`. Generation, protected proposal
contexts and final acceptance use the same route boundary. Notes alone preserves
valid generation/proposal/clear authority; material drift still rejects. Geometry,
indices, provider selection/credential/routing generations, catalog, trusted
measurements/provenance and the proposal's original ten-minute expiry remain
protected. Destructive route clearing still requires explicit consent bound to the
original route and exact submitted destructive intent, with its original
five-minute expiry. Confirmation resubmits the captured request, retaining any
later client draft. New evidence is never inferred from old contexts.

A maximum of three transaction attempts is allowed only for PostgreSQL-proven
serialization/deadlock aborts after successful rollback and tracker recovery.
Every restart retains identical intent, original route/Notes evidence and original
proposal/consent expiry. Exhaustion is known-unapplied `409 segment-write-conflict`.
Transport, commit acknowledgement and HTTP uncertainty never trigger replay;
unknown outcomes retain the client hold even when desired content is later reversed.

**Compatibility:** the new PUT rejects unsupported contracts, missing originals,
unknown/duplicate/wrong-case fields and mixed legacy fields with 400. It omits the
old required top-level `notesHtml` and `aggregateConcurrencyToken`, so older servers
reject it rather than ignore its conditions. Missing new acknowledgement evidence
also retains an unknown-outcome hold. Reload an older editor after upgrading;
there is no unconditional fallback. Old complete-draft PUT requests and old
proposal contexts retain conservative xmin protection, including Notes-first
conflicts. Protected Notes PATCH and combined Web transaction semantics are
unchanged. The unconditional bearer Notes PUT now rejects under the F1 disposition
above. C4 retains its accepted evidence; C1/C2/C5 acceptance remains separate. #907 is separately complete via #917; C3 sharing
lost-reply behavior was accepted via #919. No schema migration or native Mobile
qualification is part of C4.

## Portable fields and reuse policy (#911 Batch 1)

See the [authoritative field matrix, protected requests, native/Google examples and
mobile coordination brief](911-batch1.md). Segment Title, Trip credits and the
owner contribution policy are additive fields. Public full reads remain available
and planning-redacted; reuse eligibility applies separately to Clone and downloads.

### Protected public Trip Clone and restart recovery

Use `trip-lifecycle-receipt-1` under `/api/trip-lifecycle/{web|bearer}/clone`.
Legacy Clone writers are closed. Web POSTs require the current User cookie and
antiforgery token. Bearer writes revalidate the incoming credential after source
lock waits and hold its barrier through commit. Only public BY or CC0 sources
grant foreign acquisition. Issuance checks eligibility without reserving capacity.

1. Freeze the confirmed request. Bearer JSON has exactly `receiptContract` and
   `sourceTripId`. Web form fields are `receiptContract` and `id`. POST
   `/operations` with JSON `{contract, scope: [sourceTripId], requestDigest}`.
   The digest is lowercase `sha256:` plus hex over length-prefixed frames.
   Prefix every frame with its unsigned 32-bit big-endian byte length. Frame
   UTF-8 contract, `clone`, adapter, subject ID, shape (`json` or `form`),
   the four-byte big-endian scope count 1 and lowercase D-format source UUID.
   Finish with one exact UTF-8 JSON body frame or, for each Web field in order,
   its name, four-byte count and each decoded value as separate frames.
2. Before POST `/write`, durably retain the request, permit and proof partitioned
   by server and account. Send the original proof in `X-Wayfarer-Trip-Attempt`
   on writes and GET `/operations/{operationId}`. Use current same-account,
   same-adapter authority. After restart or a lost response, look up that exact
   attempt first. Never infer delivery from a title, list or device clock.
3. Reject duplicate JSON names before decoding loses them. Match contract,
   subjectId, adapter, kind, ordered scope, requestDigest, operationId and
   executeBeforeUtc. Require coherent state, historicalOutcome, futureEffects
   and HTTP status. Terminal evidence has UTC completedAtUtc and a later
   receiptRetainUntilUtc. A retained lookup returns HTTP 200. Exact write
   replay returns the original status and evidence even after withdrawal or
   correction of the source. Neither creates another graph or schedules work.

| Write or exact replay | Correlated evidence | Action |
|---|---|---|
| 200 | `applied/applied/false`, format 1, `cloned`, result.tripId, creditsDigest, mediaOmitted, continuation and inline effects or manifest | Open only the confirmed private destination after checking current access. |
| 400 | `terminalUnapplied/unapplied/false`, code `clone-attribution-invalid`, no result or manifest | No copy was created. Complete credits could not be carried. Review before separately confirming another action. |
| Web 200 or bearer 400 for own Trip | Web `checkedNoOp` with `alreadyOwned` or bearer `clone-already-owned` refusal | Preserve the existing owned Trip. Other refusal codes retain their own domain statuses. |

A timeout, denial, malformed response, bare error or 5xx leaves custody intact.
Older servers can return 500 even after issuance at title or credit limits.
G05 must retain the original attempt across restarts and recheck when authorized.
Never fall back to a legacy write or automatically start a new operation.

On correlated GET 200, `unobserved/unknown/true` still allows first delivery.
Only an explicitly authorized exact retry may reuse the original request.
For `unresolved/unknown/null` or unavailable evidence, hold and recheck.
Only `retired/unknown/false` with a valid UTC observedAtUtc and no conflicting
terminal fields establishes that execution is closed with unknown history.
A private copy might exist. Review My Trips and explicitly acknowledge duplicate
risk in Save Recovery. Recheck the original authenticated lookup, then release
only that matching pending Clone atomically. Cancellation, authority changes,
stale state or storage failure keep it held. Acknowledgement sends no write,
infers no destination and leaves a new Clone subject to ordinary confirmation.

## Copy selected objects into an existing Trip (#911 Batch 5)

Web uses `GET /api/trip-compositions/copy-preview` and
`POST /api/trip-compositions/copy` with User-role cookies and antiforgery on POST.
Bearer clients use `GET /api/trips/copy-preview` and `POST /api/trips/copy`.
A cookie cannot authorize the bearer surface, and a bearer cannot substitute for
Web antiforgery. Both call the same application operation, recheck active owners,
current source eligibility and incoming credentials after waits, and return
private/no-store responses. No comparison workspace or new Trip is created.

Preview query parameters are `sourceTripId` and `destinationTripId` (UUIDs).
Sources must be owned, or currently public with CC BY/CC0 reuse permission and an
active owner. The destination must currently belong to the caller. Preview returns:

```json
{
  "sourceTripId": "11111111-1111-1111-1111-111111111111",
  "tripId": "22222222-2222-2222-2222-222222222222",
  "source": { "format": 1, "graph": {}, "regionOrder": [], "placeOrder": {}, "areaOrder": {}, "mediaOmitted": false },
  "current": { "format": 1, "graph": {}, "regionOrder": [], "placeOrder": {}, "areaOrder": {}, "planning": {} },
  "context": "server-returned-content-original",
  "originals": [{ "kind": "place", "id": "33333333-3333-3333-3333-333333333333", "value": "server-returned-object-original" }]
}
```

The empty graph/planning objects above abbreviate complete projections, not valid
replacement DTOs. The graph uses `ApiTripDto`; planning uses `PlanningOwnerSnapshot`.
Foreign `source` has **no planning member**, even when it has no planning; no
presence/count/diagnostic/hash of foreign planning is exposed. Unqualified foreign
covers and embedded Notes images are omitted before projection and hashing.
`mediaOmitted` explains the safe omission; it grants no permission to fetch/rehost.
Owner previews may contain authorized planning/media. Source selection does not
implicitly import own planning into new selected objects.

Echo preview `context` and relevant `originals` unchanged, alongside the selected
composition items. These SHA-256 values are plain content comparisons, not signed
grants, credentials, expiring permits, request IDs or replay protection. The server
reads all actual source values and rechecks authority. Only selected objects and
route dependencies are compared; a Region-with-children also checks its reviewed
child content/membership. Unselected source objects do not invalidate an otherwise
unchanged selection. Changes to applicable credits/policy invalidate the review.

For example, two Places become one ordered block after an existing Café:

```json
{
  "sourceTripId": "11111111-1111-1111-1111-111111111111",
  "destinationTripId": "22222222-2222-2222-2222-222222222222",
  "context": "echo-preview-context",
  "originals": [
    { "kind": "place", "id": "33333333-3333-3333-3333-333333333333", "value": "echo-beach-original" },
    { "kind": "place", "id": "44444444-4444-4444-4444-444444444444", "value": "echo-castle-original" }
  ],
  "items": [
    {
      "kind": "place", "sourceId": "33333333-3333-3333-3333-333333333333", "decision": "copy",
      "regionId": "55555555-5555-5555-5555-555555555555",
      "placement": { "position": "after", "afterId": "66666666-6666-6666-6666-666666666666", "expected": [{ "id": "66666666-6666-6666-6666-666666666666", "displayOrder": 7 }] }
    },
    {
      "kind": "place", "sourceId": "44444444-4444-4444-4444-444444444444", "decision": "copy", "name": "Castle viewpoint",
      "regionId": "55555555-5555-5555-5555-555555555555",
      "placement": { "position": "after", "afterId": "66666666-6666-6666-6666-666666666666", "expected": [{ "id": "66666666-6666-6666-6666-666666666666", "displayOrder": 7 }] }
    }
  ]
}
```

The example destination list contains only Café; real `expected` arrays contain
all current members of that affected list, in reviewed order, with exact nullable
stored orders. `append` and `start` omit `afterId`. Parent and reference must agree.
Mixed kinds/parents have separate lists. New siblings normalize to distinct
positive orders, preserving existing relative sequence. Canonical Unassigned
retains its reserved semantics. Missing/stale targets never redirect or append.
Regions support individual `children` copy/reuse/skip choices; Segments are always
Trip-level. All approved From/To/Via dependencies precede routes. An anchor either
names an existing destination Place with exact `regionId` and `[lon,lat]` original,
or uses `destinationId: null` to reference an explicitly copied Place earlier in
the same action (including a nested Region child). Shared dependencies copy once.
A route must remain compatible with approved coordinates before retaining exact
measurements/provenance; no snapping, fallback conversion or provider regeneration.

Use `decision: "reuse"`, `destinationId`, and (Place/Area) `expectedParentId` for a
current counterpart. This keeps identity/container/position. Omitted fields Keep;
`fields.notes: { "operation": "useSource", "expected": "<p>Current note</p>" }`
adopts only Notes, plus applicable inherited notices. `edit` supplies `value`;
`clear` is explicit and subject to domain rules. `expected: null` is a real original,
not omission. Nullable title is separate from Notes/route. Whole planning adoption
is authorized-own-only, explicit, ordered and remaps entry IDs. Required names and
geometry cannot Clear. Lifecycle/route adoption retains existing prepare/confirmation
tokens; the Web uses the shared preparation owner. Removal and Trip metadata
adoption are refused on this lightweight surface. Skip is local to this selection;
it does not create a retained exclusion/workspace.

200 returns `status: "copied"`, the unchanged destination `tripId`, complete owned
`current`, identity `mappings` for this operation and `mediaOmitted`. The compatibility
`compositionId` is the empty UUID, **not** a workspace to resume. No mappings or
request history are persisted. Content, references, order and credits commit once.
Destination name, visibility, owner contribution policy and unselected content stay.
Public changes use existing freshness/thumbnail/warmup; private-only planning does
not advance public freshness. 400 rejects malformed/incompatible intent, 404 conceals
unavailable authority, and 409 requires explicit refresh/review without changing
choices. Transport/503 failures leave the save unconfirmed: inspect the destination
before another attempt. No automatic replay or exactly-once guarantee exists.

### Complete cross-client reads and native transport

| Data | Supported backend representation and presence semantics |
| --- | --- |
| Complete reusable graph | `GET /api/trips/{id}`; public remains planning-redacted even for its owner. Private graph requires owner bearer. Empty graphs, nullable coordinates/endpoints/orders and alternative Segments remain valid. |
| Coherent owned graph/planning (without photo opt-in) | `GET /api/trips/{id}/planning` returns `{ trip, planning }` under owner bearer/private no-store. Planning is the complete ordered format-1 aggregate on all five target types. A read-only Repeatable Read snapshot that verifies the bearer and finds no Trip returns HTTP 404 JSON with `code: "trip_not_found"`, `tripId` equal to the requested GUID, and `Cache-Control: private, no-store`. Missing or invalid bearers and other owners receive 401, including for existing public Trips. Ordinary detail and unmatched-route 404s carry no planning absence code. |
| Exact measurements | Segment `estimatedDistanceKm` nullable double; `estimatedDurationMinutes` retains its existing unit; authoritative `estimatedDurationTicks` is nullable integer ticks (10 ticks/microsecond), alongside `estimatedDurationSource` Automatic/Manual. Never round-trip through integer minutes. |
| Complete route | `routeJson` nullable GeoJSON LineString **string**, `hasCustomRoute`, nullable From/To, ordered `waypoints` with `placeId`, contiguous `position` and nullable `routeVertexIndex`. A fallback geometry is not a stored custom route. |
| Provenance | `routeProvider`, `routeStorageMode`, `routeMappingMode`, `routeGeneratedAt`, `routeAttribution`, `routeInstructionsJson`, `routeTransportProfileId`, `routeProviderConfigurationId`, `routeProviderConfigurationVersion`; nullable retained evidence, no credentials or execution authority. |
| Enrichment | Place `address`, `resolvedFeatureName`, `resolvedFeatureType`, `addressEnrichmentProvider`, `addressEnrichmentStorageMode`, `addressEnrichedAt`; preserve the coherent authorized tuple and nulls. |
| Content/policy | Nullable rich `notes`, Segment `title`, Trip/Region `coverImageUrl`, icons/colour/fill, viewport, shared tags, structured Trip `credits` and separate `contributionPolicy`. Areas use `geometryGeoJson` as a GeoJSON Polygon string including every hole. Points use `[lon,lat]`. |
| Native owner download | `GET /api/trips/{id}/native?includePrivatePlanning=false`, incoming owner bearer, private/no-store. Always native v5. Personal planning requires explicit `true`; default contains no planning hints. Existing cookie native routes remain supported. |
| Native upload/review | `POST /api/trips/native/import`, multipart `file`, `mode` = Auto/CreateNew/Upsert (default Auto), optional `reviewToken`/repeated `choices`. `POST /api/trips/native/review`, multipart `file`, previews owned replacement. Both require bearer, use existing upload limits, and never require cookie antiforgery. |

Native bearer transport shares strict version/classification, mapper, review protection
and importer with Web. Generic KML is explicitly refused on the new native endpoint;
the existing Web generic/Google importer remains supported. Native v1–v5 retain their
established semantics; all new output is v5. Auto returns ordinary `status: duplicate`
for an owned duplicate only after current active-owner and incoming-credential checks
following the account wait; CreateNew remaps graph/planning IDs into a private Trip;
Upsert requires current owned-target review. Review returns `review.token` and
per-row choices; send the selected choice tokens in multipart `choices`. Empty
choices retain protected fields by default, rather than consent to loss. Echo the
same file bytes and review token. Successful import returns `status: success`,
`tripId`, `notices`, `currentAvailable` and `detail`. `currentAvailable` describes
the post-commit inspection: true for an available destination, false if it has
already disappeared, null if inspection failed. Each preserves the known saved
fact; later inspection/thumbnail/warmup failures never become validation refusals.
These boundaries log only exception type, phase, Trip ID and owner ID, without raw
exceptions, messages or payloads. Expected request cancellation after commit uses
debug diagnostics and retains the saved/current-uninspectable result.
Validation refusal before commit is atomic. A genuinely uncertain commit or lost
response requires inspection, without automatic import retry.

Shared synthetic fixtures live in `tests/Wayfarer.Tests/Fixtures/Trips/`:
`cross-client-owner.json` (the format-1 owned copy/composition projection, with
`graph` containing the complete `ApiTripDto`, rather than the owner-read envelope),
`cross-client-v5.kml` (planning off), and
`cross-client-v5-personal.kml`. They include all five planning targets, end-only and
flexible intentions, explicit zero allocation, rich Notes, a polygon hole,
nullable/unlocated historical content, ordered Via, exact measurements, retained
provenance/enrichment and separate credits/policy. Parser and real PostgreSQL
CreateNew/subsequent-writer tests consume the same files. These are backend fixtures,
not a claim that a mobile DTO, storage layer or native reader already passes them.

Native v5 optional text (including Notes and Address) omits its metadata value
when null and retains a present empty value when empty; the typed parser already
distinguishes these. Title and contribution policy keep their dedicated explicit
blank/null representation, rather than treating their omission as Clear on retained
targets. This is separate from default-off personal planning and protected writes.

Read DTOs distinguish actual null/absence from zero. Write presence remains
operation-specific: omitted selected groups Keep; explicit protected Clear is not
inferred from missing/null transport. Native v5 Title/credits/terms carry explicit
intent, older omission preserves retained same-type fields, and default file planning
omission preserves target planning. Native personal files, public reads, owner
planning reads and editor state are different audience contracts, not interchangeable
fallbacks. Do not derive a complete transport/storage model from the narrower mobile
Foundation presentation model. Mobile owns lossless DTO/storage mappings, supported
controls/native codecs, offline attribution, account partitioning and Android/iOS
runtime qualification; backend evidence is not end-to-end mobile compatibility.

## Saved Trip measurements and native KML

A Segment has one active saved distance/duration set. `Automatic`/`Manual` owns
duration intent independently of route provenance. Protected provider proposal
acceptance establishes provider estimates; ordinary editor JSON cannot assert
provider authority. Qualified persistent provenance comes from the saved
`RouteProvider` and persistent storage marker, with a supported mapping mode when
present. Provider credentials,
verification, availability and current planning speeds do not participate in
reading, transferring or cloning an already accepted result.

Every new native Trip export declares `WayfarerSchemaVersion=5`; private planning inclusion remains independently opt-in. See [personal native interchange](native-personal-interchange.md) for the complete
file codec, owner actions, import review/choice permits, atomicity and cache contract. Geometry, identities,
waypoint integrity, ownership and numerical validity remain checked. The native
version controls the following distinct representations:

| Version | Duration | Measurement handling |
| --- | --- | --- |
| v1 / recognized versionless legacy | `DurationMin` | Established Manual normalization and geometry/planning reconciliation. |
| v2 | Integer `DurationSeconds` | Established canonical compatibility checks; no reinterpretation as fractional time. |
| v3/v4/v5 | Integer `DurationTicks` | Exact active `TimeSpan` ticks; values must be nonnegative multiples of 10, matching PostgreSQL interval microseconds. |

V3/v4/v5 write `DistanceKm` with round-trip double precision and carries existing
credential-free source metadata in `RouteProvenance` JSON: `Provider`,
`StorageMode`, `MappingMode`, `GeneratedAt`, `Attribution`, `InstructionsJson`,
`TransportProfileId`, `ProviderConfigurationId`, `ProviderConfigurationVersion`.
Configuration/profile IDs in this provenance are historical scalar identities,
not execution authority. The actual planning profile still resolves through
`TransportProfileKey`. JSON members are bounded and duplicate/unknown claims,
unsupported retention rights and invalid normalized instructions are rejected.
Neither `DurationTicks` in older versions nor `DurationSeconds` in v3/v4/v5 is accepted.

V3/v4/v5 imports and existing clones preserve valid nulls, active values and Manual intent
without numerical recalculation. Finite nonnegative historical estimates remain
valid even when current geometry/planning produces different numbers. Missing
source metadata stays unknown; numerical differences never invent provider
attribution. Export does not rewrite existing rows. Manual geometry/anchor changes
clear obsolete provider provenance and calculate the deliberate Wayfarer result;
unchanged-route metadata edits preserve the saved set. Planning-speed mutations
retain qualified provider estimates and reconcile Wayfarer estimates.

### Trip KML Polygon Areas

Native and Google My Maps exports serialize `ExteriorRing` under one
`outerBoundaryIs`, then each interior ring under a separate `innerBoundaryIs`.
Both Trip importers read the complete boundary set into one NTS Polygon with
SRID 4326. Longitude/latitude doubles, ring order and vertex order are preserved;
no closing, orientation normalization, simplification or topology repair occurs.
Areas remain 2D: optional finite numeric KML altitude is accepted but is not
retained, and export writes altitude zero.

A Polygon requires exactly one exterior boundary and one `LinearRing` with one
`coordinates` element per boundary. Boundaries must be direct children of the
Polygon, rings direct children of their boundary, and coordinates direct children
of their ring. Misplaced standard boundary/ring elements within an Area placemark
reject the import, including intact holes nested under another boundary.
Each ring needs at least four positions and
an exact 2D closure. Coordinate tuples contain longitude/latitude and optional
altitude; non-finite numbers and longitude outside -180..180 or latitude outside
-90..90 are rejected. NTS validates the complete polygon, including all holes.
Missing/malformed rings, duplicate structural elements and invalid topology fail
as `FormatException` through the established `invalid_kml` response. Detached
parsing finishes before either import path tracks a new graph or the native
upsert transaction replaces children; the existing transaction owners are unchanged.

These standard boundaries are supported by all current native v1/v2/v3/v4/v5 readers,
including recognized versionless v1. Every new native export uses v5; owner planning inclusion remains independently opt-in. This does
not qualify older Wayfarer readers or the external Google My Maps service. The
change only affects Polygon Area interchange; existing saved Areas and the
Region/Place/Segment contracts remain unchanged.

## SSE families

`SseService` sends ordinary SSE `data:` frames containing JSON and optional comment heartbeats. Transport is best-effort and bounded; durable database state is authoritative.

Current web streams include:

- `GET /api/sse/stream/location-update/{username}`: anonymous only when that user's Timeline is effectively public and live. Eligibility is checked before subscription and again during protected delivery.
- `GET /api/sse/import`: cookie-authenticated caller's import/enrichment reload-hint channel. It derives the protected channel only from the authenticated `NameIdentifier`; callers cannot select another user, import or workflow channel. This content-free SSE emits only `import-state` and `enrichment-state` hints, and clients reload authoritative relational state rather than treating the event as display data.
- `GET /api/sse/group-notifications`: cookie-authenticated caller's invitation/membership reload-hint channel.
- `GET /api/sse/group/{groupId}`: cookie Identity/`NameIdentifier` event stream for active members of an unarchived Group, with heartbeat and protected delivery-time recipient membership and location/deletion source-audience checks. Group roles do not bypass location privacy.

Mobile equivalents require request-owned bearer authority for an active token
owner; cookies alone do not authorize them. `GET /api/mobile/sse/visits` subscribes
only to that owner's channel. `GET /api/mobile/sse/group/{groupId}` retains the
same active membership and protected delivery-time recipient/source privacy
checks as the Web Group stream. Heartbeats bypass protected-frame leases;
immediate credential revocation of an already-open stream is not promised.

Content-free reload hints are deliberately small. The exact current hint types are `import-state`, `enrichment-state`, `invitation-state` and `membership-state`. On a hint, fetch current authenticated state; do not infer durable details from the hint itself.

Location/group streams carry typed JSON events such as location updates/deletions and membership-related events. Consumers must tolerate reconnect/reload rather than treating SSE as a durable queue.

## Client rules worth preserving

- Propagate cancellation for abandoned HTTP work.
- Honor ownership/role failures rather than retrying them as transient errors.
- Honor `Retry-After` on bounded admission failures.
- Reuse a GUID `Idempotency-Key` only for retries of the same location-ingestion operation.
- Treat SSE as a presentation signal over durable HTTP/database state.
- Do not log bearer tokens, provider credentials or private request payloads while diagnosing failures.

See [Four-way Region deletion](region-deletion.md) for the additive cookie/bearer
preview and confirmed-operation contracts, including unknown outcomes.

## Managed location-file import and shared enrichment (#887)

`/api/mobile/location-imports` is a separate strict active-bearer adapter. Cookie
Identity cannot select an owner; Web forms retain antiforgery. All responses are
`no-store`. Missing, foreign and Web-only jobs share 404. Logs and status omit
file paths, raw parser messages, last records and observation-key lists.

Discovery returns `uploadsEnabled:true` when the effective configured upload limit
is positive and the existing local-store configuration is qualified on Linux.
Disabled uploads or unsupported/unqualified storage return `uploadsEnabled:false`.
The effective limit uses the existing 100 MiB ceiling: zero configuration uses that
default, positive values are capped, and negative values disable new uploads.
Intake still enforces storage identity/exclusion, availability and resource limits;
discovery is not a reservation or a guarantee that a later transfer succeeds.
The backend accepts either explicit enrichment choice and exposes shared status/
controls. `enrichment.available:true` describes this implemented backend surface,
not current credentials, capacity or phone readiness. Mobile recovery/native and
deployment qualifications remain separately owned.

| Operation | Route suffix | Durable meaning |
| --- | --- | --- |
| Discovery | `GET /capabilities` | Actual active subject, configuration-based upload availability and effective upload/resource/retention policy. |
| Raw upload | `PUT /uploads/{requestId}?format=csv\|wayfarer-geojson` | Nonzero request UUID, exact native bytes, stopped epoch-zero job; no automatic Start. |
| Request recovery | `GET /uploads/{requestId}` | Unaccepted attempt, accepted result or account-lifetime retirement evidence. |
| Job status | `GET /{id:int}` | Owner/mobile-bound persisted state, epoch, yielded counts, file state and allowed commands. |
| Start / Resume / Retry | `POST /{id:int}/start`, `{"targetEpoch":1}` | Next eligible epoch, or recovery of that exact existing epoch without advancing again. |
| Stop | `POST /{id:int}/stop`, `{"executionEpoch":1}` | Exact current epoch only; 202 means stopping, not stopped. |
| Delete | `DELETE /{id:int}` | 409 while active, 202 pending cleanup/handoff, 204 after history removal. Locations remain. |
| Account enrichment | `GET /enrichment` | Shared credential-free state, epoch, authority/budget, cumulative/outstanding progress and actions. |
| Account controls | `POST /enrichment/{start\|pause\|resume\|cancel}` | Explicit account-wide action with `expectedEpoch` and `expectedState`. |

PUT requires `X-File-Bytes` (positive decimal), `X-File-SHA256` (64 lowercase hex
characters), and explicit `X-Enrichment-Requested:true|false`. Content-Length, when
present, must match. Media is `text/csv` or `application/geo+json`; compressed and
multipart payloads are rejected. The immutable owner/request fingerprint includes
format, length, digest and enrichment choice. The raw stream is counted/hashed,
its bounded native header/envelope checked, and its handle flushed/closed before
joint file/job acceptance. Full record validation stays in the existing worker.

First acceptance returns 201; matching accepted replay returns 200 **without
reading retry bytes**, even after dynamic disabling/lowering or payload removal.
Replay resolution runs after routing/authentication and before dynamic upload
policy. Fixed application/host/proxy ceilings still apply. Mismatch is 409;
retired accepted identity is 410. Never reuse an accepted/retired request for new
bytes. A deliberate new import requires new intent and a new request ID.

An unaccepted live/cleanup attempt is 202 (`upload_in_progress` or
`upload_cleanup_pending`, `import:null`); after confirmed removal it is 200
`retry_required` and can retry the same fingerprint from zero with a fresh
file generation. Accepted Completed plus cleanup pending/Removed remains 200
with its result. A 404 cannot prove an older uncertain mutation never committed.
503 `import_outcome_unknown` requires recovery by the original request/epoch.
Other bounded outcomes include 400 metadata/envelope/integrity, 403 disabled,
413 size, 415 media, 409 concurrent work/quota/epoch, and 429/503 admission/store
availability. 507 is reserved for identified ENOSPC/EDQUOT.

Start replay after Completed/Stopped/Failed observes that generation; it cannot
start another. Only explicit next-target Resume/Retry can advance Stopped or an
eligible Failed import. Completed bearer jobs cannot restart. Stale Stop conflicts.
A Stop before an in-flight Start commits does not cancel a future epoch; retain
and recover the phone's unresolved cancellation obligation.

Counts describe yielded records and committed checkpoints, never every physical
row or per-original success. Import/file cleanup does not delete Locations, phone
originals or independent enrichment/accounting, or clear a phone's saved pause.
Use existing owner key-status/detail reads conservatively. The #34 recovery/#16
companion implementation and native recovery acceptance remain separate; no mobile
source or per-original receipt ledger is included.

### Account-wide enrichment intent and completion

`X-Enrichment-Requested:false` requests no new enrichment and never stops existing
account work. `true` persists opt-in and asks the existing account-wide workflow to
enrich eligible missing addresses after candidate batches commit. **Older eligible
Locations can also be processed and spend the same account provider budget.**
Disclose this before upload; the choice should default to unchecked. Upload alone
does not start import or enrichment. Import completes independently of enrichment.

The durable pending flag commits with candidate-adding batches only, survives
Stopped/Failed/Completed and payload removal, and delays import-history retirement.
Running is not acknowledgement: the old worker may already have scanned an empty
candidate set. Existing startup/five-minute maintenance retries the checkpoint
through shared lease/attempt recovery. Only a locked non-Running continuation with
successful scheduling projection, preserved hold, or fresh no-outstanding-work
disposition can clear the **observed checkpoint**. Later batches cannot be cleared
by an earlier handoff. File cleanup proceeds independently.

Implicit handoff preserves PausedByUser, Cancelled, Failed and PausedByAuthority,
existing budget/backoff deadlines, attempts and consumed usage. It can establish
initial intent or reopen natural Completed when current candidates exist. Valid
but exhausted authority establishes PausedByBudget with enabled intent and the
existing rolling Geoapify shared geocoding/routing or Mapbox UTC calendar-month
retry wake, including the safety delay. The existing scheduler wakes and rechecks
real authority/capacity; it may wait again. Missing credentials/verification/consent
are authority unavailability. Budget reset never clears an explicit pause/cancel.

`GET /enrichment` reuses the Web account projection. `statusText`, `epoch`,
`intentEnabled`, `lastOutcome`, `nextAttemptAtUtc`, counters and action eligibility
are separate from import progress. `credentialAuthorityCategory`,
`credentialAuthorityAvailable`, `budgetExhausted` and existing provider availability/
usage/limit/window fields distinguish, for example, user pause with an exhausted
budget from automatic budget waiting. Counters are account-wide and cumulative;
Completed/NoCandidates is a workflow observation with outstanding/deferred/in-flight/
recovery counts, not proof every imported address is enriched. GET makes no provider
contact or scheduling mutation; response size does not imply constant query work.

### Conditional enrichment controls and uncertain outcomes

After a fresh account status read, explicit user intent may send:

~~~http
POST /api/mobile/location-imports/enrichment/pause
Authorization: Bearer <token>
Content-Type: application/json

{"expectedEpoch":1,"expectedState":"Scheduled"}
~~~

State names are exact shared enum names. Both preconditions are required and checked
under shared account/workflow locks, with active account/token revalidation at the
mutation. A changed snapshot returns 409 `stale-control`; it cannot stop or restart
a later intent. Start enables eligible initial/restart work, including after Cancel;
Resume is for PausedByUser/PausedByAuthority. Start does not substitute for Resume.
Neither clears a user hold when current capacity is exhausted: 409 `budget-exhausted`.
Provider setup/consent/limit APIs are not exposed. RetryDeferred/RepairIncomplete
remain explicit Web tools. Cookie actions and antiforgery remain intact.

Responses retain `classification` and `code`: Applied/AlreadySatisfied are 200,
SchedulingPending is 202 with `durableIntentSaved:true`, and Conflict/InvalidTransition
are 409. AuthorityUnavailable is 503 with `durableIntentSaved:false`. Scheduler
failure after commit is saved intent awaiting shared projection, not rejected intent.
Store/timeout uncertainty remains 503 `import_outcome_unknown`; read account status.
These preconditions are **not command receipts**: after an unknown Start/Resume,
read status and require new explicit intent before another command. Never replay
Start/Resume as probes. A lost response can already have committed; Pause/Cancel
also preserve existing final-publication fences and do not refund admitted usage.


## Private Web calendar reads (#953 W1/W2)

Active cookie owners with role `User` can GET `/User/Timeline/calendar/period`,
`/statistics` or `/analysis`. These are separate from bearer-only history
collections and accept no owner parameter. Supply `dateType=day|month|year`, civil
`year/month/day`, `timeBasis=capture|viewer` (capture by default) and a mandatory
explicit `viewerZone`. Missing date seeds viewer-zone Today; the serving TZDB
validates/canonicalizes the frozen zone. The UI domain is 1900–2100 with the
basis-specific current navigation horizon.

Period bundles rich markers, exact known/mapped/unmapped/candidate counts, summary,
actual first/last endpoint facts and civil navigation/existence under one collection
permit. Statistics is deliberate geographic drill-down over the identical membership.
Analysis streams unsampled source rows, preserving excluded/unknown intermediates
and complete equal-time groups. It accepts positive finite `maximumGapSeconds`
(default 7200), `speedEnabled` (true), `maximumSpeedMetresPerSecond` (350) and
`includeGeometry` (false). Unknown/repeated/irrelevant parameters fail closed.

Responses disclose normalized selection/scope, serving rules, subject, response-local
observation ID and snapshot as-of. Coverage, freshness and geometry are independent;
unknown/failed calculations are not zero and geometry overflow retains a completed
summary. All three use no-store, the shared 4/2 collection pool, linked 15-second
budget, cancellation and read-only repeatable-read snapshots. No provider lookup,
text preparation, cookie access to bearer collections or migration is introduced.

See [the complete contract and assembly boundary](timeline-calendar.md) for wire
facts, geometry budgets, uncertainty, readiness and W2 obligations. The chronological browser now uses the private POST contract below; GET routes
retain their W1 day/month/year unfiltered contract.

The five antiforgery-protected POST routes at the same prefix are period,
statistics, analysis, records and availability. Bodies are form-urlencoded with
RequestVerificationToken header and same-origin cookies; URL query values are
rejected. No owner/filterContext input is accepted. Shared scalar transport and
8,192-byte validation apply. Use dateType (page URLs use viewType): presets require
year/month/day, Week additionally weekStartsOn=1..7, and Custom requires inclusive
fromDate/throughDate without preset components. All selections require explicit
capture/viewer timeBasis and viewerZone. Both endpoints stay in 1900–2100 and From
must not exceed the basis horizon; future Through remains full, never clipped.

Optional q/activityIds/includeUnassigned/west/south/east/north reuse HistoryQuery
normalization/catalog/spatial truth exactly. Nonempty search requires qualified,
prepared text; failures retain filtered intent. Only records accepts pageSize
(default 100, maximum 500) and continuation. Only analysis accepts existing connection
controls. Availability accepts year/month/basis/zone/filters only and observes the
whole displayed month independently of selected dates and navigation horizon.

POST period/statistics/records/availability publish private-calendar/2 plus subjectId,
canonical selection/HistoryScope, timeRules, matchingRules (interpretation and
conditional textVersion), observationId and asOfUtc. Analysis retains its existing
stored-history-connections/1 contract and adds calendarContract=private-calendar/2.
Counts stay decimal strings. Records publishes existing compact items,
nextContinuation, order=eventUtc-desc,id-desc and consistency=live-request; protected
anchors remain owner/scope/profile/order/page-size bound and confer no authority.
Invalid cursors return continuationInvalid, without silently restarting. Separate
pages are live observations; dedup/exhaustion cannot certify one immutable remote set.
Availability publishes displayedMonth=YYYY-MM, whole-month selection with day anchor 1,
sorted presentDates and hasUnresolvedCandidates. Positive wins; otherwise an uncertain
month means unmarked dates are unknown. Other operations disclose response-snapshot.
Private body/scope/parameter content must not be logged. All results/errors remain
no-store with existing active-owner admission/deadline/cancellation protections.


## Trip versions, composition lifecycle and selective actions (#911)

Bearer clients can create owned private versions, start an owned A plus eligible B
comparison, list/resume the same saved C, and Finish through the routes documented
in [the construction reference](911-batch2.md#routes-and-authority). Cookie equivalents
require User authorization and antiforgery for POSTs. All workspace responses are
private/no-store; ordinary public Trip reads do not expose comparison state.

Start is an explicit new creation, not a retry-safe operation. Resume is a GET of
an existing composition. Finish keeps C and removes comparison payloads. Normal C
deletion removes its workspace. The Web Layout B/My Trips interface consumes these
same routes; lightweight existing-Trip copy and mobile delivery remain separate.

Web source discovery uses `GET /api/trip-compositions/sources?search=…&ownedOnly=true`
for A, or `ownedOnly=false` for eligible B. It returns at most 20 `{id,name,owned,
contributionPolicy}` rows, with active owner/current reuse eligibility and no
planning, private owner details or graph data. Start revalidates acquisition.

Cookie coordinate consent for selected composition fields uses
`POST /api/trips/{tripId}/editor/places/{placeId}/coordinates/prepare` with
`{expected:{regionId,location:{latitude,longitude}},location:{latitude,longitude}}`.
Nullable original location is supported for historical Places; the proposed pair
is required. This read-only POST requires User/cookie authorization and antiforgery,
conceals foreign targets, and issues the existing `coordinates` condition proof.
Use that proof only for the exact composition `location` effect. Combined Web-update
previews are a distinct purpose and cannot authorize it. The existing bearer
coordinate preparation contract is unchanged.

Cookie `/api/trip-compositions/{id}` and bearer `/api/trips/compositions/{id}` also
provide `GET /candidates` for at most 20 suggestions/manual search (evidence is
computed before truncation; total geometry work is not fixed) and `POST /actions`
for reviewed copy/reuse/skip/removal, selected fields, dependencies and list placement.
Read the [selective apply reference](911-batch2.md#matching-and-durable-selections)
for exact originals, captured-source authority, current-C validation, durable A/B
decisions and one-transaction refusal/commit semantics. Foreign planning remains absent.
