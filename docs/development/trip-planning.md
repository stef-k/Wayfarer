# Private Trip planning (WB1/WB2/WB3, #789)

WB1 adds optional owner planning to Trip, Region, Place, Area and Segment. WB2 adds
[complete native personal interchange](native-personal-interchange.md). WB3 adds
optional saved-version checks and bounded device-local check inputs in the Web editor.
Future own cloning/versioning and mobile implementation remain separately owned.
Mobile qualification does not block backend/Web acceptance. Final combined backend/Web
contract and adversarial acceptance is separate from this implementation package.

## Values and storage

Each entity has one nullable `Planning` JSONB scalar, mapped through typed records
and the strict format-1 codec. No planning is SQL null. A nonempty collection has
at most 128 ordered entries, distinct nonempty UUIDs, and optional labels of at most
200 characters. IDs are local entry keys, never ownership or database lookup authority.
Object member order/whitespace do not affect comparison; entry order does.

```json
{
  "format": 1,
  "entries": [
    {
      "id": "11111111-1111-4111-8111-111111111111",
      "when": {
        "form": "at",
        "value": { "precision": "month", "local": "2027-03" }
      }
    }
  ]
}
```

`when.form` is `at`, `period`, `unspecified`, `unknown` or `flexible`. At has
exactly one `value`. Period has optional `start`/`end` bound objects with `state`
`known`/`unspecified`/`unknown`/`flexible`; only `known` carries a value and at least
one bound must be known. This supports end-only and mixed-precision periods.
Undated forms carry neither values nor bounds. At and period are exclusive.

Each value preserves `precision` (`month`, `date`, `dateTime`) and literal `local`
(`YYYY-MM`, `YYYY-MM-DD`, `YYYY-MM-DDTHH:mm`), Gregorian years 0001–9999. Seconds,
fractions, invalid dates, year zero and 24:00 reject. Only dateTime permits optional
`zone` (UTC or a serving NodaTime TZDB IANA identifier) and optional integral
`selectedOffsetSeconds`. Offset-only values reject. A named-zone gap or false
offset rejects; a fold can remain unresolved or select a valid offset. Civil
components are never converted on save, move, route reversal or device-zone change.

Optional `kind` is `window` on any target, `presence`/`stay` on Trip/Region/Place/Area,
or `travel` on Trip/Segment. Absence remains unclassified. Optional nonnegative
integral `allocationMinutes` is allowed on At or undated unclassified/presence/travel
entries, including explicit zero; it is forbidden on periods, windows and stays.
Optional `label` is preserved verbatim. Unknown members, duplicate JSON members,
unsupported forms/versions and invalid entry IDs reject without partial writes.

Only a newly provable internal reversal rejects. Resolved clocks compare instants
before wall time; unresolved folds retain all admissible mappings. Comparable
unzoned civil granules can prove ordering across precision levels. Incomparable
frames do not prove reversal. Valid overlaps, rough plans, parent-window excess,
missing meanings and incomplete times impose no saving assessment or warnings.

Existing unchanged stored endpoints survive later TZDB rule changes. Owner reads
include current-rule diagnostics and the bearer snapshot names `zoneRulesVersion`;
neither rewrites stored values. This trusted-storage exemption is not an import
validation exemption for WB2. Exact occupancy, deadlines, nights, dwell, estimates
and observed history are separate concepts; WB1 derives none of them.

## Owner reads and protected saves

`GET /api/trips/{id}` keeps its reusable projection, including when called by the
signed-in owner of a public Trip. `GET /api/trips/{id}/planning` requires the active
owner's bearer and returns `{ trip, planning }` from the existing full-read core in
one repeatable-read, read-only transaction. `planning` contains the Trip aggregate,
Region/Place/Area/Segment dictionaries, TZDB version and owner-only diagnostics.
There is no public fallback. The cookie editor's existing GET returns each
entity's aggregate/diagnostics with its graph in one repeatable-read transaction.

Use [Trip replacement protection](api.md#trip-replacement-protection) on
every Set and Clear. Opt in on the owner read, freeze its top-level base and
request the issuance echo. The plain bearer route also requires the base.

Set/Clear routes:

| Audience | PATCH route |
| --- | --- |
| Protected bearer owner | `/api/trips/{tripId}/planning/{kind}/{targetId}/receipt` |
| Cookie User + antiforgery | `/api/trips/{tripId}/editor/planning/{kind}/{targetId}/receipt` |
| Unmarked bearer compatibility | `/api/trips/{tripId}/planning/{kind}/{targetId}` |

`kind` is lowercase `trip`, `region`, `place`, `area` or `segment`. Parent is the
Trip ID for Trip/Region/Segment, or the original Region ID for Place/Area. Requests
are bounded to 256 KiB. A protected Set request is:

```json
{
  "receiptContract": "trip-planning-receipt-1",
  "replacementBase": "r1.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.44444444-4444-4444-8444-444444444444",
  "expected": { "parentId": "22222222-2222-4222-8222-222222222222", "planning": null },
  "operation": "set",
  "value": { "format": 1, "entries": [{
    "id": "11111111-1111-4111-8111-111111111111",
    "when": { "form": "at", "value": { "precision": "date", "local": "2027-03-02" } }
  }] }
}
```

Clear uses `operation: "clear"` and omits `value`, with complete current originals.
An absent original, null Set, empty collection or unknown operation is not Clear.
Omitting this operation leaves planning unchanged. Whole-aggregate comparison
includes absence, all IDs/order and all optional qualifiers. Independent visits on
one object can conflict; review and an explicit replacement resolve that conflict.

The service locks the target before its parent chain and Trip, then revalidates
active owner, bearer credential and scope after waits. It writes only Planning in
one transaction. Concurrent disjoint Notes/route/coordinate writes preserve it.
Planning-only writes do not update Trip `UpdatedAt`, public validators or events.
The tracked SaveChanges freshness path also excludes planning-only modifications.

The compatibility bearer route accepts the Set/Clear grammar without the
`receiptContract` marker or attempt proof. Its `planning-1` acknowledgement
contains `success`, `applied`, target kind and ID, parent ID and the complete
`planning` result, including null for Clear. Protected clients use the
[receipt routes](#planning-receipt-recovery) throughout issuance, execution and
recovery. The previous cookie PATCH path returns the fixed upgrade refusal.

## Privacy and other writers

Planning is excluded from System.Text.Json/Newtonsoft raw entity serialization
and MVC form binding. Only explicit owner DTOs include it. Public reads, native
v3/Google/PDF downloads, thumbnails and cross-owner clones remain redacted. Owner
public URLs keep the public audience. Private owner/editor/structural responses,
including errors, use `private, no-store` and omit public validators. No shared
planning output, generated-file cache or service-worker cache is introduced.

Normal Region reorder and Place move/reorder material originals contain complete
planning, including absence. Canonical Region content, children and Trip planning
stay outside Region ordering. Independent coordinate/route dependency projections
exclude Segment planning while retaining route/anchor/provenance/measurement proof. The existing
mapped-scalar deletion fingerprints include planning for Regions, children and
affected Segments, including kept children. Independent route fingerprints and
coordinate originals retain their narrower footprints. Area/Segment DELETE accepts
the Clear-shaped original body to bind planning loss; a missing body can delete
only a currently unplanned target. Their existing confirmation controls include
private planning in the deletion description.

Native v1–v4 replacement locks current child sets and parents, retains omitted
planning by exact type/ID including the Trip root, and restores/applies/clears it
inside the graph/tag/measurement transaction. Every update requires a file-bound
current-content review. Keep is the default for differences; Use imported and
explicit Clear are separate choices. Annotated removal/reidentification requires
loss consent. See the [HTTP and format contract](native-personal-interchange.md)
for permits, stale reviews, authority, cache separation and unknown-outcome holds.

## Optional Web checks (WB3)

`POST /api/trips/{tripId}/editor/planning/check` accepts `PlanningCheckSetup` from
an authenticated User cookie plus antiforgery, with a 256 KiB body limit. It calls
the existing repeatable-read owner editor reader once and compares that coherent
snapshot. The additive private editor fields `ownerId` and `zoneRulesVersion`
partition local setup and bind serving rules. No public DTO, planning writer,
import/export schema, database migration or bearer mutation contract changes.
The established private response middleware covers successes, denial, malformed
input and errors with `private, no-store`, without public validators. The service
has no persistence/provider dependency; editor capability projection resolves
configuration only and does not request directions.

The strict request has these optional check-only inputs (empty `{}` runs first):

| Field | Meaning |
| --- | --- |
| `selection` | Null/default includes every current entry; an explicit entry-key array narrows this review. Keys are `kind/targetUuid/entryUuid`, scoped to this snapshot. |
| `singleTraveller`, `travellerDependency` | Explicit premise and its selected-participant binding. Changed membership reopens it. |
| `entries[key]` | Missing meaning, interpreted zone, elapsed allocation, selected parent `context` keys, optional `occurrences` offsets for `value`/`start`/`end`, and dependency bindings. Saved facts win. |
| `transfers` | Explicit `from` → `to` keys, optional `segmentId` or manual `estimateMinutes`, `relevant`, allowance/connection treatments and minutes, optional `whatIfRelease` and structured `arrivalDeadline`. |
| `incompatible` | Explicit assessed incompatible-location pairs, keyed by sorted entry keys joined with `\|`; null means newly assessed, a returned binding supports later reuse. Distinct IDs alone are insufficient. |

For example, a transfer carries `relevant: true`, `estimateMinutes: 30`,
`allowance: "additional"`, `allowanceMinutes: 15`, `connection: "none"`. Treatments
are `unknown`, `none`, `included` in the selected estimate, or `additional`.
Unknown is never zero. Additional minutes must not already be counted in the
estimate or gap; other saved activities are not automatically deducted from a
chosen pair. Select the relevant release/arrival endpoints and account for rests
once. No minimum connection time or route estimate is invented.

The `planning-check-1` response contains owner/Trip/rules identity, complete
`inventory`, independent `findings`, revalidated `setup`, `reused` and `invalidated`
input descriptions. `estimateSources` supplies current read-only Segment selector
descriptions; `movementEvidence` supplies each checked pair's displayed source and
directional `dependency`. These come from that same snapshot, never the open editor
graph. After choosing a new source, check once to display its evidence before
confirming relevance. Reconfirmation sends that displayed binding, including when
relevance was reopened; another source change before checking reopens it again.
Descriptors/results never enter mutation state, originals or retained setup.
Every inventory row retains saved entry facts, identity,
selection and parent-window candidates. Findings carry participating keys and
`completed`, `mismatch`, `possible`, `unknown`, `inconsistent`, `contradiction`,
`risk` or `excluded`, with an explanation and minutes only where justified.
These are advisory results, never receipts or saved originals. Invalid request
structure/limits returns 400 `planning-check-invalid`; existing read authority and
availability failures retain their normal statuses and private policy.

`PlanningIntervals` uses serving NodaTime rules, retaining both fold mappings.
Exact occupied intervals use [start,end); At needs explicit allocation, including
zero for a moment. Coarse presence, mixed/unbounded coverage and missing necessary
zones stay Unknown. Explicit civil windows include their final named granule;
stay checkout is exclusive. Same-frame civil-window unions can compare civil
coverage without claiming elapsed minutes. Interpreting their edges in an explicit
zone supports instant comparisons with clocked children. Local occurrence choices
fill only absent saved choices and revalidate the clock/zone/rules before reuse.

Containment evaluates full child coverage against the explicitly selected union,
retaining gaps and overlapping each covered span only once. Unresolved context
never defaults from ownership. Every supported placement outside is definite;
some contained and some outside is possible. Inconsistent selected input prevents
a containment verdict rather than being silently dropped. Physical occupation
uses assessed presence plus explicit single-traveller/incompatible-location
premises; stays and windows do not occupy their complete availability spans. Equal
explicit moments conflict under those premises. A moment conflicts at a span's
included start or interior, but not at its exclusive end. Positive spans can be
adjacent. Fold alternatives retain possible conclusions; missing dwell is Unknown.

Movement uses release End/known At allocation and target Start/At, never destination
End as a deadline. Negative exact gaps remain contradictions even without an
estimate. A relevant estimate can establish risk before unknown extras; 120 − 180
is a 60-minute risk. Alice's 60 − 30 − 15 is 15 minutes estimated slack, with source
and inclusion treatment displayed, without an arrival/attention guarantee.

An optional transfer `arrivalDeadline` is a structured `PlanningValue` with the same
precision/zone/occurrence validation as planning values. The existing value controls
start empty and infer no date, time or zone. Results identify **Intended arrival
(saved Start/At)** and **Arrive by … · check only** separately. Release 11:00,
intended arrival 13:00, explicit deadline 12:00 and relevant 90-minute travel with
confirmed zero extras produce 30 minutes intended-arrival slack and 30 minutes
deadline estimate risk. An end-only destination still has Unknown intended arrival
but can use the explicit deadline. Removing/changing it recomputes that assessment
without altering saved values or unrelated relevance. Coarse, unzoned or unresolved
fold deadlines remain Unknown; an invalid new value rejects. The deadline lives
only in the bounded private setup and is excluded from planning persistence, originals, files
and copies along with all other check inputs.

Input bounds are 512 entry refinements, 64 transfers, 2048 location assessments,
4096 explicit selection keys and 128 context keys per entry. Computation supports
at most 256 admissible containment placements and 2048 physical pairs. Exceeding a
comparison bound produces explicit Unknown remainder; inventory is never truncated
or silently promoted to a whole-Trip consistency result.

The mounted `PlanCheck` owner separates displayed results from saved graph facts,
ordinary/Planning drafts and mutable check inputs. Dirty drafts offer **Save and
check**, **Check saved version**, or **Return to editing**. Save and check calls
the active ordinary form's existing protected save and the existing Planning
workspace saves; failure, unknown outcome or later typing leaves the draft hold
intact and prevents assessment as saved. The action captures the Planning draft set
and versions before awaiting the ordinary save. Before each subsequent save it
checks that membership and intended content still apply. Typing during either the
ordinary save or an earlier Planning save stays dirty and returns to the explicit
save/saved-version choice; normal editing remains available. A fresh review does not merge its snapshot
into any mutation original. No Save on entry action is offered here; durable
refinements use the existing Planning form and its protected save.

Exactly one latest setup is retained in localStorage under
`wayfarer.latest-owner-planning-check`, bounded to 256 KiB and owner/Trip keyed.
The next authenticated editor snapshot fences/clears another partition before
rendering private review data. Denied access or a foreign owner reply clears it.
Results and dismissals are never stored. Unavailable storage is explicit and
falls back to this editor lifetime. No cross-device reuse, history, relationship
graph or preferences framework is promised. Native/private exports and copies
consume planning only and never read this local record.

Revalidation binds meanings/frames/dwell to membership, location, saved qualifiers
and rules; occurrence choices also bind clocks. Context selection binds parent
membership/meaning while current bounds recompute coverage. Directional route,
anchors, locations, mode and estimate changes reopen transfer relevance/extras;
release/arrival Journeys carry their own directional route and anchor-location
evidence even with a manual onward estimate. Label-only edits reuse answers and
time-only changes recompute results. Editing allowance or connection treatment and
minutes preserves route-relevance evidence; choosing a different estimate clears
its relevance and inclusion premises until explicitly reassessed. Participant sets,
physical pairs and selected context unions use stable entry identity order, so
display reordering preserves unchanged answers. Scope selection retains the old
traveller evidence for membership revalidation. What-if releases bind timing/frame evidence and
expire after 30 minutes or a UTC-day change. No what-if changes planning, estimates
or observed history. New entries remain visible; removed/reparented links reopen.
Edits stale displayed reviews, and request/identity positions fence late replies.
Dismissal collapses a finding while retaining its count; the next review resurfaces
it. Clear latest private inputs removes only this bounded setup and presentation.

Qualification: pure `PlanningComparisonTests` and `PlanningCheckTests`, mounted
`planningReview.test.mjs`, the existing real PostgreSQL cookie route/privacy case,
and one managed actual-control smoke `--grep 'optional Check plan keeps known findings'`.
Calculation/state matrices stay at the lower seams. Reuse unchanged accepted
WB1/WB2 persistence, import/export and public-projection evidence at its recorded
scope; this package does not requalify mobile, deployment or production.

## Mobile owner Check plan (#1083)

Use HTTPS with the current owner's bearer token and User role, even for
a public Trip. Start with the saved version of one Trip. Keep pending edits
visibly separate. A check never saves, contacts a provider or creates a receipt.

```http
POST /api/trips/30ec4fb2-e14c-4340-a54f-036c3ff80eab/planning/check HTTP/1.1
Authorization: Bearer <token>
Content-Type: application/json

{}
```

The [WB3 setup, findings and dependency rules](#optional-web-checks-wb3)
apply. Send only the setup object. Use exact inventory keys, including the
entry UUID for a repeated visit. An explicit `selection` narrows assessment
while keeping all saved entries and exclusions visible.

### Decode the complete assessment

A successful body has the WB3 fields and values with two changes. The contract
is `mobile-planning-check-1` and every row points into `parentWindowLists`
instead of carrying inline `parentWindows`. This excerpt abbreviates full keys
as T, R, P1 and P2 and omits unrelated fields.

```json
{
  "contract": "mobile-planning-check-1",
  "parentWindowLists": [[], ["T"], ["T", "R"]],
  "inventory": [
    {"key":"T","parentWindowListIndex":0},
    {"key":"R","parentWindowListIndex":1},
    {"key":"P1","parentWindowListIndex":2},
    {"key":"P2","parentWindowListIndex":2}
  ]
}
```

Read the ordered array at each zero-based index directly. Both visits have
the same two candidates, including any without a classified meaning. Choose
context explicitly by key. Indices have meaning only within this reply.
Even an empty inventory needs the table. Reject a missing table, absent or
out-of-range index, unresolved key, incomplete body, unsupported contract or
wrong owner or Trip. Accept only a complete HTTP 200 result for the current
request. Show independent unknowns, exclusions and findings together.

### Confirm and recheck movement

With P1 releasing at 14:00 UTC and P2 known only to the month, request
evidence first. Replace P1 and P2 with the returned keys.

```json
{"transfers":[{
  "from":"P1","to":"P2","estimateMinutes":45,"relevant":false,
  "allowance":"unknown","connection":"unknown",
  "arrivalDeadline":{"precision":"dateTime","local":"2027-03-02T14:30","zone":"UTC"}
}]}
```

Display the matching `movementEvidence` direction, locations and source.
For a Segment use `"segmentId":"<uuid>"` in place of manual minutes and show
the current route. Preserve the returned `setup` and its bindings. When the
traveller confirms the displayed manual estimate and no extras, send this
transfer in `setup.transfers`, replacing D with the displayed dependency.

```json
{"from":"P1","to":"P2","estimateMinutes":45,"dependency":"D",
 "relevant":true,"allowance":"none","connection":"none",
 "arrivalDeadline":{"precision":"dateTime","local":"2027-03-02T14:30","zone":"UTC"}}
```

Look for separate `findings` with `check: "movement"`. The explicit deadline
has `result.status: "risk"` and `result.minutes: 15`. Intended arrival has
`movement.deadline: null` and `result.status: "unknown"`. Saved End cannot
supply either a deadline or an intended arrival. Missing time stays unknown.

Changing manual minutes to 20 requires a fresh display, even if D stays
identical. Clear confirmation and both extra treatments on changes to
direction, source or minutes. Send the revised transfer unconfirmed.

```json
{"from":"P1","to":"P2","estimateMinutes":20,"relevant":false,
 "allowance":"unknown","connection":"unknown",
 "arrivalDeadline":{"precision":"dateTime","local":"2027-03-02T14:30","zone":"UTC"}}
```

Confirm again against the refreshed evidence. WB3 cannot prove what was
displayed. If a Segment route changes between display and confirmation,
submitting the old dependency reopens the answers. For example, the returned
`setup.transfers[0]` can now include
`{"dependency":"D2","relevant":false,"allowance":"unknown","connection":"unknown"}`.
Show `invalidated` alongside `reused`. Preserve independent valid answers.
Repeat with the latest returned setup. Another route change can reopen it again.

### Handle refusal without blocking Trip use

The strict UTF-8 JSON request limit is 262,144 bytes, including chunked
requests. The 30-second budget includes preparation and fresh authority
checks. The complete mobile success body may contain up to 4,194,304
uncompressed UTF-8 JSON bytes inclusive. A larger result returns HTTP 503
with only `{"code":"planning-check-too-large"}`. Explain “This optional check
is too large. You can still use your Trip.” Do not automatically retry,
truncate or promise that narrowing selection will help.

All replies are private and no-store. HTTP 400 `planning-check-invalid`
means correct the setup, 413 means reduce the request and 415 requires
UTF-8 JSON. Handle 401 (credential or identity conflict) and 403 (role)
without falling back to Web sign-in. A 404 can mean absent, foreign or
an older server without this route. It proves neither deletion nor support.
Respect `Retry-After` on busy responses. Other 503 failures, interrupted
requests and invalid replies leave the check incomplete. Keep previous
results visibly stale, discard superseded replies and keep ordinary Trip
actions available. WayfarerApp #136 G11-D owns local setup and presentation.
Paired and older-server qualification remains under #1060.

## Migration and qualification

`20261031191725_AddPrivatePlanning` adds five nullable JSONB columns without
backfill, inferred dates, new indexes or release-authority changes. Apply through
the normal maintained migration process before using WB1. Existing objects remain
unplanned. Back up the database before rollback: Down drops all five columns and
their private content. Old application binaries cannot provide the new import
preservation contract; operational rollback must retain the migrated data and avoid
destructive old-binary Trip replacement until preservation is restored.

Focused qualification lives in `PlanningValueTests`, `PlanningPostgresTests`, the
mounted `planningEditor.test.mjs`, and one managed Chromium smoke
`npm run test:e2e:shared-layout -- --grep 'private planning rough date'`.
Use the existing guarded PostgreSQL 18 `wayfarer_import_tests` prerequisite.
The existing Place structure, Region deletion, conditional scalar and native import
tests cover adjacent behavior; do not multiply their state matrices in the browser.

## Required WayfarerApp companion

Read-only inspection at WayfarerApp `e5f8353` confirms that `TripOwner` and
`TripControls` are synthetic Foundation selection/navigation surfaces. They are
not backend DTOs or full Trip editors and must not be expanded for WB1. The owning
Trip delivery phase after Foundation #2 must supply the required companion. The
live #2 explicitly excludes full Trip editing; this batch does not assign that
work to Foundation or invent a later implementation issue:

- Coherent bearer owner download/refresh using the new owner snapshot, public
  viewer redaction, and lossless DTO/domain/SQLDelight storage of every authored
  precision, zone/offset, qualifier, entry ID/order and absence through reopen.
- Trip/Region/Place/Area/Segment structured entry, repeated dates, literal summaries
  and refinement. No native date-control coercion or inferred local zone.
- MD03/MD05 durable authored intent and immutable attempts/originals, account/scope
  fencing, truthful local versus server-confirmed status, protected Set/Clear,
  later typing, unknown-outcome holds and explicit review/recovery.
- WB2 personal file/share/import preservation and privacy at supported surfaces;
  unsupported file UI must be stated as unsupported while transports preserve the
  model. Cross-owner cloning stays redacted; future own Keep/Start belongs to #911.
- WB3 supported checks and bounded owner/Trip-device input reuse in that package.

No mobile source was changed or Android/iOS qualification claimed. Mobile remains separately owned and incomplete; mobile agents implement and qualify
it. That work is not a backend/Web acceptance or #789 closure prerequisite. Final
combined backend/Web review remains separate from WB3 implementation.

## WB1 correction boundaries

The mounted workspace captures independent mutation dispatch order through the shared
API (including Segment ordering and Region deletion), using local object identity;
no ordering token enters server contracts or unrelated mutation comparisons. At App
publication, a local Planning attempt/acknowledgement fences replies dispatched
before it. Pending/uncertain attempts keep their published snapshot. Later current
responses can refresh clean Planning on all five types, including clean open forms;
dirty originals and later typing remain separate from the published server snapshot.
Sidebar dirty status and shared exits include Planning, with separate save scope.
Authoritative deleted IDs retain the exact durable draft and frozen operation.
Only attributed local changes are available to copy while current owner values
are unavailable. Deleted identities stay absent for the mounted session, so late
affected replies cannot recreate them. New identities still publish normally.
Historical success remains available after the target disappears. An explicit
comparison review checks the draft generation and intervening operations around
its read. Qualified historical evidence can release its exact hold. Owner GET
equality alone conveys no evidence about which operation committed.

Native replacement checks shared Planning holds before writing its tab-session
marker. A refused preflight keeps the same file, review and choices available
for deliberate retry. A lost reply after fetch keeps the marker across reload.

Public Region, Place, Area and Segment projections use identity as the tie-breaker
for equal DisplayOrder, with existing null Place orders still first. Unordered Tags
also project by identity. Stored orders and public freshness remain unchanged.
Waypoint positions already require a unique complete sequence at the strict read
boundary. Exact public bytes are compared across private writes without sorting or
normalizing responses in the assertion.

## Planning receipt recovery

Cookie and bearer clients can use `trip-planning-receipt-1` for Trip, Region,
Place, Area and Segment. Read the complete value and direct parent from one
owner snapshot. Issue with POST on the target's `/receipt/operations` route,
then PATCH `/receipt` with the proof and the exact marked request bytes. Set
supplies a complete aggregate. Clear omits `value`. Both supply the original
parent and aggregate, including an explicit null original when appropriate.

Lookup uses GET on the original `/receipt/operations/{operationId}` route
with the same proof. It can recover the historical result after target
deletion. Receipt results contain the locked parent and a nullable Planning
digest. Planning writes preserve Trip freshness and the public projection.

Editor and My Trips Check server records historical evidence and reads a fresh
owner comparison before cleaning a submitted generation. Later local edits
keep their own original until explicit adoption. When the owner comparison
is unavailable, the recovery view exposes only attributed local changes.

## Private Trip Schedule and offline grouping (#1079)

The User viewer fetches `GET /api/trips/{tripId}/editor/planning/schedule`
each time the dialog opens. The existing editor response policy covers errors
and authentication challenges. The read checks active ownership inside one
repeatable-read snapshot. Keep the query, filters and position in the page.
The private calendar adds nothing to print, embeds, personal interchange or Check plan.

For offline readers (#1060), use the existing typed Planning values and apply
these rules locally. The Web projection is a derived view, never a save format.

- Key each occurrence by Trip, type, target and entry. Empty targets have one
  unplanned row except for the unused internal Unassigned Places category.
  Without Places, its saved plans, Areas and retained content remain available
  in Schedule without a sidebar action. Keep flexible, unknown and unspecified separate. A Place
  planned twice on June 12 and once on June 15 yields counts of two and one.
  Sort by local clock within groups, then Trip title and ID, author order,
  aggregate position and stable identity. Local clocks across zones do not
  express an absolute chronology. Sort independent Week points by local clock
  before assigning lanes, even when both belong to one day and one entry.
- Preserve both bounds and all missing or uncertain states. Intersect only
  supported coverage with the visible period. For a flexible start and a
  known end, show the end with its start qualifier. For an August start and a
  September 10 end, keep the first in August's collection and the second on
  September 10. Supply no intervening days. Month-only stays and windows can
  span months but never match an exact date.
- A September 10–13 stay has three nights and a checkout anchor on the 13th.
  A date window includes the 13th. Neither occupies a timed lane. Exact
  intervals are half-open. An end at midnight can be read as an endpoint,
  without occupying time on the new day. Count each occurrence once per day
  even if both endpoints match.
- For an At clock, zero minutes is a moment. Absence means duration unknown.
  Without a zone, 23:30 on June 12 plus 90 civil minutes ends at 01:00 on
  June 13. Both days find the same occurrence. With a unique zone mapping,
  add elapsed minutes and convert back. In Europe/Athens on March 28, 2027,
  02:30 plus 60 minutes becomes 04:30. Mark the result as derived.
- Show a repeated clock once, preserving any selected offset. Keep unresolved
  folds, current-rule diagnostics, differing zones and unreliable ends as
  anchors without continuous blocks. Keep the allocation even at the edge
  of year 9999. Device time is only a navigation fallback.

`ScheduleOccurrence` uses `PlanningIntervals` to decide continuity.
`wwwroot/js/Schedule/calendar.js` owns period intersection for display and
search. The calendar controller takes navigation and photo callbacks from
each host. The private viewer still requests one Trip.

### My Schedule and progressive coverage

The signed-in menu opens `/User/Trip/Schedule`. Device time selects today
and the Week scroll position. The calendar applies the same civil rules
above across Trips. Offline clients can group owned snapshots identically
without sending search text or adopting the Web transport.

`POST /api/trips/planning/schedule` is read-only. The JSON body carries
`trips` (an empty array means all owned Trips) and optional inclusive
`first` and `last` civil months. Search omits month constraints so that
open and undated results remain reachable. Text matching stays in memory.
One active-owner repeatable-read transaction admits batches of 24 directory
rows from a forward-only PostgreSQL cursor. Selection intersects this set.
The reader streams narrow projections for each kind and emits NDJSON after
at most 32 target candidates, including empty batches. Media references use
the existing owner preview checks. Only the terminal `complete` frame proves
coverage. After an interruption, local navigation within the same scope
keeps received rows and the incomplete status. Retry starts a fresh read.
No cursor crosses requests. Explicit access loss clears the inventory.

This keeps the first results independent of a complete graph download.
Full coverage still visits the selected targets and holds a database
connection while streaming. The client keeps matching inventory in memory,
recycles offscreen card groups and provides Day and the full Week agenda
for lane overflow. A new request aborts superseded work. A private viewer
tab compares the selected identity and saved values against a fresh owner
snapshot before revealing it. No query or selection goes into a public URL.

### Mobile coverage and pending edits

Use [owner Schedule v1](mobile-owner-schedule.md) online for the visible
period, including spillover, or an explicit range. Apply the shared
civil rules above. Use the server's occurrence facts on pages and for
the selected open item. Interpret all other entries in that same owner
snapshot locally under G11-A2.

For five downloads among 100 Trips, browse all 100 online. On connection
loss label the five current account and server downloads with their last
check. Distinguish no downloads from no matches. Browsing a sixth Trip
does not download it. Offline, use the local reader including pending
edits. Refresh the range on reconnect and let ordinary editing resume
synchronization. Restart on changes of local generation or reconciliation.

Suppose the owner renames downloaded Harbour to Crete locally. Another
device adds Lunch remotely under Harbour. A complete Crete query can miss
Lunch. Keep locally eligible Museum pending with its last check, mark this
Trip incomplete and keep unrelated verified hits usable. Withhold final
counts and definitive emptiness. A current qualified editor refresh for
the same proven lifetime brings Lunch into the base. Overlay the pending
rename before matching. Both now match Crete. Reverse search for Harbour
drops root-only hits but retains independent label, name or journey hits
even beyond a preview. Re-evaluate descendants and journeys after renames,
include moves in and additions, remove moves out and deletions and recompute
loose membership. Apply current qualified data to unaffected values.

A page omission, digest or matching ID cannot prove completeness, deletion
or successful write. Never fetch graphs to fill pending coverage or submit
draft values from Schedule. Keep online comparison evidence separate.
Resolve affected conflicts through #1019 editing and freshly select before
online navigation. Never apply recovery to a replacement lifetime. Removal
ends offline eligibility without clearing pending recovery. Retire withdrawn
private data immediately and preserve the separate editing recovery record.

## Approved public Schedule (#1079 F4–F7)

The sole #789 exception is the reader projection of an explicitly approved
guide. The private aggregate stays private. No native contract changes.
Migration `20261219120000_TripGuide` adds two unmapped Trip columns.
A null JSONB guide means Hidden, including on upgrade. Each selected item
binds a typed public target and private occurrence key to civil bounds,
meaning, uncertainty and consented clocks. No excluded rows, labels, Notes,
media inventory or object names are persisted. Downgrade loses consent.
Apply both guide migrations before starting the new writer, including
`20261219130000_GuideAreaDestination` on databases already at TripGuide.
It retires stranded Area bindings in empty Unassigned Places and checks
moved Areas at transaction end so retained Places can arrive in either
write order. Downgrading enforcement cannot restore approval.

The owner editor route under `/api/trips/{tripId}/editor/guide` compares
saved and approved occurrences. Preview and reader use the same projection.
The typed Web operation `guide-save` uses the structural receipt contract,
Trip target, antiforgery and a serializable root lock. It checks the comparison
digest and proposed result again. A scoped session proof permits lookup
after reply loss. Preserve unresolved proofs separately from current
review. A new explicit Hide checks and rotates the revision, invalidating
earlier proposals. Historical evidence has no authority to republish.
Planning never writes guide values or Trip freshness. Lifetime triggers
rotate the revision and remove affected bindings during bulk or individual
changes. A native rebuild also clears root consent. Graph constructors
cannot map these columns into copies, versions or composition results.

For #1060, private offline readers retain the grouping above. The Web
reader at `/Public/Trips/{id}/schedule` is an online no-store presentation,
outside native interchange and offline caches. An approved stay from
June 10 through 12 gives Days 1–3. A June 15 window starts on Day 6,
regardless of omitted June 8 bookings. Only shown clocks affect time order.
Month anchors identify private review rows only. Loose suggestions have
no day. Independent endpoints use the earlier civil day for grouping and
show both relative days on one card, without continuous coverage. Tokyo
June 11 to Los Angeles June 10 alone gives departure Day 2 and arrival Day 1.
Each clock needs its own approval. Sort that journey by the Day 1 arrival
or as untimed if withheld. On the same day use the approved departure
first, then the arrival if only that clock is shown. Recheck public visibility on every read.
For #1058 include these routes, migration, protected receipt, viewer and
editor indicator in integrated scope alongside both private calendars.
Keep existing API, print, export, progress and media authorization separate.
