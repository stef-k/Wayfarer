# CHANGELOG

## [Unreleased]

- **Before upgrading to 2.0.0**, switch any SQL searches or alerts for technical
  logs to daily files or service output. PostgreSQL stops receiving diagnostics
  even where the feed works today. Existing rows stay in place and application
  audit history continues. See [log access and retention](docs/self-hosting/operations.md#read-logs) (#1115).

- Preserve credit line breaks when reimporting unchanged Google My Maps KML.
  Downloads now identify unsupported characters by field. For older files
  with conflicting credits, request a fresh Wayfarer export (#1111).

- Clarify how to host Wayfarer at the HTTPS root of a domain or subdomain
  and use the same public address for QR, copied and manual mobile pairing (#1110).

- Protect pending Notes and Planning edits when an imported file updates an
  existing Trip. Review older work on the web before saving it, including
  changes applied or copied into existing stops. Owner APIs support the same
  comparison. Deployment checks keep affected writes closed during recovery
  on older servers. Mobile implementation and device checks remain separate (#1109).

- Support permanent read-only public Trip downloads through a dedicated bearer
  API. New downloads and refreshes check current permission. Saved copies retain
  eligible routes and credits without photos or personal data. Mobile client
  support is tracked separately in WayfarerApp #133 (#1108).

- Browse saved owner Visits by UTC date, Trip, status and historical names
  through the private mobile API. Reopen a stay with its current photo context.
  Read current Trip Progress without downloading history, with per-Place
  counts through 25,000 Places and full totals for larger Trips.
  Web Visit search now breaks arrival-time ties consistently across pages (#1103).

- Let mobile Trip owners check saved plans through the private bearer API.
  Results keep deadline risks separate from unknown arrival times and
  reopen changed movement assumptions without editing the Trip (#1083).

- Query owned Trip activities by date, Trip and search through the private
  mobile Schedule API. Open a specific visit against current owner data
  and check photo availability without contacting Immich. Offline browsing
  and paired device qualification remain with WayfarerApp (#1082).

- Restore the published Trip Editor by loading lazy scripts and styles from the served Vite directory (#1093).

- Update MvcFrontendKit and its build tool to 1.1.1 so both use the patched YamlDotNet parser for frontend configuration (#1092).

- Let bearer clients discover and read private owner Trip photos and covers
  through Wayfarer. Clients can confirm saved details without downloading
  unchanged JPEGs again. Owners can also view photos attached to a selected
  Timeline Location online, including private manual attachments without GPS.
  Saved Visits also support online journal photos at any age. Recent polling
  can supply Visit context. Older history selection still depends on G13.
  Device delivery and offline Trip qualification remain with WayfarerApp (#1087).

- Clone eligible public Trips with long names and complete credits. Explain
  when required credits cannot fit and recover the original result after an
  interruption. Save Recovery now lets owners acknowledge duplicate risk when
  a Clone can no longer run and its history is unknown. Large valid credits
  survive PostgreSQL readback and Google KML export (#1081).

- Share selected activities as a relative-day Trip guide. Preview individual
  local times, keep private edits separate and revoke sharing from the viewer.
  Compare repeated visits and month-only choices privately. Share journey endpoints
  separately. Review and revocation remain available after an interrupted
  request. Existing Trips start Hidden. Apply TripGuide and
  GuideAreaDestination to retire Areas that lose public visibility (#1079).

- Open **My Schedule** from your account menu to see activities from your
  Trips together. Filter by Trip, search across plans and return from the
  original Trip without losing your place. Results load progressively (#1079).

- Read saved Planning in a private Trip Schedule beside Read. Browse months,
  weeks and days, find repeat visits and keep flexible or month-only plans
  separate from dated activities. Private calendar details stay private (#1079).

- Select managed ingress checks separately from ordinary operator CI. Require
  reviewed native qualification and independent recovery evidence throughout
  application publication. Maintainers can regenerate evidence without publishing
  or editing unrelated source. Verify the actual producer attempt, selected
  operator, writer refusals, recovery archive timing, effective restore generation
  and managed TLS continuity. Transfer the exact exercised image and disposable
  bundle for independent recovery during authorized regeneration (#1070).
  Check archive custody, informed recovery decisions and both restored and
  final readbacks against deployment and history preparation receipts. Reject
  contradictory Trip creation records and reused maintenance containers.
  Validate plans with native operator types, including backup paths containing
  plus signs or Unicode. Require preparation helpers to exit successfully
  before accepting completion (#1075). Check managed Region identity, timing,
  restart intent and certificate validity (#1076). Require both approved
  native journeys and clean inspection of their immutable uploads. Bind the
  published Release to the reviewed preflight. Separate native testing and
  bundle assembly from write credentials and check the transferred bytes
  before publication and public installation (#1070).

- Verify one complete public predecessor for both Linux architectures and
  stop stable application publication on conflicting release metadata,
  predecessor drift or an occupied tag. Refuse native pushes that reuse
  preparation from another workflow attempt (#1069).

- Service ASP.NET Core Identity and the Noble runtime at 10.0.16 (#1054).
  Install the replacement release when available. Native installations also
  need a serviced ASP.NET Core 10 host and a restart. Supported Compose
  installations receive the runtime with the replacement application image.

- **Native Linux ARM64 upgrade prerequisite (#681).** Verify the
  [Chromium sandbox and service permissions](docs/self-hosting/native-manual.md#native-linux-arm64-sandbox)
  before switching releases. Affected Ubuntu hosts may need a narrowly scoped
  AppArmor permission for the matched shell. Without it, new map thumbnails
  and PDF exports may be unavailable. Docker and wayfarerctl require no changes.

- Recheck the incoming API credential before showing an Area deletion preview.
  Bind both Web and bearer approvals to the reviewed order of surviving Areas.
  When that order changes, require a fresh preview before deletion (#1043).

- Keep the Trip and planning photo pickers available while checking an earlier
  save. If its result is still unconfirmed, retry that exact save without
  closing the picker or losing new selections. Wait for a fresh read of the
  same target after a settled save before allowing another photo edit.
  If preparation fails before a save is sent, keep the selection and check
  the owner gallery before allowing another save. If the comparison behind an
  existing selection changed, require explicit review before adding photos
  or committing a staged cover. Choosing an Immich cover still does not save
  it. If an add is refused, keep the selected order and mark the exact previews
  that need replacing, even after another photo save or a reload. Reload keeps newer
  selections, including a cleared tray, and an earlier refusal cannot undo
  those edits or bring back a cancelled selection (#493).

- Keep Trip sharing and planning photo edits tied to the Trip or item the
  owner opened. If it was replaced while still on screen, keep drafts and
  save history and ask the owner to reopen before editing or staging a cover.
  A reopened Trip or planning item can save while the previous lifetime's save
  is still unconfirmed (#493).

- Settle expired Timeline and Visit photo saves without resending the edit.
  Keep the original result separate from the current photo or sharing state,
  and preserve newer work when an old reply arrives. Retired photo saves
  wait for the exact saved placement, even after an Immich disconnect or
  reconnection, so the owner can still remove the old attachment. A retired
  sharing save on a deleted Trip does not block another Trip with current
  settings. If an older proof cannot identify the original Trip lifetime,
  its current settings are reported as unverifiable. When recovery and Retry
  overlap, only the latest settings read reports whether current settings
  are available (#493).

- Recheck Immich eligibility on buffered public Trip and catalogue covers. A
  changed Timeline preview can be replaced privately on the same Location.
  Native Trip export and import omit live photo links from ordinary covers.
  Public Trip APIs and pages omit those links from legacy authored covers without
  changing the owner's saved values or blocking independently shared covers (#493).

- Recheck live covers before sending public Trip details or catalogue results.
  Recheck preview bytes after a shared wait before listing Immich photos.
  Number public Place, Region and Area thumbnails from the previews that load
  and omit the gallery when none do (#493).

- Keep eligible photos in public listings when another photo is withdrawn while
  the request is pending, including an independently requested visitor image.
  Captions and navigation follow the previews that load.
  A changed Visit preview must be selected and saved privately before the owner
  can share it again (#493).

- Add private Immich photos to saved Visits, with matching against each saved pin
  and interval. Public Trips can show a flat journal gallery independently of Visit
  progress. Inclusion and each delay or Hidden Area exception require a separate
  review. Moving a photo or correcting the Visit retires the old image URL (#493).

- Attach ordered Immich photos to owned Trips when enabled by the installation.
  Photos start owner-only. Public viewing rechecks each attachment's consent,
  folder, and approved preview without blocking the Trip itself (#493).

- Package the official image-webp 0.2.5 release in place of the temporary Git pin
  for the image helper (#877).

- Bearer clients can deliver up to eight independent queued check-ins in one
  request, keeping each original capture key and its existing recovery path (#951).

- Select an account-wide Active Trip from My Trips or a bearer client. Fresh
  automatic observations credit Places in that Trip. With the selection clear,
  location history and deliberate Backfill remain available. Returning to a
  previously active Trip starts a new visit confirmation period. My Trips shows
  pending changes across tabs and reloads, then checks the current choice after
  recovery (#1030).

- Protect Web Trip creation, deletion, cloning, KML import and Compose actions
  with retained attempts. Check saved results from **Save Recovery**, including
  after a role change. Recover KML imports in the original tab without the file
  (#1019). Managed Caddy enables the protected writes and refuses delayed legacy
  lifecycle submissions after restoring v1.9.22.

- Add protected bearer creation of a private Trip from a Name and optional
  Notes. Exact replay returns the original Trip and Unassigned Region IDs
  after a lost reply. The receipt is available independently of a later owner
  read (#1019).

- Recover private Planning Set and Clear through the Editor and My Trips, with
  typed receipts on cookie and bearer routes for all five Planning targets.
  Preserve newer drafts and require a fresh comparison before adoption. The
  floor-five ingress excludes legacy cookie Planning writes through restore,
  while existing Segment receipts and unmarked bearer Planning remain available
  (#1019).

- Recover Segment create, edit, order and confirmed deletion after a lost
  reply. Web and bearer duration edits share saved-route eligibility and can
  reset to the original provider estimate without contacting the provider.
  Segment and Planning dispatch v4 uses a durable ingress fence. The first v4
  upgrade requires the bundled target operator. Start and restore retain the
  fence, including with a verified external proxy. Cancelling Segment deletion
  allows a fresh preview (#1019).

- Add durable Region, Place and Area edit receipts, Web draft recovery, and shared account-deletion ordering for protected Place geocoding (#1019).

- Recover mixed Trip metadata, tags and progress sharing through the Editor,
  Viewer and My Trips. Owner bearer clients can replace tags and set or reset
  the saved map view with receipts. Upgrade with all Trip writers and catalogue
  cleanup stopped before activating v2 (#1019).
  Correct rejected fields and save again, and keep a pending sharing choice
  from enabling progress after a newer private edit. Concurrent source
  changes that prevent cloning now return a retryable refusal.

- Recover Name and Notes saves in the Trip Editor and My Trips after a lost
  reply. Preserve newer drafts and ask before adopting a changed comparison
  value. Add the corresponding protected bearer endpoints and a database
  migration for Trip operation receipts (#1019).

- Show an assigned Activity named `Unknown` in both public Timeline layouts.
  Locations without an Activity show the localized missing-data icon (#994).

- Associate the Timeline Settings Time Threshold label with its dropdown and
  keep a rejected custom delay visible and editable with its error (#993, #997).

- Show the recorded and viewer times for the same event in private live Timeline
  details, even when the two time zones differ (#1001).

- Return a private, non-cacheable `trip_not_found` response with the requested
  Trip ID when an authenticated planning read confirms its absence (#1013).

- Make My Trips and Public Trips paging deterministic by sorting ties by
  ascending Trip ID. Each page reflects the catalogue at the time of its
  request (#1011).

- Keep language switching unavailable while a Planning save is pending or
  unconfirmed. Keep Viewer visit-progress sharing at its last confirmed setting
  while a save is pending. Localize refresh guidance after a lost reply and
  distinguish unavailable Trips from private Trips. Use the selected content
  language for localized Identity pages (#960).

- Add a browser-local English and Greek language preference, localized shared
  navigation and Trip presentation, and draft-aware switching in the Trip
  Editor (#960 Area 1). Preserve a linked Viewer camera when highlighting a
  Segment and use the live document language in browser print. Localize mutation
  recovery, route proposal and Plan Check feedback, map marker labels, route
  summaries, Region controls and the canonical Region label, drawing guidance
  and live distance, both map rulers, map toolbar announcements and selection
  and editor discard prompts, map coordinate feedback, and save and sharing
  recovery. Wait for the latest toolbar camera move through animated navigation
  and map reflow. Keep a pending Place coordinate while editing its name.
  Localize generated Region and Place names in new drafts.
  Improve the dark Editor and language controls. Load the private Viewer graph
  and owner visits in one split-query snapshot. No database migration.

- Add bearer Family/Friends creation, scoped invitation management, recipient
  disclosure and responses, reviewed Leave and My sharing readback (#982).
  Family/Friends owners can review a chosen successor or confirm disband when
  every remaining member account is deactivated. Web and bearer share the
  live-pending invitation rules. The User Members page asks the sender to select
  another account if the invitee disappears or becomes inactive. Group deletion
  coordinates with account deletion across membership and invitation history.
  No database migration.

- Add `eventUtc` to Web and bearer Group location reads so history can open the
  selected location's UTC day. Read Group policy and active memberships together
  before selecting or counting locations (#981). No database migration.

- Select the maintained stable .NET 10 SDK for ordinary builds, nested tools,
  temporary source clones and Docker restore, allowing newer minor, feature-band
  and servicing versions without selecting a different major (#986).

- Preserve host handling of aborted invitation reads without a synthetic warning or
  validation error. Read public Trip graphs and permitted visit progress in one
  bounded snapshot with split queries, retaining complete content and privacy
  while avoiding independent collection joins. No database migration.

- Share the Trip Editor base-map setup with full composition and lightweight Copy,
  retaining project branding, accessible attribution labels, server-resolved provider
  credit and tile retry/concurrency. Keep wrapped credit, comparison status and
  fitted selection geography clear on narrow maps. No database migration.

- Make #911 complete-route adoption readable in composition and Copy: show saved
  duration beside distance/source, preserve unavailable versus zero and fractional
  values, and identify changed profile/provenance facts with compact details.
  Transfer narrow-screen source-selection focus to the visible selected inspector
  context before candidate replies, retaining source navigation and independent drafts.

- Correct #911 assembled Clone/native boundaries: revalidate the incoming bearer
  credential after acquisition waits and retain its barrier through commit;
  preserve type-scoped UUID identities through native parsing, mapping and reviewed
  replacement ownership checks; normalize native CreateNew sibling orders from
  the visible source sequence before fresh IDs replace tie-breakers. Keep source
  graphs/files and ordinary replacement identities/order unchanged. No migration.

- Add #911 lightweight Copy to existing Trip from My Trips, the editor and eligible
  source viewers. Reuse shared copy/adoption, placement, lifecycle and route cores
  for atomic selected content/dependencies/credits in an existing owned destination,
  with live-source review originals, current cookie/bearer authority, explicit planning,
  media omissions, public freshness and honest unconfirmed-save feedback. Preserve
  newer drafts and provide the same destination editing link without a comparison
  workspace. Add bearer native-v5 owner downloads and complete native import/review
  transport through the existing codecs/importer; document field precision and
  presence/Clear semantics. No database migration. Mobile implementation and both
  final assembled-feature acceptance reviews remain separately owned.
  Recheck native duplicate authority after account waits and retain known committed
  success when current inspection or derived effects fail. Bind copy-pair replacement
  consent to the confirmed choices, retaining newer input in its original context.
  Expose selected fields and explicit own planning for nested Region children without
  submitting a second top-level child choice.
  Keep authored child choices across scope toggles/reselection and reconcile direct
  and nested identities inside each local review/block, refusing conflicting drafts.
  Show folded children's effective container and resolve incompatible After placement
  explicitly. Log native post-commit failures using only type, phase and stable IDs.
  Bound the real thumbnail-invalidation and warmup-scheduling warnings to operation,
  Trip ID and exception type, preserving independent best-effort effects and saved truth.

- Add #911 integrated Web Layout B and My Trips composition entry/resume. Create
  ordinary independent versions, deliberately start/continue a source pair, review
  A/B hierarchies and complete geography on one shared map, select copies/reuse/fields,
  scope, destinations, blocks and approved route dependencies, and edit C with a
  saved-comparison return path. Preserve newer input and account-scoped local choices,
  use existing domain consent, and Finish/Delete without changing the sources.
  Unfinished C retains ordinary publication and credits. Add bounded source discovery
  and a cookie coordinate-only preview adapter; no database migration. Lightweight
  existing-Trip copy, mobile implementation and final combined reconciliation remain separate.
  Correct item/block Notes ownership and preserve their independent drafts; share
  approved route dependencies with nested Region child copies. Settle superseded
  Refresh loading, validate preparation replies before previews or writes, report
  unconfirmed Finish outcomes, and distinguish retained originals from current C
  without replacing choices or silently renewing the review.
  Keep unchanged workspace reads free of mapping writes despite PostgreSQL JSONB
  formatting, while retaining durable removed-destination reconciliation and the
  existing coherent-read, ownership and Finish/Delete barriers.
  Refuse browser-root finalization when terminal discovery pins a still-live helper.
  Initialize fresh/incomplete receipt-cleanup cursors safely and preserve continuation.
  Propagate navigation cancellation without an API 500; retain managed-import error ownership.
  Load editor/cache graphs with snapshot-bound split queries and make mutation-loader
  statement-consistency choices explicit; release cache snapshots before external fetches.

- Add #911 selective composition backend actions for captured A/B matching suggestions,
  manual reuse, durable separate/skip/removal/re-add decisions, selected field groups,
  Region scopes and current-C container/ordered-block placement. Reuse domain
  consequence and route staging cores; compatible source routes retain exact
  measurements/provenance. Save content, dependencies, order, credits and decisions
  atomically, with cookie/bearer security and no live-source reacquisition. Existing
  workspaces keep their initial A mappings; no schema migration is required.
  Preserve unchanged authored route measurements through the ordinary editor policy,
  enforce the approved route-clear effect, and reject malformed nested route facts
  before profile discovery. Suggestions have a 20-result bound, without a fixed
  total-work guarantee. Layout B/My Trips, lightweight existing-Trip copy and mobile
  delivery remain separate.

- Add #911 Batch 2 atomic owned versions and durable composition lifecycle APIs.
  Share direct graph construction with Clone, normalize destination sequences,
  preserve authorized planning and precise routes, resume current C, and Finish
  without changing its visibility/content. Cascade workspace/origin cleanup with
  destination/account deletion. The additive migration has no backfill; rollback
  loses comparisons/origins but keeps C. Layout B and mobile implementation remain separate.
  Classify all six lifecycle mutations in the exhaustive cookie/bearer security
  inventory and preserve nullable Segment Notes through shared copy route staging,
  including existing foreign Clone, without changing ordinary route creation.

- Correct #911 Batch 1 copying of valid title-only credits and preserve inherited
  attribution when titles/licences coincide. Show public credits without an owner
  name, improve inherited-terms contrast and use authored Segment titles on map
  hover. Keep policy/credits at the Trip boundary; align copy/export qualification
  fixtures with explicit grants and foreign-media omission. Admit exactly assessed
  rustup 1.29.3 while retaining compiler 1.90.0 and existing trust controls.

- Add #911 Batch 1 portable Segment titles, structured credits and explicit
  own-contribution policies. Legacy public Trips are effectively view-only for
  other-user Clone/download; owners retain authorized access. Add protected Web/API
  edits, readable public/PDF credits, complete native v5 and generic Google
  attribution preservation-or-refusal. The additive migration leaves old titles
  and policies null; rollback drops the new content. Composition Batches 2–5 and
  mobile/native qualification remain separate.

- Admit stable .NET major 10 minor/patch releases at or above 10.0.13 for history
  qualification, replacing the patch allowlist that rejected runtime 10.0.15 before
  PR #974 ordinary tests. Select stable major 10 in hosted .NET setup; preserve
  independent dependency/ICU checks, semantic generations and prepared state.

- Accept optional `OriginalServer` and `OriginalAccountId` descriptions in native
  recovery CSV and Wayfarer GeoJSON, for original and effective records (#973).
  Both, either or neither are valid; authenticated destination ownership and strict
  value admission remain unchanged.

- Fence the complete private Web Create draft during account recovery (#971),
  including map selections and Notes dialogs; serialize owner rechecks while
  retaining the original draft and frozen attempt. Reject nonfinite measurements
  in both ingestion APIs before filtering/effects, preserving UUID retry precedence.

- Add the private Web Timeline calendar (#953 W1/W2): Day/Week/Month/Year/Custom,
  capture/viewer dates and both detail clocks, direct date activation, marked month
  discovery and inclusive Custom ranges. Offer optional private Notes/address,
  activity and saved-area filters, same-tab restoration, exact paged Records including
  unmapped entries, and independent unsampled distance with optional recorded path.
  Preserve excluded source barriers, protected edit drafts, camera intent, exact rule
  precision and honest unknown/partial/live-pagination limits. Public/Group/embedded,
  all-history and mobile consumers keep their separate contracts.

- Automatically prepare current history time/text data during supported offline
  installation and upgrades (#966). Preserve compatible data and committed progress,
  rebuild only affected generations, and require independent target history readiness
  before managed activation. Retain schema-helper replay protection, receipted
  preparation-only resume, backups/capacity checks and longer-window progress.
  Ordinary startup and recovery-set restore perform no history backfill.

### Changed
- Give Web Trip Viewer and Editor consistent desktop sidebar presets (Standard,
  Half and Full), drag/keyboard Custom sizing and Hide/Show restoration (#961).
  Remember intended widths separately in this browser, retain drafts and selected
  details, and keep maps alive through Full/hidden transitions. Preserve compact,
  phone, embedded and print behavior. Mark both desktop resize edges with a small,
  neutral centered grip, restrained hover emphasis and visible keyboard focus.
- Keep Viewer route navigation fitted at near-Full Custom widths and on small or
  short map canvases (#961). Share bounded margins and overlay fallback across
  Segment selection, explicit centering, print and reversible layout offsets;
  hiding a nearly covering panel reveals the fitted route.
- Complete Quill retirement (#939 W3): remove the npm dependency and exclusive
  transitives, copied distributions/maps/notices, layout switches, image-blot helper,
  vendor CSS and class/list interpretation. Keep semantic HTML, finite standard
  fonts/alignment, sanitization, canonical/proxied image policy and feature-owned
  drafts/originals/attempts. Older formatting may need manual repair; opening Notes
  or saving another field does not rewrite stored Notes. Text extraction changes
  require the existing controlled history text preparation for `history-text-2`;
  time derivation is unchanged. W1/W2 are accepted; final combined review remains pending.
- Correct native Notes paste/drop validation to inspect decoded image URLs before
  insertion: ordinary text mentioning data images pastes normally, while unsupported
  images reject the whole transfer with feedback. Preserve finite font/alignment
  styles using valid whitespace/comments around CSS priority tokens and declaration
  boundaries, including duplicate-declaration precedence (#962).
- Migrate the remaining Web Notes consumers to the shared Tiptap 3.32.2 engine
  (#939 W2): Location Create, Bulk Notes, Visit Edit and all five Trip owners.
  Preserve ordinary MVC validation, bulk execution/selection, feature-owned drafts,
  immutable save attempts and uncertain-outcome recovery. Repeated FIFO prop echoes
  retain newer typing and live selection/history. Explicit owner adoption also
  replaces coalesced local reversals and retires obsolete history; creation/edit
  reset retires only its Notes session. Create validation retains the attempted timestamp. Keep Visit
  strike and H1–H3, Trip alignment/fonts, labelled URL dialogs and independent instances.
  Reject unsupported transfers before insertion with feedback; keep canonical image
  URLs, secure proxy previews and failed-reference feedback. Render standard HTML/styles;
  historical formatting may need manual repair. W2 is accepted; W3 completes dependency
  and published output reconciliation below the final combined review gate.
- Replace Quill in protected Location Edit with the shared native Tiptap editor
  (#939 W1). Keep untouched Notes and existing protected save/recovery ownership.
  Add finite standard font/alignment CSS to rich-note normalization. W3 removes older
  Quill classes. Remove formatting preserves text, links and images; image previews
  stay behind the secure proxy. Older formatting may need manual adjustment when
  edited. Remaining consumers and final Quill removal are covered by W2/W3 above.
- Pin reproducible frontend builds to Node 24.22.2. Offline Windows CI cleanup
  selects the highest verified preinstalled stable Node 24 at or above the existing
  24.22.1 security minimum, with executable/version, x64 and npm checks. Preserve
  certificate-trust validation and reject prereleases, other majors and older versions.
- Add optional Web Profile photos (#881), accessible crop controls, private exact-Group
  identity and an independent default-off account preference for public Trip names.
  Preserve backend colors/history dots and exclude photos from print/thumbnails/exports.
  Normalize bounded JPEG/PNG/static WebP through the contained helper, fence mutations
  with Identity concurrency state, and recover private durable orphans after erasure.
  Retain the strictest administrator, host and endpoint request ceiling through MVC,
  including chunked photo uploads without Content-Length.
  Reject private/no-store origins in the generic image proxy. Adds nullable photo
  identity/default-off consent migration; uses existing Uploads storage. Mobile UI
  implementation and native qualification remain separately owned.
- Add manual Admin Activity consolidation (#865): preview catalog names and aggregate
  Location counts, then atomically move classifications, preserve distinct nonblank
  descriptions and permanently redirect retired numeric IDs to the destination.
  Reject stale choices and conflicting operations safely with refresh/retry guidance.
  Names are not aliases: future imports may recreate the retired source name.
- Add optional Web **Check plan** (#789 WB3): fresh coherent saved-entry inventory,
  explicit context-window unions with gaps, qualified physical checks and movement
  slack/estimate risk. Show known findings beside Unknown and explicit exclusions;
  keep ordinary saves independent. Add targeted check-only inputs, protected
  Save and check / Check saved version / Return choices, bounded latest private
  device setup with dependency/identity fencing, and transient counted dismissal.
  Preserve later Planning typing through every Save and check await. Bind Journey
  endpoints independently of estimate source, retain relevance evidence on allowance
  edits, and reuse unchanged physical premises through display reordering.
  No planning/history/estimate mutation, provider calls, new migration or export of
  local setup. Final combined backend/Web acceptance remains separate; mobile
  agents own their implementation and qualification.
- Complete native personal export/import (#789 WB2): owner-only, default-off native
  v4 planning inclusion with downloaded-file disclosure; public/default output
  remains v3. Preserve typed planning, holes, graph references/order, Notes/tags,
  provenance and exact measurements. Add file/current-content-bound update review
  with Keep/Use/Clear and annotated-removal consent, atomic replacement, retained
  Web files/choices and uncertain-outcome replay holds. Reject incompatible or
  ambiguous planning-bearing files before fallback. Document consumer contracts;
  no new migration or application-version change. WB3 is described above; final
  combined review remains separate. Mobile agents own their qualification.
- Add optional private planning to Trip, Region, Place, Area and Segment (#789 WB1):
  typed repeated/partial/end-only values, explicit precision and optional UTC/IANA
  clocks, whole-aggregate protected Set/Clear, coherent owner reads and existing
  Web editor controls with retained drafts and uncertain-save holds. Keep public
  reads/downloads/cross-owner copies and public freshness free of planning.
  Add five nullable JSONB columns; extend structural/deletion originals and retain
  same-ID/type planning through legacy native replacement. Reject unreviewed
  annotated removal atomically. Personal native v4 files and Check plan are
  described above. Future own cloning/versioning and the mobile companion remain
  separately owned; this does not complete #789. Bind normal Region ordering to
  complete Planning without adding it to independent coordinate dependencies.
  Preserve acknowledged Planning across unrelated replies, include separate saves
  in status/exit consent, expose deleted-target draft recovery, hold contradictory
  negative replies, and explain import preservation refusals with Cancel/Create copy.
  Bound Planning publication by workspace dispatch order so current authoritative
  refreshes still apply. Preserve deletion authority and recovery/exit protection
  across late replies, and stabilize tied public collection order by identity
  without changing stored order or public freshness.
- Protect single-record Location edits/deletes with selected originals, exact-byte
  action identities, atomic effect/receipt commits and recovery after uncertain
  replies (#947). Migrate Web Edit, inline Activity and per-row deletion together;
  refuse unconditional routes. Preserve exact capture instants on movement,
  optional address replacement/manual Clear and keyed non-resurrection, including
  damaged-record deletion. Fence delayed original-create address publication.
  Genuine bulk tools retain explicit weaker semantics with final locked append.
  Finite Quartz receipt cleanup never expires phone work; companion mobile/native
  implementation and qualification remain separately owned. Adds one nullable
  publication-control column and the receipt table/indexes; no feature flag or
  extra deployment prerequisite.
  Retain toolbar Clear/map/image intent and the draft's original time-zone/DST
  interpretation across reloads. Restore pending Activity selections, use fresh
  originals after settlement and reject malformed acknowledgement timestamps.
  Let retained time drafts missing their zone explicitly review and confirm a
  time/zone/DST interpretation without losing other edits or earlier attempts.
  Preserve independent form drafts across inline Activity saves and retain newer
  selections/Clear while an older save completes. Reject duplicate-member response
  JSON before settlement/recovery and use problem media types for protected
  pre-action failures; clarify detail-only cookie-first read authentication.
- Remove #887's temporary integration gate from bearer import discovery. Upload
  availability now reflects the effective upload configuration and existing
  supported, qualified storage checks. Mobile recovery/native acceptance and
  deployment/store qualification remain separately owned.
- Add #887 package 3 shared account-wide enrichment opt-in, separate bearer status
  and conditional Start/Pause/Resume/Cancel controls. Retain committed handoff
  obligations through Running and payload cleanup; retry after shared lease recovery
  and clear only the observed checkpoint. Preserve user/authority/failure holds,
  provider accounting and budget/backoff deadlines. Initial and mid-run exhaustion
  wait for existing Geoapify rolling/Mapbox monthly wakes. Older eligible Locations
  use the same account budget; import and enrichment completion remain separate.
  No mobile source, release or deployment change.
- Add #887 packages 1–2 managed bearer upload ownership, immutable request recovery,
  PostgreSQL reservations, conditional import epochs and Linux local-store cleanup
  using the existing upload layout. Retain completed results, stopped/retryable
  payloads and account-erasure cleanup evidence; shared Web controls respect custody.
  Cleanup preserves a winning Start's Quartz job; same-target active recovery repairs
  a missing projection without advancing the epoch. General owner history indexes
  remain alongside managed active-execution uniqueness.
  Managed mode requires explicit store qualification; no mobile, release or
  deployment change is included.
- Preserve Polygon Area shells and every hole as separate standard boundaries in
  native and Google My Maps Trip KML (#912). Both importers retain exact 2D rings
  and reject malformed boundaries, invalid coordinates or invalid polygon topology
  before persistence, without partial Trip creation/replacement or footprint
  repair. Native v1/v2/v3 readability remains; no schema version or database change.
  Existing saved Areas are unchanged. External Google My Maps service fidelity
  is not qualified by these local round trips.
- Accept explicit origin coordinates and zero on either axis across personal
  Location ingestion and editing (#943). New observations and full Web forms
  require both finite in-range coordinates; partial API edits preserve omitted
  or both-null positions and reject invalid replacements atomically. Preserve
  bound UUID replay/deletion priority, automatic admission and historical/live
  semantics; valid geography does not require an address or establish presence.
- Add #915's explicit `update --replace-release` bridge from genuine managed
  v1.9.22/Caddy 2.11.4 to an exactly authorized corrected Caddy 2.11.7 release.
  The trusted target operator retains replacement/recovery ownership, TLS volumes
  and restart policy authority. Refuse incompatible or unqualified predecessors
  before create-only image/index publication. Release selection, publication and
  installation remediation remain separate; no automatic rollback is promised.
  Qualify initial ACME issuance with DNS/trust installed before proxy execution on
  a fixture network with public ACME egress blocked. Check history text-index eligibility independently
  of PostgreSQL's small-fixture cost choice, retaining result and work assertions.
- Protect #915's remaining workflow-controlled setup, API and bootstrap acquisitions
  with signed-APT CA correction and the existing trust guard. Windows cleanup uses
  validated provisioned Node/Python caches without network fallback; host rustup
  downloads require assessed rustup 1.29.1/1.29.2 and backend/source configuration.
  Retain failed managed-HTTPS setup diagnostics and both native matrix results;
  cancellation does not satisfy the required gate. Record the accepted GitHub platform
  trust boundary. Caddy replacement and release/publication remain separate gates.
- Update Quartz, Quartz.Extensions.DependencyInjection and Quartz.Serialization.Json
  together from 3.19.1 to 3.22.9 (#939), retaining PostgreSQL persistence,
  schedule identities, UTC/interval interpretation, reconciliation and execution
  authority. Upstream fixes address recovery/rescheduling, serial-job completion
  and firing transaction failures; repeated scheduler fire failures now park a
  trigger in `ERROR`. No schema, index or configuration change is required.
  See [Quartz maintenance](docs/development/configuration.md#quartz-3x-maintenance-939).
- Update the coupled production/test Playwright packages from 1.63.0 to 1.64.1
  and their Chrome for Testing/headless-shell payload from 153.0.8010.12
  (revision 1243) to 156.0.8078.4 (revision 1248), including matched FFmpeg
  1011 to 1013 (#939). Reinstall through the matching application/npm CLI and
  rebuild application images; existing browser caches are not interchangeable.
  Preserve capture confinement, sandbox behavior and release gates.
- Separate independent history semantic generation IDs from actual dependency,
  runtime and globalization provenance (#938, delivered with #937). Compatible
  qualified servicing preserves prepared rows, active state, checkpoints and cursors;
  retain exact qualified R1 IDs without cosmetic restamping. Unknown qualification
  rejects affected derivation/reads/preparation atomically and reports a distinct
  diagnostic; rebuilding cannot qualify an unsupported environment. Preserve the
  quiesced upgrade procedure and independent, explicit all-owner rebuilds.
- Service the assessed R1 dependency batch: .NET/ASP.NET/EF 10.0.14 and immutable
  SDK 10.0.403/runtime 10.0.14 Noble bases; sanitizer/timezone/OpenAPI and compatible
  test/report tools; Vite/Vue; copied Bootstrap/icons, validation, clusters,
  sorting and selectors; selected Rust helper crates; Code Guard 0.5.1.
- Retain a PKCS 9.0.22 security constraint where SqlClient still admits vulnerable
  package-local assemblies. Preserve parent-owned ranges elsewhere, existing CA
  acquisition corrections, analyzer policy and release gates. Record exact versions,
  asset provenance, Quill advisory disposition and deferrals in the R1 dependency
  record. R1’s measured timezone and visible-text changes require explicit rebuilding
  of both old history generations; canonical historical evidence is preserved.
- Retain the exact npm Quill 2.0.2 pin and matching lock entry (#937), preserving
  its documented advisory rationale and the unchanged audit checks. Separately
  copied Quill 2.0.3 remains unchanged; #939 tracks its existing exposure and future
  editor disposition.

- Correct #915's demonstrated certificate trust paths: hash-bound pip bootstrap
  before both CI dependency installs, patched immutable build Node, explicit
  signed Rust/.NET build and final-runtime CA packages, patched Node for the
  version-matched Playwright installer, and corrected immutable managed Caddy.
  Check selected Node defaults including extra CAs, correct signed runner CA
  packages before guarded setup downloads on AMD64/ARM64, pin `.nvmrc` to the
  verified Node 24.22.1 so CI cannot accept cached 24.21.0, and check existing
  native Node/host roots. Preserve retained bundle authority
  and the unchanged-proxy update gate. Future application-image/bundle replacement
  needs a separately accepted release and proxy compatibility path; no version or
  database change is selected. See [trust boundaries](docs/development/security.md#build-and-runtime-certificate-trust-915).

- Preserve instruction boundary vertices when budgeting provider routes and remap
  instruction indices to the exact returned geometry, including anchor insertion
  and simplification (#930). Mobile routes and protected Trip Editor proposals
  retain coherent instructions or reject the whole result under existing limits.
  Metrics, attribution, retention rights and provider-credit accounting are
  unchanged. No migration.

- Retain submitted Trip metadata attempts separately from confirmed originals and
  latest edits (#853 F2). Uncertain replies hold Save, Save & Exit, reset and
  navigation even when a newer reversal equals the old baseline. Preserve intent
  through refresh and settings close/reopen; accept only correlated usable replies
  or definitive rejection. Offer explicit Leave without saving without promising
  rollback, automatic retry or cross-reload recovery. Preserve sharing and newer
  draft navigation controls. Match server cover projection for U+0085/U+FEFF while
  preserving exact originals; check immutable submitted scalar values (#934 R1/M1).
  Accept genuine server-normalized Notes (including stripped `sms:` hrefs) using
  correlated scope and typed display/original consistency; enforce explicit empty
  Clear. Exact submitted-Notes equality for nonempty HTML remains unproven by the
  response contract; the client does not duplicate the server sanitizer (#934 R2).
  No backend change or migration.

- Reject the seven unconditional Trip metadata, Region, Area and bearer Segment
  Notes writers that could erase protected edits (#853 reconciliation F1).
  Require the existing client-original-aware contracts; preserve current Web
  authoring, atomic combined saves, authority and antiforgery. See the
  [route dispositions](docs/development/api.md#rejected-unconditional-writers-853-reconciliation-f1).
  Final C1/C2/C5 acceptance remains separate. No migration.

- Require content-bound Place deletion preview/confirmation on both Web and bearer,
  including Places without dependents (#853 BD2-12). Recheck full material target,
  parent/order and route/waypoint/profile/provenance dependencies under lifecycle
  locks; commit deletion, route/order/visit effects and current-safe freshness
  atomically. Preserve drafts and hold uncertain outcomes without replay. Integrate
  #848 Region deletion with current authority and protected move/order writers,
  validate acknowledgement scope, retain newer intent and close participating
  unconditional deletion bypasses (BD2-13). The accepted four Place/Area choices,
  kept-child consent and canonical lifecycle remain intact. See
  [supported deletion contracts and mobile examples](docs/development/trip-place-deletion.md).
  No migration.

- Protect complete normal-Region ordering with paired Web/bearer originals,
  reviewed conditions and final Region/Trip locks (#853 BD2-11). Compare material
  content, membership, stored orders and canonical identity/order; atomically write
  only normal orders and current-safe freshness, preserving children and historical
  canonical order. Guard acknowledgement scope and newer drafts; hold unknown
  outcomes without replay or false Saved. Accept blank-as-null cover display
  projections while preserving exact stored cover originals. Close unconditional
  reorder bypasses.
  See [supported Region order contract](docs/development/trip-region-order.md).
  No migration.

- Protect Place coordinates, same-Trip moves and complete Place ordering with
  paired Web/bearer originals, reviewed preparation and final lifecycle locks
  (#853 BD2-08/09/10). Combined Web edits commit once with atomic route/order
  effects and current-safe Trip freshness. Coordinate-only edits preserve Address;
  changed coordinates clear all five enrichment fields, unchanged coordinates
  retain them. Preserve canonical/sparse-order rules, newer drafts and unknown
  holds; reject participating unconditional Place updates. See
  [supported Place contracts](docs/development/trip-place-structure.md). No migration.
  Reject unproved Web order vectors before writes or membership projection.
  Scalar and structural edits safely project historical non-finite Place
  locations as null while preserving stored geography and applying only
  explicitly authored Address/coordinate enrichment changes.

- Protect Region and Place creation in the new Web and bearer contracts (#853,
  BD2-06/07). Compare client starting-view membership, stored orders and canonical
  fallback evidence; atomically append server-identified children and stamp Trip
  freshness. Concurrent/stale creates reject without partial or ghost fallback
  records. Web retains its fields and address-provider policy; bearer coordinates
  acquire no provider data and never modify Location history. Validate creation
  acknowledgements, retain newer drafts and hold unknown outcomes without replay.
  See [supported requests and outcomes](docs/development/trip-creation.md). No migration.

- Separate current Web Segment route evidence from independently authored Notes
  (#853 package R / C4). Protected disjoint saves now survive either order and
  queued waits; route-only saves preserve untouched nullable Notes, while combined
  saves compare both originals and commit atomically. Proposal generation,
  acceptance and explicit route-clear consent share the route boundary and retain
  their original expiry. Preserve later route/proposal/Notes drafts and unknown
  outcome holds. The strict new request dialect fails closed on older servers;
  old aggregate requests remain conservative and legacy bearer Notes remain
  unconditional pending the separate compatibility policy. No migration.

- Include `HistoryTimeStatus` in the existing UTC history index payload (#918),
  matching the EF model with an atomic maintenance-window replacement migration.
  Capture uncertainty and aggregation can use covered scans; preparation and query
  semantics remain unchanged. See the [upgrade procedure](docs/maintainer/history-preparation.md#utc-index-status-coverage-correction)
  and [bounded qualification](docs/development/history-final-qualification.md#status-coverage-delivery).

### Added
- Preserve the shared Location recovery profile across CSV/GeoJSON, including
  independent addresses, nullable/unknown metadata, original phone clocks and
  exact microsecond instant normalization (#971). Add a transactional one-time
  null-only UUID upgrade; existing keys and all other history remain unchanged.
  Web Create now shares UUID first-winner persistence, retains uncertain attempts
  and visibly unsaved differences, and offers explicit protected Edit. Manual
  history preserves supplied addresses without fabricating phone/live facts.
  Native recovery retains known-empty coordinate origin. Blank Notes receive
  truthful save/replay confirmation; unverifiable error responses retain the
  original attempt and offer account recheck without asserting an account change.


- Raise #918 history/page and overview evaluation ceilings to fifteen seconds at
  maintainer direction, preserving the separate thirty-second detail budget,
  transaction-local SQL timeout, admission and disconnect cancellation. Document
  the bounded 25-year operating-range qualification and retained latency limits;
  the sub-second target and independent-review/maintainer acceptance remain.

- Defer #918 overview UUID retrieval until singleton IDs are known, using one
  owner-scoped SQL statement and the existing covering history index for broad
  aggregation. Preserve nullable identities, every match/count, exact cell edges,
  uncertainty and response snapshots. Record the bounded before/after and
  post-write evidence; sub-second performance and I918-C readiness remain
  unresolved pending independent review and explicit maintainer disposition.
- Qualify #918 I918-C backend map-first composition and complete multilingual
  Notes/address/provenance responses, with reproducible API examples and routed
  synthetic scale evidence. Record the bounded query correction and remaining
  sub-second target misses; backend acceptance, independent review and
  mobile/deployed qualification remain outstanding.
- Add active-owner bearer personal history pages, independently paged unresolved
  inspection, complete owner detail and independent complete geographic overview
  (#918 I918-B). Share exact PostgreSQL time/text/activity/area predicates,
  version-bound protected cursors, honest live coverage and dependent preparation
  gates; preserve no-store, request-time authority and independent detail admission.
  [API contract](docs/development/api.md#personal-history-bearer-reads-918-i918-b);
  I918-C records full-DTO/map-first and named scale/concurrency qualification,
  including the remaining sub-second performance limitations.

- Add internal versioned capture-local facts and accent-insensitive visible history
  text, atomic Location writer maintenance, four initial access paths and resumable
  operator preparation with independent time/text readiness and rebuilds
  ([upgrade procedure](docs/maintainer/history-preparation.md), #918 I918-A).
  I918-B supplies read endpoints; I918-C documents routed evidence and remaining
  performance readiness limits. Mobile/deployed qualification remains separate.

- Add paired protected Place Name/Notes/icon/marker-color PATCH routes for Web
  scalar-only edits and opt-in bearer clients. Compare exact nullable originals
  and original Region under PostgreSQL locks, preserve disjoint edits and newer
  Vue drafts, validate complete acknowledgements and hold unknown outcomes.
  Coordinate Cancel preserves refreshed clean coordinates; malformed Place
  projections or unrelated acknowledgement slices hold before parent adoption.
  Complete Place order maps must match the create target or update source/target
  footprint, with the saved Place only in its target vector, preserving
  authoritative membership after concurrent moves.
  Structural/combined Web edits retain one lifecycle PUT, and both that writer
  and explicit legacy bearer edits remain unprotected for overlapping scalars
  (#853 Slice 7).

- Add paired protected Segment Notes saves for opt-in bearer and current Web
  Notes-only intent, comparing pinned nullable originals under PostgreSQL locks
  with current authority and atomic property-only writes. Retain newer Vue drafts,
  retire discarded replies and hold unknown outcomes or later route intent.
  Complete Notes + route edits retain one aggregate PUT, route-clear consent,
  provider provenance and stale-token rejection. Legacy bearer writes and
  conservative route-versus-Notes conflicts remain debt (#853 Slice 6).

- Add paired conditional Area editing for bearer Notes and current Web
  Name/Notes/Fill/Polygon. Compare pinned originals and Region identity under
  PostgreSQL locks, write only dirty fields, preserve Polygon holes and newer Vue
  drafts, and hold uncertain saves. Legacy full saves and geometry-only PUT remain
  compatible and unprotected for their overlapping fields (#853 Slice 5).

- Add paired conditional Region saves for bearer Name/Notes and the current Web
  Name/Notes/Cover/Center form. Compare pinned original fields after PostgreSQL
  locks, preserve disjoint edits and newer Vue drafts, and reject stale fields
  without partial effects. Keep reserved Unassigned Places and legacy routes;
  older unconditional writers remain unprotected (#853 Slice 4).

- Add protected Trip Name/Notes saves for bearer clients and the current Web
  settings form, comparing original dirty fields under a PostgreSQL row lock.
  Retain conflicts and newer in-flight drafts; complete retained sharing after
  acknowledged publication within the next explicit Save & Exit. Preserve
  independent metadata edits and disable progress atomically when making private.
  Legacy unconditional routes remain compatible and outside this protection;
  other selected entity slices and the legacy policy remain open (#853 Slice 3).

- Retain minimal lifetime owner/UUID deletion intent to prevent stale API replay
  and keyed CSV/GeoJSON imports from recreating deleted Locations. Add terminal
  `location_deleted` HTTP 410, bearer-only bounded key-status discovery, atomic
  `SkippedDeleted` import accounting and deletion-safe provider/presence effects.
  Coverage is prospective; WayfarerApp handling is separately qualified (#838).
  Fence owner coordinate refreshes before admission and after provider HTTP;
  deletion returns owner 404 and superseded edit snapshots return 409.
  Recheck committed provider authority under admission locks after preparation;
  withdrawn selection or consent consumes no new quota and makes no contact.

- Add atomic four-way Region deletion with independent Keep/Delete choices for
  Places and Areas, content-bound preview/confirmation for editor and bearer
  clients, an accessible Vue confirmation dialog and held unknown outcomes.
  Kept children retain IDs, geometry, history and routes; kept Areas remain usable
  and reorderable in protected Unassigned Places (#848; picker UX follows #847).

- Add read-only `GET /api/mobile/me` account proof for active incoming bearer
  tokens, returning only the stable server-scoped `userId` with no-store responses
  and distinct authentication, overload and server-failure outcomes (#844).

- Integrate the contained Rust image helper with the existing image proxy, independent
  cache validation and native Linux AMD64/ARM64 packaging (#858). Preserve static
  formats, ICC/alpha and private metadata stripping; web defaults are 2048/90.
  Admit cache reads before allocation with one size-weighted lease through full
  validation/reap; wait finitely and cancellably for ordinary warm bursts. Bound
  live untrusted cache inputs to 200 MiB and eight validators (one at 200 MiB),
  returning temporary 503 on sustained overload without origin refetch.
  Honor the configured 5–200 MiB input limit
  in both codec modes and legacy-cache validation; retain the 50 MiB output cap.
  Permit the qualified unmodified official WebP Git pin temporarily until a fixed
  crates.io release is available, with an explicit source/checksum/notices update
  and review before adoption. Linux/WSL2 retain complete imaging; native Windows
  builds omit the helper and image-proxy operations return uncached HTTP 501.
  Native Windows production deployment remains unsupported; actual startup smoke
  requires the established safe PostgreSQL 18/PostGIS prerequisite.

- Automatically reuse or create shared Activities for newly accepted location-history
  imports, with PostgreSQL Unicode identity, atomic classification/checkpoints and
  bounded contention recovery. Duplicates and UUID race losers create nothing.
  Retain a durable owner-visible count for invalid Activity values; missing names
  remain optional. Existing upload limits apply without a creation quota (#863).

- Add plan-authorized Compose uninstall with an optional fresh verified final backup, retained-state diagnosis/reactivation, and explicit purge with safe owned-volume/root cleanup, terminal replay and fresh setup. Preserve external backups, shared images and retained releases; continuously qualify the joined setup/backup/update/restore/removal/reinstall lifecycle (#784).
- Add a separate read-only AMD64 public v1.9.22 operator qualification workflow for standalone exact/latest acquisition without activation, one existing setup-resume fault, dispatched status/restart/doctor and bounded Wayfarer/DB logs with continuity, and backup discovery/disable/refusal/reconfiguration with released captures. Runtime public acceptance remains a separate post-merge run (#764).

### Fixed

- Prevent automatic departure before a corrected Visit arrival. Visits with
  an earlier last observation now close at arrival, so you can still edit
  Notes. Saving a blank departure after closure reopens the Visit (#1105).
- Keep Web Visit edits when another Visit to the same Place already uses
  the selected UTC arrival date. Choose a different date and save again (#1102).
- Identify listener construction and bind failures during setup. Report the
  failed update step and whether initial authorization reached durable storage.
  Preserve the original failure when recovery evidence is unavailable (#1089).
- Load Leaflet styling when opening Trip composition directly, keeping map tiles
  and controls inside their map instead of covering the comparison drawer (#911).
  Repair managed headed-browser socket paths, diagnostic retention and safe
  shutdown of proven writers around detached browser helpers.

- Correct #789 combined findings C1–C4: preserve Region covers in personal native
  v4 and bind them into import review originals; assess explicit simultaneous
  presence moments and half-open interval boundaries; show current check-snapshot
  source evidence and bind relevance reconfirmation to it; add a structured
  check-only Arrive by deadline distinct from saved intended arrival. Keep default
  v3 behavior, private setup boundaries and selective invalidation unchanged.

- Preserve native Regions named “Segments”, including empty annotated Regions,
  independently of the transport Segment container in personal and legacy imports
  (#789, PR #955 F1). Add confirmed local abandonment of an uncertain Web import
  without replay, cancellation or an inferred server outcome; a separate import
  requires a new file selection and warns of possible duplicate copies (F2).

- Remove exact Linux CLR diagnostic FIFO/socket residue from managed browser roots
  after retained child shutdown, preserving ownership, birth-token, path and link
  checks and refusal of live or unrelated resources (#937).

- Reduce #918 overview planning/JIT and coordinate work with streaming numeric
  projections before exact shared-edge comparisons; check all-owner collection
  readiness without unused operator totals. Comparable routed qualification has
  zero failures in 158 requests, including twenty concurrent reads, while retaining
  the five-second deadline and full contracts. A subsequent reversible integer
  cell key removes the representative large broad overview's temporary-sort spill,
  with modest latency improvement. Sub-second misses and filtered spills remain;
  concurrency improvement from the cell key is unproven. See the history runbook.

- Retain unresolved Trip Settings sharing attempts and the latest choice even
  when a newer disable matches the old baseline. Preserve navigation protection,
  hold refresh/reset/reopen and further saves after an unconfirmed reply, and
  prevent false Saved/exit or blind replay. Explain the hold and offer an explicit
  Leave without saving warning; abandonment does not undo the earlier request.
  A delayed successful save still permits the next explicit corrective save.
  Discarded settings sessions cannot exit over newer drafts when a reply arrives;
  current save exits recheck all unsaved editor drafts through shared navigation
  protection (#853 C3; pending review and maintainer acceptance).

- Check current account activity and session stamps on every website-cookie
  request across protected MVC, Razor and API routes. Deactivation requires fresh
  website login even after reactivation; existing API tokens recover under their
  existing rules. Preserve cookie priority, antiforgery, sign-out deletion headers,
  editor drafts and anonymous sharing; show clear session-ended feedback on both
  sharing controls. Already admitted requests may finish (#907).

- Validate complete Segment save acknowledgements before changing draft, proposal
  or parent state, including confirmed route-clear saves and creation. Reject
  duplicate Segment order IDs before adoption. Incomplete HTTP 200 replies retain
  authored Notes, route intent and the original token in an unknown-outcome hold
  without marking Saved or replaying (#853 Slice 6).

- Keep late Area save feedback and cleanup scoped to the originating editing
  session after explicit discard. Reject conditional Area Names above 200 trimmed
  characters as correctable field validation before any writes (#853 Slice 5).

- Preserve current locked Place fields omitted from legacy bearer PUT, including
  concurrent Web Region/coordinate/Address/marker edits and their route/order
  effects. Explicit fields remain unconditional pending later #853 slices (Slice 2).

- Stamp only Trip `UpdatedAt` on child saves, preserving concurrent Web root
  metadata and intentional root edits in the same atomic save (#853, Slice 1).

- Read complete Trip detail and private bearer authority from one bounded read-only
  PostgreSQL snapshot. Concurrent Web edits cannot mix root/child state or expose
  new private content through old public visibility. Fail the whole read when
  required content cannot be projected; preserve existing JSON, sparse/legacy
  graph forms and independently nullable Trip center values (#852).

- Keep stale, delayed, unknown-evidence and map-selected check-ins as owner history
  without false live presence or arrival-time visits. Preserve UUID winners and
  event/receipt clocks; add portable nullable fix evidence, shared observation-order
  current selection, privacy-preserving Group projections and UTC live expiry.
  Legacy check-ins without evidence become historical-only; activation requires
  coordination with successor WayfarerApp readiness (#855).


- Correct Web Timeline statistics/navigation semantic calendar errors while
  retaining cookie authority, optional MVC binding fallbacks, distinct statistics
  DTOs and safe server errors. Accept maximum day/month history and availability
  selections without overflowing successor calculations; preserve inclusive UTC
  bounds, PostgreSQL infinity mapping and existing extreme-zone projection limits
  (#849).

- Allow valid saved Unassigned Places in Segment From/To and intermediate Place
  pickers, retaining saved route identities and truthful unavailable-reference
  labels without changing protected Region permissions (#847).

- Enforce one exact `Unassigned Places` Region per Trip with a transactional,
  stop-on-conflict migration. Recover one verified concurrent bearer Place
  collision using fresh ownership checks, reject duplicate import/clone aggregates,
  and commit Web Trip bootstrap atomically without error-audit resurrection.
  Historical conflicts require backup, maintenance and separately approved
  reconciliation; no automatic data repair is performed (#842).

- Preserve pending sibling Place edits after failed lifecycle operations on partially
  tracked graphs. Detach lifecycle-loaded entries before restoring caller-owned
  instances so relationship fixup cannot discard pending work on a later save.
  Restore original concurrency tokens alongside current values and entity states
  so post-SQL rollback retries retain pending Segment edits without false conflicts
  or rejected Trip timestamp changes; genuine competing writes still conflict (#839).

- Make Admin account edits atomic across fields, complete role replacement,
  security-stamp invalidation and success auditing. Require an explicit supported
  role, retain required protected-form values and prompt for ambiguous membership.
  Preserve default-admin/username restrictions and Manager token row-lock
  compatibility; no database migration is required (#824).

- Restrict every Manager account and named-token action to persisted User-only
  targets, excluding privileged, multi-role, roleless and unknown-role accounts.
  Validate Manager edits before field changes and retain existing User membership
  to prevent partial persistence on rejected roles. Preserve protected/inactive
  User workflows and required protected-edit form values. Serialize Manager token
  authorization and mutation against concurrent Identity promotion by holding the
  PostgreSQL account-row lock through commit (#823). Admin role-edit atomicity
  remains separate in #824; no database migration is required.

- Preserve each Segment's accepted distance, duration and route provenance through
  native Trip export/import and public copying, fixing valid saved estimates
  rejected as noncanonical distance or fractional duration (#886). Native KML v3
  retains double precision and PostgreSQL interval ticks; established v1/v2
  readers remain supported. Keep Manual intent across provider generation, retain
  provider estimates during metadata/planning-speed edits, and replace stale
  measurements/provenance atomically when routes or anchors change. Keep missing
  durations distinct from zero and show total hours in viewer/Google labels.
  No historical
  data normalization or database migration is required.

- Write Google My Maps KML Point and LineString coordinates with invariant,
  round-trip-safe precision in decimal-comma locales. Report Trip KML serialization
  failures through the existing server-error handler instead of returning a false
  missing-Trip 404; preserve access checks and valid download names (#886).

- Retire ImageSharp from all active projects, including tests. Preserve the original
  image inputs as hashed golden fixtures and independently verify Rust helper output
  pixels, dimensions, frames, orientation and ICC/EXIF/XMP with test-only Magick.NET
  (#878).

- Proxy external Rich Notes images before Trip/Place/Location display and Location
  editor insertion while saving canonical URLs. Keep readable-modal map snapshots
  local and preserve decoded image query strings in PDF guides. Neutralize
  scheme-relative image sources, including nested proxy targets, before browser
  insertion (#874).

- Commit UUID-keyed API check-in and automatic Location winners before optional
  provider admission/contact, avoiding charges for losing or failed initial inserts.
  Save successful immediate addresses before response/publication under owner,
  coordinate, retained-address and provider-generation guards. Replays never
  recontact; interruption after commit may leave a valid addressless Location for
  existing opt-in missing-address enrichment. Keyless ordering is unchanged (#822).

- Fail native CSV and Wayfarer GeoJSON history files before new writes for
  malformed supplied UUIDs or a second all-zero UUID, including filtered records.
  Preserve keyless legacy history, normal keyed replay and singleton-zero historic
  transfers/replays with owner edits. Failure retains saved progress; upload a
  corrected copy as a new import. A sole zero in a later file can still match an
  existing zero; distinct new captures need distinct nonzero UUIDs (#820).

- Preserve numeric-offset capture instants in API check-in and log-location,
  alongside unchanged UTC `Z` and legacy coordinate-local no-offset interpretation.
  Keep coordinate timezone metadata and server receipt time; literal input offset
  text is not retained by MVC DateTime binding (#819).

- Count a newly persisted keyed automatic capture toward visit detection only
  after its Location insert succeeds. Failed writes, losing keyed conflicts and
  persisted replays add no visit hit. Preserve genuine filtered-ping observations,
  accuracy rejection, keyless behavior and manual check-in semantics (#818).

- Skip non-finite and out-of-range WGS84 points in CSV, Wayfarer GeoJSON, GPX,
  KML and Google Timeline location-history imports before geography storage can
  alter their coordinates. Preserve valid extrema, `(0,0)`, metadata, UUIDs and
  compatible yielded-record progress and replay behavior. Fail incompatible saved
  checkpoints before replacing totals or replaying ordinals; require a new import
  while preserving existing history and owner edits (#817).

- Return the persisted same-account UUID winner's numeric ID when an automatic
  location upload reaches a filter after a concurrent import commits. Genuine
  unpersisted skips and keyless responses retain skipped/null semantics; existing
  locations are never overwritten (#815).

- Preserve current catalog Activity names and independent LocationType text through
  native CSV, Wayfarer GeoJSON, GPX and KML history export/import, including fresh
  authenticated exports, destination Activity IDs and significant XML whitespace.
  Use a reversible UTF-8/Base64 field only for XML-incompatible LocationType text
  in GPX/KML; reject malformed or conflicting fallback fields on native import.
  Retain optional-field, UUID, metadata and owner-isolation compatibility (#814).

- Enforce PostgreSQL Unicode Activity name identity and atomically reconcile equivalent
  legacy duplicates while preserving descriptions, cross-owner Location metadata and
  permanent numeric redirects. Existing API/MVC writers accept consolidated IDs;
  catalog reads require an active cookie or existing opaque Bearer token. Admin
  conflicts and referenced deletion return useful feedback. Schema and compatible
  code require one quiesced deployment with a verified backup; Down is lossy (#862).

- Preserve actual UTC event instants for explicit-offset `LocalTimestamp` values
  in Wayfarer GeoJSON imports. Keep Z-valued inputs, legacy no-offset wall-clock
  interpretation and missing/invalid fallback behavior compatible (#813).

- Fence location-import job identities, payloads, workers and compatibility
  execution to the exact durable generation. Reject missing, invalid or conflicting
  authority and preserve explicit epoch zero. Repair owned Quartz trigger links
  without changing unrelated jobs, verify the persisted projection and retain
  pending retry intent on failure. Preserve committed progress and qualify 51-row
  recovery after controlled batch interruption (#811).

- Share unpaged Group history selection in the existing timeline service while
  preserving Web subject ordering and envelopes, Mobile normalization and paging,
  sampling-before-bbox counts and existing privacy. Both latest readers remain
  unchanged (#827).

- Reuse the canonical Place projection in legacy bearer create/update responses.
  Successful metadata-only updates of historically stored non-finite Points now
  return `location: null` (no usable response position); persisted geometry is
  retained, not deleted or corrected. Finite and absent positions remain compatible (#828).

- Clarify existing API contracts for sampled Group history and bearer continuation,
  Trip freshness/public reads, cookie versus bearer SSE and caller statistics.
  Correct effective settings and routed Region validation test evidence without
  changing API behavior or JSON shapes (#829).

- Save legacy bearer Place creation, any needed Unassigned Places Region and the
  Trip timestamp atomically. Propagate request cancellation and preserve sequential
  fallback reuse, ordering and responses; concurrent fallback uniqueness remains
  outside this correction (#832).

- Reject non-finite coordinates in legacy bearer Place and Region create/update
  actions before geometry or mutations. Validate fallback Place coordinates before
  creating Unassigned Places, while preserving paired/optional coordinates,
  inclusive WGS84 bounds and existing error/success responses (#833).

- Protect the reserved Unassigned Places Region's stored name and display order in
  the legacy bearer API. Reject mixed prohibited updates before tracked mutations,
  validate center input before applying fields, and preserve metadata partial
  updates, identical-field no-ops and deletion protection (#830).

- Enforce Family/Friends/Organization location audiences and Organization sharing
  controls across Web, Mobile and SSE. Require active Group membership for
  management, reject archived Groups, and rejoin former Owners/Managers as Members
  on ordinary invitations. Refresh Web maps after Group-type changes and removals
  through the Manager form (#778).
- Restrict Group invitations to registered recipient User IDs, reject active-member
  invitations, and atomically revoke pending invitations when a member leaves or is
  removed. Reject stale invitations independently of cleanup and retain ordinary
  Member roles on fresh rejoining. Retire legacy email invitations and drop their
  obsolete database column; unresolved pending history is revoked. Historical
  invitation email values are intentionally discarded and cannot be recovered by
  rolling back the schema (#778).

- Keep Trip Editor route handles reachable when map-work controls resize the map,
  and keep phone route controls in one scrollable column above the peek drawer.
  Refresh Leaflet's container size without capturing a trip-view edit, and wrap
  long waypoint Place names within the aggregate editor (#799).

- Complete PowerShell-free development, coverage, CI and native Chromium
  provisioning. Use guarded Python coverage/metadata tooling and the release's
  Playwright .NET installation API, preserving GUID cleanup, previous-report
  retention and Linux/Windows filesystem safety (#796 PR B).

- Replace repository-owned browser PowerShell orchestration with one guarded Python
  supervisor for shared-layout and waypoint. Isolate mutation credentials/storage,
  verify fixture cleanup, and use stable native process ownership to fix Linux
  teardown while preserving foreign processes and linked roots (#794, #796 PR A).

- Restore secure self-service User app connections and published WayfarerMobile
  pairing, with GPSLogger/custom JSON setup guidance. Connection tokens remain
  one-time and hash-only (#792).

- Refresh frontend npm dependencies to current stable releases, resolving the Vue
  server-renderer and transitive source-map-js security advisories while retaining
  Quill 2.0.2 (#786).
- Give the shared external HTTPS qualification proxy its own project-scoped fixture label and cleanup selector, keeping it outside product Compose update ownership while preserving existing product/helper cleanup and HTTPS behavior (#748).



## [1.9.24] - 2026-11-30

### Changed
- TODO: Add release notes before publishing.

## [1.9.23] - 2026-11-29

### Changed
- TODO: Add release notes before publishing.

## [1.9.22] - 2026-10-04

### Added

- Extend full AMD64 Compose qualification with real automatic ACME issuance against
  a local test authority, retained Caddy account/certificate/volume state after
  replacement, bounded renewal, and two managed bearer check-ins joined to a mounted
  public Timeline embed, Wayfarer tiles and live SSE delivery/reconnect. Document this
  evidence separately from successful v1.9.21 public setup and #748's pending
  later-stable continuous lifecycle acceptance (#749).
- Add a read-only AMD64 post-publication lifecycle qualifier and sanitized evidence
  ledger for public v1.9.21 setup, a later stable update, the same pre-update archive's
  clean restore, and headless account recovery. Final public acceptance remains pending
  the first genuinely published later supported stable (#748).

### Fixed

- Derive newly configured backup capture status and worker identity from retained release authority. Add an explicit, public-byte-pinned v1.9.21 metadata repair for the known `candidate` status on stable current capture, committing a coherent backup generation while preserving policy, destination, existing archives, secrets, durable data and immutable release bytes. Other contradictions and unresolved operations refuse; ordinary retained-operator and update corroboration checks remain exact (#758).
- Enforce one application-owned Identity password policy for Production web mutations, protected administrator bootstrap/reset and the deprecated reset command: at least 15 characters with uppercase, lowercase, a digit and a non-alphanumeric character. Rejected bootstrap creates no user or Admin membership; rejected reset preserves the existing credential, including Admin/Manager password changes. Keep `wayfarerctl` as secret-safe transport, the 1024-character maintenance ceiling, Development seeding and historical `Admin1!` refusal (#747).
- Make interrupted pre-writer `restore --abort` replay-safe under the same protected receipt: consume only exact protected canonical old-pointer residue, require the live pointer to match receipted old/new bytes, and retain foreign or unsafe evidence. Generated-storage commits and the irreversible writer cutoff remain unchanged (#746).
- Select ordinary `wayfarerctl` deployment and retained operator authority under the existing host lifecycle lock, so a completed restore cannot roll back storage selection through stale backup policy and an old operator cannot mutate a newly selected release. Retry refused ordinary commands through stable dispatch; receipt-owned restore/update recovery preserves its original owner (#745).
- Establish v1.9.21 as the first supported Compose lifecycle/update baseline. Future stable publication requires a deployable compatible predecessor >=v1.9.21 for later targets and fails closed when none exists; future operators refuse exact public acquisition below that floor while preserving `latest`. Keep immutable v1.9.20/v1.9.21 artifacts, operator/recovery protocols and #604's explicit native v1.9.19 migration unchanged. Final #748 qualification must exercise v1.9.21 → a later supported stable with actual released operators and bundles (#744).

## [1.9.21] - 2026-10-02

### Changed

- Specify persisted Compose lifecycle authority, installation schema evolution and companion validation, setup retry/resume/completion boundaries, backup pointer commits and restore/update generation ownership. Reconcile install/operator documentation and track bounded recovery defects separately (#733–#737).

### Fixed

- Reconcile only exact stale terminal restore/update exclusion markers through `backup configure --recover`, preserving completion/ownership joins, accepted/aborted history and unresolved/foreign refusal (#736).
- Accept only the exact generated delegated capture reservation during update resume/pre-migration abort, verify its owned worker token and retain unsafe, foreign or uncertain state (#735).
- Atomically hand verified setup publication to private reclamation so interrupted duplicate cleanup resumes original canonical inputs. Flush setup checkpoint and completion directory entries before dependent mutation or success, preserving failures and uncertain state (#734, #737).
- Make public `wayfarerctl setup` show plain-language stages and safe failure guidance. Retry only temporary release discovery/download and exact container pulls within a bounded budget; distinguish plain setup recovery before installation from protected `setup --resume` afterward. Public acceptance retains sanitized operator errors and both architecture outcomes (#730).
- Prepare complete protected setup inputs before publishing installation files, so interrupted publication resumes with the original credentials and receipt. Unreceipted or changed protected state receives explicit reconciliation guidance instead of a failing resume loop (#730).

### Upgrade notes

- This is release-source preparation for #730 Phase II. Publication and corrected public bootstrap/setup acceptance on AMD64 and ARM64 remain pending; #730, #713, #715 and #718 remain open until that genuine stable evidence passes.
- No database migration, dependency or accepted PostgreSQL 18.6/PostGIS 3.6.4 authority change is introduced since v1.9.20. Source preparation does not qualify a stable-to-stable public update or deploy an existing installation.

## [1.9.20] - 2026-10-01

### Changed

- Add Linux AMD64 and ARM64 Docker Engine/Compose support with a non-root Noble application image, private database networking, pinned Caddy 2.11.4, managed HTTPS or external loopback ingress, and protected fresh `wayfarerctl` setup. Interrupted setup resumes verified work; contextual help, lifecycle/status/doctor/logs and delegated account recovery share the retained installation authority (#640, #642, #644, #648, #713, #715).
- Prepare immutable native application images and a shared release index, platform-qualified deployment archives, and lean bootstrap archives containing the canonical bundle's exact operator bytes. Native ARM64 application/DB/operator/recovery qualification shares the lifecycle contract, uses Playwright 1.63 Chrome-for-Testing, and corrects AArch64 filesystem flags. Public v1.9.20 publication and installation acceptance remain pending (#642, #713, #715).
- Adopt PostgreSQL 18.6 (`18.6-1.pgdg12+2`) with PGDG PostGIS 3.6.4 as the fresh Compose baseline, using the official `/var/lib/postgresql` parent volume. Stable assembly validates the reviewed two-platform index/native/config evidence in `tools/release/database-release.json` before application publication and records the selected immutable native DB digest; candidate assembly retains explicit locally built DB selection. Native/development database requirements remain unchanged (#718, #720).
- Add bounded anonymous acquisition for latest/exact stable setup and update planning, with exact project/release identity, GitHub asset digest checks, fixed archive inventory and immutable `release.json` v1 import. Metadata-only adoption and retained operator dispatch preserve existing installation policy; local/offline bundles and exact-image verification use the same authority. Acquisition does not activate a release or replace the bootstrap executable (#699, #713).
- Add opt-in schema-2 Compose recovery sets through `backup`, `backups` and `verify-backup`, capturing PostgreSQL with the complete Data Protection ring, Uploads and imports through one self-contained worker in the selected DB image. Deliberate quiescence, shared recovery exclusion and a socket-free scheduler protect the paired boundary. Listing/verification require no network or source tree; worker/host locks, bounded crash-residue reclamation and exact scheduled-slot retention preserve published outcomes (#533).
- Add exact-target managed restore with frozen plans, isolated durable generations, protected intent, held emergency archives and local-artifact clean-root recovery. Preserve policy, secrets and old volumes; keep completion unresolved until restart policies and evidence are durable, preflight capacity, reclaim superseded verification staging and reconcile uncommitted holds. Release-owned Quartz compatibility and source schema 3 distinguish compatible releases from snapshot drift while retaining bounded schema-2/historical recovery without table reordering (#695, #697, #699, #701).
- Add explicit managed forward update with canonical source/target plans, durable migration cutoffs, writer/ingress fencing, fresh held verified quiesced recovery, same-generation activation and private postflight. Retain old releases/images and durably join failed-update recovery to managed restore; recheck exclusive state ownership before transfer. Exact source fingerprints and ordered migration prefixes authorize execution, with no old-image rollback, reference seeding or PostgreSQL major upgrade (#704, #710).
- Move new imports beneath DataRoot and tiles, proxied images and generated thumbnails beneath CacheRoot using portable logical references. Preserve same-host legacy reads, provider-scoped tile metadata, atomic thumbnail replacement/public URLs and authoritative serving, GUID orphan cleanup, image refresh/commit boundaries and DB-first LRU retirement; correct nested tile purge/eviction/statistics. Admin Settings reports both import storage roots; Serilog, Admin and cleanup share LogRoot. Native deployment prepares these roots without bulk-moving old rows or files (#615, #617, #623, #625).
- Activate the stable Data Protection application identity `Wayfarer` and stable-only provider credentials, with atomic dual protection and transactional source preparation available offline. Preserve the complete resolved ring and installed explicit native overrides; startup never guesses a legacy identity, moves keys or falls back to legacy ciphertext (#627, #629).
- Separate Production startup from explicit database migration, seeding and secure administrator maintenance. Add protected stdin/password-file input, explicit trusted-proxy configuration and bounded sanitized liveness/readiness checks; web startup validates preparation before starting jobs. Require preinstalled release-matched Chromium and OS libraries, removing runtime browser installation and ChromeCache configuration while retaining bounded native Uploads/TileCache/ImageCache compatibility (#640, #631).

### Fixed

- Remove shared MVC helpers from action discovery and require Admin authorization for ActivityType maintenance. Fail closed on missing/closed registration policy before account work and bound selected Identity credential/recovery/token attempts per effective client with 429 retry guidance, preserving admitted flows, lockout and bearer APIs (#652, #653).
- Reject inactive bearer accounts consistently with compatible 401 responses. Bound token lookup at 32 global/16 per effective IP and location ingestion at 64 global/8 per user, replacing CheckIn time quotas while preserving persisted replay priority and Mobile's 300/hour queue recovery. Effective client identity comes only from the configured forwarded-header trust boundary (#658).
- Protect cookie-only mutations, including cookie-first Location PUT, with antiforgery tokens for JSON, bodyless and multipart browser requests and SSE-rebuilt Admin Jobs forms. Remove the unconstrained clone alias. Personal-provider settings GET is read-only; authenticated antiforgery-protected POST owns legacy Mapbox migration, credential-free pending/recovery status, serialized assessments and verified-readback retirement without overriding eligibility. Bearer/Mobile and Identity contracts remain compatible (#659, #679).
- Canonicalize rich notes at writer and historical publication/export boundaries through one AngleSharp policy. Reject obfuscated full-value link schemes, use DOM-safe linkification and encode note previews/Group descriptions while preserving formatting, images and null behavior. Previously downloaded device-only HTML is outside this server remediation (#655).
- Harden anonymous image proxying with byte-validated single-frame JPEG/PNG/GIF/WebP, safe legacy-cache reads and versioned ETags. Direct origin connections avoid ambient proxies; shared work has independent 100-second deadlines and immediate four-worker admission with 503 when busy. Existing public/Mobile URLs and cache/resource limits remain compatible; no bulk purge occurs (#654).
- Restrict generic SSE to server-owned public/live `location-update` channels, rejecting private aliases and legacy types before subscription work. Bound admission, sends, backlog and broadcast lifetime, safely retire empty channels and join heartbeat/send cleanup. Persisted PostgreSQL eligibility leases enforce group revocation and Timeline privacy; remove redundant Caddy negative flushing while preserving routes, payloads and heartbeat cadences. Mobile remote-disconnect compatibility is tracked separately under #674 (#656, #657).
- Bound PDF/map/thumbnail Chromium work to two nonqueued workflows, one browser per PDF, 64 maps and a five-minute deadline. Enforce one trusted first-party origin, redirect-safe loopback transport, application-cookie-only private capture and active cancellation. Support only 320x180/800x450 thumbnails while preserving cache publication and authorization; native ARM64 sandbox qualification remains #681 (#660).
- Apply application-owned framing, nosniff and referrer headers: ordinary responses permit same-origin framing, while successful public Trip/Timeline embeds permit external parents. Native Nginx and managed Caddy pass the route policy through without blanket framing overrides (#661).
- Enforce Admin upload limits before multipart buffering for Location history and Trip KML while preserving the fixed 100 MiB ceiling. `-1` disables the dynamic limit, `0` uses the default, and 1..100 MiB selects a limit; normalize larger historical values and derive Trip's section cap from its XML budget. Native Nginx guidance and managed Caddy preserve application ownership (#662).
- Sanitize API/MVC/Timeline/SSE errors and private image/location/visit/import/tag diagnostics while retaining business messages, statuses and existing request-ID correlation. Suppress image-origin HTTP factory logs (#663).
- Resolve IANA and Windows timezone identifiers on Linux and Windows, including India's half-hour offset (#608).

### Development

- Adopt Ubuntu 24.04/Linux/WSL and Node 24 LTS as the development/frontend baseline, with portable import-recovery/provider-address tests (#608).
- Consolidate container/release architecture, release discovery/sequencing, specialized publication/operator authorities and historical provenance. Repair developer navigation and keep shipped bundle instructions independent of transitional issue status (#638, #721).
- Bound test-artifact retention through automatic owner cleanup, one current coverage report, shared browser caches and guarded cross-platform stale-residue maintenance. Remove obsolete checkout upload/image-cache scaffolding and clarify that retained native legacy trees remain writable until explicit migration (#609, #621, #634).
- Keep required PR checks visible while selecting qualification by the changed contract's owner, retaining image/lifecycle/architecture evidence for relevant changes and reproducible disposable migration-boundary/update evidence. Support one optional leading Unreleased changelog section in the release helper without rewriting its notes or prior releases (#705, #710, #725, #727).

### Upgrade notes

- This is source preparation for the first public Compose stable; publication and fresh public installation acceptance on both platforms remain pending. v1.9.19 and earlier provide source archives only and are not Compose update sources. The first stable is a fresh-install baseline, not stable-to-stable upgrade evidence. No public PG17 Compose baseline or PG17→PG18 upgrade path exists; native-to-Compose migration remains separate work under #604.
- Native/manual upgrades from v1.9.19 must apply the additive `20260924220353_StablePersonalCredentialCompanion` migration and prepare credentials before F2 startup. Stop/quiesce at the original readable content root/identity, preserve a paired PostgreSQL/complete-ring backup, run `data-protection prepare-stable-identity` if needed, and require activation-ready `data-protection status`. Follow [F1-to-F2 activation](docs/self-hosting/native-manual.md#prepare-legacy-protected-credentials-before-stable-identity-activation); preserve explicit ring overrides and ownership/permissions.
- The identity transition invalidates legacy sessions, antiforgery forms, Identity links and short-lived operation tokens; sign in again, reload forms and reissue links/tokens. Hashed Mobile/API bearer tokens remain valid. Credential mutation or verified legacy Mapbox retirement cuts off credential downgrade: recover with the paired pre-F2 set or re-enter credentials rather than deploying an old binary.
- Before native Production restart, explicitly migrate, seed and secure administrator credentials, configure the trusted loopback proxy peer, and provision external storage plus release-matched Chromium/libraries. Existing native helpers do not replace this [maintenance sequence](docs/maintainer/application-container.md#explicit-maintenance). No automatic native-file conversion, PostgreSQL major upgrade, cross-architecture migration or bootstrap self-update is introduced.

## [1.9.19] - 2026-09-22

### Fixed
- Hidden Area Create and Edit save longitude/latitude drawings with SRID 4326 and reject explicitly conflicting coordinate systems. A data migration repairs legacy SRID-0 polygons, correcting public Timeline points and statistics failures exposed by v1.9.18 (#601, PR #602).

### Upgrade notes
- Deploy the corrected application together with migration `20260922182107_RepairHiddenAreaSrid`; stop the old application, apply pending migrations, then start the corrected application. Application-only deployment leaves legacy queries broken; migration-only deployment allows old writers to recreate the defect. See [Updating Wayfarer](docs/self-hosting/native-manual.md#updating-a-native-installation).
- The repair uses `ST_SetSRID` only for SRID-0 Hidden Areas: coordinates are not transformed and existing SRID-4326 polygons remain unchanged. Unexpected nonzero SRIDs abort the migration before any repair, with an inspection hint; verify their source coordinate system and correct them before retrying. Empty tables require no repair.
- Downgrading the migration retains corrected metadata because repaired, originally correct, and subsequently created polygons cannot be distinguished safely. Do not reset all polygons to SRID 0, delete Hidden Areas, or disable privacy as an upgrade workaround.

## [1.9.18] - 2026-09-22

### Fixed
- Public Timeline and embed statistics honor delay and Hidden Areas through the same backend eligibility source as public points. Privacy filtering precedes sampling and latest-location selection; empty public history returns zero counts and empty dates (#601).

### Upgrade notes
- No database migration, API shape, dependency, or Mobile changes since v1.9.17. Private owner statistics remain unchanged.
- Follow the existing [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation), then reload open pages. Older upgrades must still apply pending migrations; preserve PostgreSQL and its matching Data Protection key ring.

## [1.9.17] - 2026-09-17

### Fixed
- Public Trip and Timeline embeds show a pointer cursor when hovering over **Open full view**.

### Upgrade notes
- No database migration, API, dependency, or Mobile changes since v1.9.16.
- Follow the existing [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation), then reload open pages. Older upgrades must still apply pending migrations; preserve PostgreSQL and its matching Data Protection key ring.

## [1.9.16] - 2026-09-15

### Fixed
- Trip thumbnail capture omits the shared **Open full view** escape before screenshotting, retaining screen-media framing, map controls, and attribution (#596).

### Added
- Public Trip and Timeline embeds share cooperative map gestures and a keyboard/single-pointer **Open full view** escape. Ordinary wheel/single-touch input scrolls the containing page; modifier-wheel, two-touch gestures, and explicit controls manipulate the map (#596).
- Trip sharing and Timeline Settings offer distinct **Copy embed URL** and **Copy embed HTML** actions, using the public HTTPS browser origin, escaped accessible iframe markup, and explicit clipboard feedback (#596).

### Upgrade notes
- No database migration, API, dependency, or Mobile changes since v1.9.15. Older upgrades must still apply pending migrations; preserve PostgreSQL and its matching Data Protection key ring.
- Follow the existing [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation), then reload open Wayfarer pages. Existing embed URLs remain valid; URL and HTML copying requires the public HTTPS address.

## [1.9.15] - 2026-09-14

### Fixed
- Direct pan/zoom captures the Trip default-view draft in Trip Settings; the existing metadata Save persists it. Toolbar commands and map-work remain transient, and Reset discards the draft while retaining the live viewport (#592, PR #593).
- Viewport URL synchronization supports partial overrides and preserves unrelated query parameters, hash, and history state. Newer captures survive unrelated refreshes and delayed saves, including a capture matching manually entered draft values (#592, PR #593).
- Deployment provisions `/var/log/wayfarer` for the configured `APP_USER` with mode `0750` before service startup, covering fresh installs and subsequent deployments (#590, PR #591).

### Upgrade notes
- No database migration, backend API, dependency, or Mobile changes since v1.9.14. Older upgrades must still apply pending migrations; preserve PostgreSQL and its matching Data Protection key ring.
- Reload open Trip Editor pages after deployment. Follow the existing [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation) using this tagged source.

## [1.9.14] - 2026-09-07

### Fixed
- Saving a Segment, including an external provider route, clears its unsaved-changes navigation warning while preserving warnings for other unsaved editor drafts.
- Back to Trips and Save & Exit use a single custom confirmation when discarding unsaved drafts, without a second browser prompt. Reloading or closing the page still warns about unsaved changes.

### Upgrade notes
- No database migration, API, or Mobile changes since v1.9.13. Older upgrades must still apply pending migrations; preserve PostgreSQL and its matching Data Protection key ring.
- Reload open Trip Editor pages after deployment. Follow the [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation) using this tagged source.

## [1.9.13] - 2026-09-06

### Fixed
- External route generation and proposal Save preserve inactive/custom Segment choices and nullable planning identity independently of the selected provider directions mode. Generate requests a preview without a replacement confirmation (#583 correction).
- Pending external routes now appear as a magenta dashed map preview with white casing above ordinary routes, temporarily dimming only the complete current Segment line, with labelled distance and travel-time estimates rounded only for display to at most two decimals. The current line retains 80% opacity and flat preview dash ends reveal overlapping geometry. Discard clears only the proposal; Save retains the validated #584 flow and Manual-duration override (#583).
- Segment Save now validates and atomically persists a pending external-route proposal with other Segment edits. Generate/preview leaves the draft unchanged, Discard preserves edits, and the separate Accept action/endpoint is removed. Validated estimates and provenance survive unchanged follow-up saves (#584).

### Upgrade notes
- No database migration was added since v1.9.12. Upgrades from older versions must still apply their pending migrations. Preserve PostgreSQL and its matching Data Protection key ring.
- Route proposals now persist only through Save Segment; the separate acceptance endpoint is removed. Reload an already-open Trip Editor after upgrading. Segment planning labels remain independent of the explicitly selected provider directions mode.
- Follow the [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation) using this tagged source.

## [1.9.12] - 2026-09-06

### Fixed
- Suppressed Segment chevrons whose sampled direction contradicts local route traversal at tight returns across zoom levels, with matching Editor and Viewer behavior (#580).
- Thickened Segment chevron strokes to 3 px inactive / 4 px selected in the Trip Editor and Viewer, including print, while preserving geometry and placement (follow-up to #577).

### Upgrade notes
- No database migration was added since v1.9.11; migration files and the model snapshot are unchanged. The latest migration remains `20260905095140_AddLocationProviderAddressLine1`. Upgrades from older versions must still apply their pending migrations. Preserve PostgreSQL and the matching Data Protection key ring.
- Follow the [server-build deployment workflow](docs/self-hosting/native-manual.md#updating-a-native-installation) using this release source.

## [1.9.11] - 2026-09-06

### Fixed
- Widened Segment direction chevrons across the route line in the Trip Editor and Viewer for better visibility, preserving their length, spacing, and styling (#577).

### Upgrade notes
- No database migration was added since v1.9.10; migration files and the model snapshot are unchanged. The latest migration remains `20260905095140_AddLocationProviderAddressLine1`. Upgrades from older versions must still apply their pending migrations. Preserve PostgreSQL and the matching Data Protection key ring.

## [1.9.10] - 2026-09-05

### Fixed
- Location statistics now share exact ASCII-trimmed, parent-scoped grouping and combine “East Macedonia and Thrace” with “Eastern Macedonia and Thrace” only under “Greece”. Parent scoping can increase counts; the region correction can decrease them. Both Timeline views show missing-parent sections and safely encode labels; tied visits select one deterministic settlement coordinate (#573). See [Timeline statistics](docs/user/timeline.md#understand-your-statistics) for sources and the remaining string-only ambiguity: identical names within identical parents cannot be distinguished, while other alternate labels may still split one entity. Stored values and released-Mobile API shapes remain unchanged; no migration or provider calls are added.
- Geoapify Location enrichment now stores street then house number, keeps settlement and state at their documented levels, and retains the independent provider line. Location maps, tables, timelines, groups and edit summaries prioritize structured addresses and show nearby feature metadata beneath them (#572).
- CSV history exports use an explicit-offset enrichment timestamp so valid retained provenance survives backend round trips (#572).
- Backend history imports preserve internal newlines and tabs in retained provider address lines; GPX/KML round trips normalize line endings to LF (#572).

### Upgrade notes
- Additive migration `20260905095140_AddLocationProviderAddressLine1` adds a nullable 500-character Location field. Existing rows are not rewritten; repair remains fill-only. Mapbox mappings, Trip Place preference and released-Mobile `FullAddress` remain compatible.

- Apply this migration when upgrading. It preserves existing rows and does not correct historical stored address values or mixed fields. Preserve PostgreSQL and its matching Data Protection key ring.

## [1.9.9] - 2026-09-05

### Fixed
- Cancelled enrichment again offers explicit Retry and Repair actions. Prepared address repairs now appear in progress, resume automatically when transient backoff is due, and preserve replacement ownership after cancellation; locality-free outcomes are explained without automatic repeat contacts (#566).
- Location address edits preserve exact publication timestamps and original concurrency authority after validation errors, preventing false conflicts and stale overwrites. Restored the native Address details disclosure indicator (#565).

### Changed
- Restored isolated PostgreSQL Quartz restart, recovery, and no-replay test coverage, including protection of unrelated workflow state and scheduler cleanup (#568).

### Upgrade notes
- No database migration was added since v1.9.8; the migration files and model snapshot are unchanged. Preserve PostgreSQL and the matching Data Protection key ring when upgrading.
- These notes describe prepared release source, not a completed deployment. The original production enrichment inactivity has not been conclusively diagnosed.

## [1.9.8] - 2026-09-04

### Added
- Location editing now supports manual correction of all eight address fields in a responsive expandable section, with custom Wayfarer feedback and protection against concurrent provider updates (#560).
- Added a link to the Wayfarer GitHub project in the shared footer (#560).

### Fixed
- Incomplete Geoapify-enriched Locations can now be explicitly repaired without overwriting existing address values; the import workflow reports these rows separately from permanently deferred failures (#559).
- Missing-address enrichment distinguishes rows available for explicit retry from invalid-coordinate rows, reports the accepted retry count, and explains when no rows remain eligible (#550).
- Map and Trip popups retain meaningful detected-place names while replacing technical reverse-geocoding feature types with plain-language address-precision guidance for broad results (#551).
- Missing-address enrichment shows intermediate committed progress through its authenticated SSE refresh channel (#554).
- Detailed country, region, and city statistics tolerate partial address hierarchies on both Timeline views and report failures through Wayfarer's custom alert surface (#557).

### Changed
- Replaced the repository LOC checker with pinned Agent Code Guard, preserving current legacy file allowances through a non-increasing ratchet and checking source and Markdown in CI (#523).
- Made the PostgreSQL location-index regression test deterministic (#542).

### Upgrade notes
- No new database migration is introduced relative to 1.9.7. Preserve the PostgreSQL database and matching Data Protection key ring when upgrading.
- Manual changes to address fields clear provider attribution; unchanged addresses retain it. Changing coordinates clears old address fields unless explicitly changed in the same save.

## [1.9.7] - 2026-09-04

### Fixed
- Restored durable Geoapify geocoding and directions provider selection, corrected validation placement, and accepted bounded provider snapping and documented routing response semantics in verification, Trip routing, and Mobile routing.

## [1.9.6] - 2026-09-04

### Fixed
- Geoapify Directions now accepts the provider's documented JSON `{lon, lat}` route geometry. Configured providers remain visible, and credential changes retain saved geocoding and directions choices while safely requiring reverification (#547).

## [1.9.5] - 2026-09-04

### Changed
- Personal provider setup at `/User/LocationProviderSettings` now provides independent Geocoding and Directions workflows with explicit verification and provider selection. A credential alone does not authorize contact, each capability is verified and selected independently, and no administrator routing template is required (#538 step 1).
- Geoapify Directions now requires an explicit provider-native mode. Transport Profiles remain independent manual-planning provenance and do not infer provider modes; released Mobile clients remain compatible only through the bounded exact stable-key adapter for omitted modes (#538 step 1).
- Mapbox Permanent Geocoding remains supported under its existing consent and provider-policy contract. Mapbox Directions remains unsupported (#538).
- Production source deployment now selects `Wayfarer.Models.ApplicationDbContext` explicitly when applying EF migrations in a repository with multiple contexts (#535).

### Fixed
- Geoapify capability verification now uses meaningful fixed public probes, production response parsing, bounded known- and unknown-length reads, and safe actionable outcomes. Displayed usage is truthful local Wayfarer-admitted usage, not provider-confirmed billing (#537).

### Removed
- Retired legacy administrator routing providers, templates, Transport Profile mappings, global routing authority, duplicate user routing credentials, generic OSRM execution, `/User/RoutingSettings`, `/User/ApiToken`, and their administrative and user interfaces (#538 step 3).
- The retirement migration deletes obsolete routing ciphertext and configuration while preserving accepted Segment route provenance, saved geometry, and independent Transport Profiles (#538 step 3).

### Upgrade notes
- Before upgrading, back up PostgreSQL and the matching complete Data Protection key ring. Apply migrations before starting the new scheduler/application.
- Rollback across the routing-authority retirement migration requires restoration of the compatible pre-upgrade database and its matching key ring; deploying older binaries alone cannot reconstruct deleted credentials, templates, mappings, selections, or global configuration.

## [1.9.4] - 2026-08-31

### Added
- Added protected per-user location-provider profiles with explicit credential verification, independent geocoding and routing selection, revocation, provider-neutral status, and shared bounded usage admission. Legacy Mapbox credentials migrate without exposing or deleting them, but remain inactive until explicitly authorized and selected (#499).
- Added explicitly authorized Mapbox Permanent Geocoding for persistent Location and Place enrichment. Consent is bound to the verified credential generation, accepted results retain provider and storage provenance, and incomplete or changed authority fails closed without blocking tracking, synchronization, imports, Trips, or existing enrichment (#501).
- Added personal Geoapify reverse geocoding and persistent enrichment, plus provider-neutral routed geometry with stable profile mappings, accepted-route provenance, Geoapify/OpenStreetMap attribution, and storage-authorized offline reuse. Geocoding and routing share one guarded per-user allowance, and failed or invalid responses cannot replace retained accepted data (#502).
- Added durable Quartz-backed enrichment workflows for large location-history imports, with bounded batches, Start/Pause/Resume/Cancel/Retry controls, allowance-aware wake-up, authenticated progress, restart reconciliation, and privacy-safe diagnostics. Import completion remains separate from explicitly opted-in enrichment (#507).
- Added explicit-submit Trip Editor place search through the active personal Geoapify authority. Provider contact consumes the shared allowance, authority-bound cache reuse is free, and visibly attributed public Nominatim fallback is limited to authorized no-selection, Mapbox-selection, or exhausted-Geoapify cases; invalid active Geoapify authority fails closed (#526).
- Added optional provider-returned named feature metadata for reverse-geocoded Locations and Trip Places, preserving authenticated provenance and supported import, export, clone, API, and presentation round trips. It remains separate from retained addresses and user-authored labels and does not perform nearby-place discovery (#518).
- Added authenticated, provider-neutral Mobile routing-profile discovery with catalog identity through chooser and capability confirmation, selected-profile execution authority, and separate current Segment profile identity. Discovery contacts no provider, consumes no credit, and remains compatible with released Mobile clients; Mobile-side retained-route ownership is released separately (#528).

### Changed
- Location-history imports now stream and persist bounded batches for Google Timeline JSON, Wayfarer GeoJSON, CSV, GPX, and location-history KML, with durable replay/deduplication, restart recovery, deletion fencing, opaque staging names, and bounded diagnostics. Unsupported generic GeoJSON is rejected, while Trip import remains a separate workflow (#507).
- Geoapify routing now parses documented per-leg geometry, translates step indices across flattened legs, preserves structural waypoint provenance, rejects oversized or invalid anchor sets before usage admission or provider contact, and rejects malformed provider responses before proposal acceptance or persistence (#517).
- New additive migrations introduce protected provider profiles and usage state, Mapbox consent/provenance, Geoapify accepted-route provenance, durable enrichment/import lifecycle authority, optional feature metadata, and concurrency-safe compatibility-profile creation. Deployments must preserve and restore PostgreSQL together with the matching Data Protection key ring and apply the ordered migrations before scheduler startup; production deployment and migration remain pending (#499, #501, #502, #507, #518, #505).
- Provider contact, persistent storage, billing admission, and attribution are explicit authority boundaries: credentials alone grant no contact or storage permission; admitted external contacts remain charged after timeout or failure; Geoapify/OpenStreetMap and Nominatim attribution remains visible where their results are used (#499, #501, #502, #526).
- Finalized durable provider, import/enrichment, Mobile-routing, migration, deployment, backup/restore, and rollback guidance for the backend-first rollout. GitHub release publication, deployment, production migration, and the released-Mobile compatibility smoke remain pending separate authorization (#505).

### Fixed
- Corrected protected group invitation and membership notifications to use authenticated per-user streams with content-free reload hints, authoritative revocation, bounded reloads, and no caller-selected or cross-user channel disclosure (#514).
- Corrected concurrent same-key compatibility transport-profile creation so Segment inserts reuse one deterministic database identity, while deterministic UUID collisions belonging to a different normalized key remain rejected (#505).

### Security
- Isolated personal provider credentials behind the retained Data Protection authority, masked them across user and administrative surfaces, removed query/key-bearing provider URI logging, and required explicit current authority before provider contact or publication (#499, #501, #502, #526, #528).
- Hardened import, enrichment, routing, and notification diagnostics and progress channels so credentials, raw provider responses, coordinate-bearing URLs, personal search text, staging names, and cross-user state are not disclosed (#507, #514).

## [1.9.3] - 2026-08-22

### Fixed
- Corrected the guarded PostgreSQL clone-workflow fixture to reuse its persisted API user instead of attempting a duplicate identity insertion, restoring deterministic relational release validation (#495, #497).

## [1.9.2] - 2026-08-22

### Changed
- Added authenticated per-user idempotency-key handling to CSV and Wayfarer GeoJSON location imports so mobile offline-queue recovery imports and normal location delivery converge on one server record while retaining legacy keyless import behavior (#244, #494).

## [1.9.1] - 2026-08-21

### Changed
- Aligned the opt-in PostgreSQL KML import fixtures with the v1.9 generic/native classification contract while retaining focused rollback, upsert, conflict, concurrency, and recovery protection (#487, #491).

### Fixed
- Added themed hover tooltips to active Segment route badges so A/B/C anchors identify their Start/Via/End role and Place name consistently in the Trip Editor and Viewer (#489, #490).

## [1.9.0] - 2026-08-20

### Added
- Added ordered saved-place waypoints within a single trip segment, including accessible web authoring, all-anchor fallback routes, anchor-aware custom geometry, readable/viewer presentation, clone support, and backward-compatible public API exposure (#388, #403–#414).
- Added Wayfarer-native KML schema v2 round trips for waypoint identity, route indices, transport profiles, measurements, and Automatic/Manual provenance while retaining native v1 compatibility and exact waypoint-free generic KML behavior (#413, #414).
- Added active Segment route presentation across the Trip Editor and Viewer, including Start/Via/End trails, direction cues, route-order badges, synchronized selection, draft-only route reversal, and readable/print parity (#389, #442).
- Added external route generation for administrator-approved providers, with configurable provider pacing and optional personal credentials that remain isolated from server-owned secrets (#426, #448, #449, #451, #453, #454).

### Changed
- Replaced the fixed runtime transport-mode catalog with administrator-managed database profiles and made saved route geometry plus explicit measurement provenance authoritative for segment estimates (#403, #405).
- Updated vulnerable and supported frontend/backend dependencies and development toolchains, including Vite 8, stable TypeScript 6 typechecking, aligned Playwright packages, Swashbuckle 10, and .NET 10-compatible test tooling (#421, #465–#475).
- Added fixed vertex, fidelity, and processing budgets for oversized generic KML routes before persistence, with exact endpoint preservation and bounded simplification reporting during import (#425, #444).
- Aligned fresh and existing PostgreSQL Quartz schemas with the pinned Quartz 3.19 contract under transactional, serialized startup validation (#478, #484).
- Corrected project documentation by removing unsupported MBTiles and offline mobile-map claims.

### Fixed
- Fixed Trip Editor rich notes so ordered and bullet lists no longer recreate or persist empty terminal items, while canonical spacing remains consistent across editor, viewer, readable, print, and PDF surfaces (#433, #435).
- Fixed Trip Editor Region disclosure controls so Regions required by active editor, selection, or search context clearly remain expanded without mutating the user's saved collapse choices, including after reorder recovery (#432, #436).
- Gave the Trip Editor map one stable accessible identity with accurate default, Place, Area, and Segment map-work descriptions (#437, #439).
- Contained the global navbar at browser-zoom widths by using the native collapsed navigation state while preserving keyboard access and long account/menu content (#441, #443).
- Bounded decoded dimensions, frame counts, and memory estimates for optimized public image-proxy inputs while retaining still-image compatibility (#476, #477).
- Corrected Segment route chevron ownership, sizing, contrast, and route-badge layout after zoom and visibility changes (#479, #482).
- Preserved custom route geometry when adding or removing intermediate saved places instead of replacing the route with straight lines (#481, #483).
- Stopped treating generic KML route titles as transport authority; imported routes remain unassigned and show one post-import reminder to select transport modes where needed (#480, #486).

## [1.8.1] - 2026-07-26

### Fixed
- Restored generated trip map thumbnails on deployments using restrictive public `AllowedHosts` by keeping browser capture on loopback with an authorized Host, rejecting failed navigation, and publishing completed JPEGs atomically (#401).

## [1.8.0] - 2026-07-26

### Added
- Added explicit Interactive, Conservative, and Custom/Provider Agreement tile traffic modes. Interactive removes Wayfarer-originated rate-token and per-client cold-series throttling for ordinary human-driven map use while retaining bounded concurrency, queues, caching, coalescing, retries, and provider-directed safety gates (#396, #397).

### Changed
- Increased Interactive map responsiveness to the existing 12-request global and six-request per-client scheduler bounds, while Conservative mode provides explicit 12-contact/second, burst-40, concurrency-eight, and 480-series/client/minute safeguards (#396, #397).
- Removed the incompatible Thunderforest and CARTO presets and fail closed for their known endpoints without deleting preserved configuration or provider-scoped cache data. Corrected the OpenTopoMap preset attribution and documented exact single- and multi-host `AllowedHosts` deployment configuration (#396, #397).
- Existing supported built-ins migrate deterministically to Interactive mode and compatible Custom settings remain preserved. Traffic-mode changes do not change cache identity and require no cache purge (#396, #397).

### Fixed
- Corrected manual Trip Editor place positioning so Add Place preserves the current high-zoom viewport, initializes one authoritative marker at the map center, and retains click, drag, styling, Done, Cancel, Reset, Save, and responsive mobile behavior without duplicate markers (#386, #398).
- Kept edited segment routes visible after map-work Done and before Save, with deterministic persisted/draft/work ownership, failure-safe lifecycle handling, distinguishable route states, and contained docked/mobile segment controls (#387, #399).

## [1.7.0] - 2026-07-25

### Added
- Added provider-aware tile policies with distinct built-in profiles, bounded custom-provider controls, HTTP/2 preference with HTTP/1.1 fallback, and an explicit Admin notice for deployments retaining the historical 30-per-minute cold-miss allowance (#385, #394).

### Changed
- Increased Wayfarer's default interactive provider profile to 6 sustained requests per second, burst capacity 20, and concurrency 6 while retaining bounded queues, per-client protection, provider-directed backoff, caching, cancellation, and the prohibition on OSM prefetch or offline downloads (#385, #393, #394).
- Prioritized visible cold tiles over stale background refresh, coalesced duplicate cold misses, isolated cache and in-flight work by provider identity, and made cold viewports fill progressively instead of entering synchronized 503 retry waves (#385, #393).

### Fixed
- Corrected upstream retry and status handling so every real contact consumes provider capacity, permanent responses are not retried, transient failures remain transient, and provider `Retry-After` instructions are honored without cancellation or privacy regressions (#385, #391).
- Unified sanitized provider attribution across the Trip Editor, authenticated/public/embedded Trip Viewer maps, readable snapshots, and PDF output, including the required OpenStreetMap copyright link without mislabeling custom providers (#385, #392).

## [1.6.0] - 2026-07-22

### Added
- Added deterministic route numbering for regions and places in the Trip Editor, normal trip viewer, readable view, and readable browser print output. Reordering updates and saves the numbering automatically, while raw names remain unchanged.
- The visible Unassigned Places region is fixed at `0`, and place numbering restarts from `1` within every region.

## [1.5.2] - 2026-07-20

### Fixed
- Restored the public Trip Viewer map across phone, tablet, and desktop layouts, contained the phone sidebar within the viewport, and kept the trip area centered through sidebar collapse and expansion (#379)

## [1.5.1] - 2026-07-18

### Fixed
- Reflected the previously accepted live-sharing confirmation in timeline settings so unrelated changes, such as the timeline title, can be saved normally (#377)

## [1.5.0] - 2026-07-18

### Added
- Added an optional custom timeline heading in user settings, with a clear fallback to the existing display-name heading (#356)

### Changed
- Standardized the shared footer's responsive layout and link styling across standard pages (#365)
- Improved phone containment for account settings, API tokens, location imports, and user/manager group tables and maps (#370, #371, #372)
- Updated Vite to 7.3.6 and transitive esbuild to 0.28.1 to resolve Windows development-server security advisories (#360)

### Fixed
- Reconciled global tags safely during trip imports and replaced raw import-error output with safe user-facing feedback (#354)
- Made public timeline sharing fail closed for invalid thresholds and stopped active SSE streams after eligibility is revoked (#363)

## [1.4.1] - 2026-05-21

### Changed
- Moved the shared footer version next to the copyright year and made the year use UTC so deployed pages show the current year without duplicating `Wayfarer` at the end of the footer (#330)

## [1.4.0] - 2026-05-21

### Added
- Added a single compiled Wayfarer runtime version source backed by `Version.props`, exposed through the app CLI, `/api/version`, `X-Wayfarer-Version`, and the shared footer display (#322, #325)
- Added repo-local release helper automation for deterministic version bump preparation, changelog skeleton insertion, offline release checks, explicit local tag checks, and explicit GitHub release validation (#324, #326)
- Added app CLI help output for `help`, `version --help`, and reset-password usage without starting the web host or database-backed command path (#327, #328)

### Changed
- PDF trip export cover snapshots now use the shared image proxy/cache pipeline instead of direct raw cover-image downloads, preserving proxy validation, cache reuse, and origin-work coordination (#319, #323)

## [1.3.2] - 2026-05-20

### Changed
- Map tiles from the local cache now render immediately when stale while bounded background refresh revalidates them with the provider, preserving OSM-safe conditional requests and avoiding request-path waits on cached map views (#316, #318)
- Proxied trip and region images now serve stale optimized local cache files immediately while refresh and cache-miss work is coalesced per image and protected by a process-wide origin/ImageSharp budget (#317, #320)
- Local proxied-image cache hits now bypass anonymous image-proxy rate limiting, while origin downloads and optimization work remain protected for both anonymous and authenticated users (#317, #320)

### Fixed
- Fixed repeated slow tile reloads for cached map areas by moving expired tile revalidation off the response path, adding bounded retry/backoff, atomic tile replacement, and Trip Editor retry/concurrency parity (#316, #318)
- Fixed slow repeated proxied image loads for cached trip images by keeping expired local files usable, refreshing them in bounded background work, and preserving old bytes/metadata on refresh failures (#317, #320)
- Fixed raw cover fallback render paths for public trip thumbnails, quick views, and legacy trip/region cover views so they use the local image proxy instead of direct external image URLs (#317, #320)

### Deferred
- Trip export snapshot cover downloads still use the raw cover URL and are tracked separately for a later release (#319)

## [1.3.1] - 2026-05-20

### Changed
- Improved the Trip Editor visit progress/history modal with region progress bars, clearer filter controls, status icons, visit-count pills, and compact first/last/history rows (#309, #311)
- Added a phone-only Trip Editor map-first bottom drawer with `Trip`, `Regions`, and `Segments` tabs, deterministic drawer states, mobile search placement, dirty-editor guards, and protected desktop/tablet breakpoints (#312, #313, #314)
- The `reset-password` admin CLI now runs as a scoped command host and exits after completion instead of continuing into normal web app startup (#306, #307)

### Fixed
- Fixed Trip Editor public/progress URLs so editor-generated links use the canonical public trip route instead of `/Public/TripViewer/View/{id}` (#308, #310)
- Fixed the `reset-password` CLI service setup to avoid the ASP0000 `BuildServiceProvider` warning while preserving normal Identity password reset behavior (#306, #307)
- Fixed Trip Editor mobile drawer polish issues found during published-bundle validation, including transparent sticky edit headers/footers, non-draggable handle affordance, inconsistent drawer controls/heights, and desktop-to-phone Trip edit/view resize behavior (#314, #313)

## [1.3.0] - 2026-05-19

### Added
- Replaced the legacy Trip Edit experience with the Vue/Vite Trip Editor on the canonical `/User/Trip/Edit/{id}` route (#236, #238, #240, #242, #244, #246, #252, #258, #259, #263, #264, #265, #268, #271, #278, #280, #281, #282, #283)
- Added Trip Editor support for metadata, regions, places, areas, segments, tags, share-progress settings, visit progress/history, rich notes, geosearch add-place, coordinate picking, map navigation, map utilities, and shared docked/expanded editor surfaces (#238, #240, #242, #246, #252, #258, #259, #263, #264, #265, #268, #271, #278, #280)
- Added searchable icon and marker-color selectors, selected-place map/sidebar/status synchronization, popup/marker parity, and responsive light/dark Trip Editor polish (#288, #289, #290, #291, #292, #294)
- Added real endpoint Trip Editor contract coverage for CRUD persistence, search-add persistence, rich-notes persistence, stale/error/dirty/delete feedback, and Development/published asset smoke checks (#297, #298, #299, #300, #301, #302, #303, #304)

### Changed
- `GET /User/Trip/Edit/{id}` now serves the Vue Trip Editor directly; the old `/User/Trip/Workspace/{id}` route and legacy editor fallback were removed during cutover cleanup (#282, #283)
- Trip Editor rich notes are normalized at the Trip Editor request boundary before persistence, including canonical image URL handling, allowed Quill formatting/alignment, unsafe attribute stripping, and trailing helper paragraph cleanup (#302)
- Deployment now requires the Trip Editor Vite assets to be built before `dotnet publish`; server-build deployments need Node.js/npm build tooling and must generate `wwwroot/vite/trip-editor/manifest.json` (#287, #303)
- Development mode uses the Vite dev server assets only, while published/non-Development mode loads manifest-based Trip Editor bundle assets (#303)
- Trip Editor Playwright coverage now distinguishes real endpoint contract proof from mocked UI/request-shape/visual tests (#297, #298)

### Fixed
- Fixed published-output Trip Editor asset loading by moving the Vite manifest to the publish-safe `wwwroot/vite/trip-editor/manifest.json` path (#287)
- Fixed ASP.NET static asset serving/compression interactions for generated `/dist` and `/vite/trip-editor` bundle outputs (#285)
- Fixed source-tree Production-run documentation by documenting published-output acceptance as the supported production-like local test path (#286)
- Fixed Trip Editor release-candidate parity regressions found during manual validation, including Unassigned Places behavior, geosearch add-place defaults and persistence, marker/icon rendering, map search result containment, coordinate pick behavior, copy-link feedback, and selected editor/sidebar state coherence (#288, #289, #290, #291, #292, #294, #296)
- Fixed final Trip Editor E2E nondeterminism around copy-link feedback timing, inline segment editor layout overlap, sidebar search fixtures, visual-polish expand targeting, real CRUD cleanup, and rich-notes image assertions (#304)

## [1.2.28] - 2026-04-13

### Added
- `TileMetadataHotCacheSizeMB` application setting with Admin Settings UI support and client-side derived entry-count hint for the zoom `>= 9` tile metadata hot cache (#217)

### Changed
- Warm zoom `>= 9` tile hits now use an in-process metadata hot cache to avoid the per-hit Postgres metadata read on the common fresh-cache path (#217)
- Hot metadata cache invalidation now participates in purge, eviction, and tile-delete paths while preserving DB/file durability ordering and existing revalidation behavior (#217)

### Fixed
- Fresh hot-hit `LastAccessed` throttling is now atomic per tile and retries immediately after failed DB persists instead of suppressing writes for the full cooldown window (#217)

## [1.2.27] - 2026-03-27

### Fixed
- **HIGH:** LRU/full cache purge timed out on large caches (~500MB), showing error page despite successful deletion. Purge now runs in background with immediate HTTP 202 response (#207)
- Cache lock contention during purge blocked concurrent tile writes. Reduced file-delete chunk size from 100 to 10 with `Task.Yield()` between chunks to prevent writer starvation (#207)

### Added
- SSE-based real-time progress reporting for cache purge operations — admin UI shows animated progress bar with file count and percentage (#207)
- Atomic purge-in-progress guard (`Interlocked.CompareExchange`) prevents concurrent purge operations; second request returns 409 Conflict (#207)
- `TileCachePurgeSse` endpoint for SSE subscription and `TileCachePurgeStatus` endpoint for on-load reconnect (#207)
- On page load, admin settings UI checks purge status and reconnects SSE if a purge is mid-flight (#207)
- Tile-provider-change purge now respects the concurrency guard — skips gracefully if manual purge is running (#207)

### Changed
- `DeleteAllMapTileCache` and `DeleteLruCache` endpoints return HTTP 202 Accepted (was 200 with awaited result) (#207)
- `PurgeAllCacheAsync` and `PurgeLRUCacheAsync` accept optional `SseService`/channel params for progress broadcasting (#207)

## [1.2.26] - 2026-03-27

### Changed
- Outbound budget burst capacity raised from 10 to 12 — allows 2 more tiles through on initial burst before settling into sustained 2/sec rate, reducing 503s on cold-cache loads (#214)
- Outbound budget acquire timeout raised from 3.0s to 3.5s — extra 0.5s yields 1 more token from replenishment per wave, reducing false timeouts (#214)
- Client concurrency pool multiplier raised from 60% to 75% of burst capacity (pool size 6 → 9) — more tiles queue server-side instead of waiting client-side (#214)
- Budget retry-after interval updated from 5s to 6s to align with new burst refill time (12 tokens / 2 per sec = 6s) (#214)
- Client slow-retry interval auto-derives to 18s (was 15s) from updated retry-after × 3 (#214)

## [1.2.25] - 2026-03-26

### Fixed
- **HIGH:** Slow retry phase replayed full 5-attempt fast-retry cycle on each poll (~34s lag per attempt, 6 per-IP budget hits per cycle). Now makes single-shot fetches — one request per slow poll (~15s intervals), one budget hit each (#206)

### Changed
- `_scheduleSlowRetry` now calls `_slowRetryOnce` (single fetch + reschedule on 503) instead of resetting to `_fetchWithRetry` attempt 0 (#206)

### Added
- `_slowRetryOnce` method — lightweight single-fetch slow-phase handler that avoids the overhead of the full fast-retry state machine (#206)

## [1.2.24] - 2026-03-26

### Changed
- Default per-IP outbound budget increased from 30 to 80 cache misses/min — 30 was too low for cold-cache zoom-17 loads (~35 tiles), causing immediate per-IP rejection before retries could succeed (#206)
- Slow retry interval reduced from 30s to 15s — derived from server's `retryAfterSeconds * 3` instead of hardcoded (#206)
- Client-side concurrency pool size now derived from server's `burstCapacity * 0.6` (injected via `wayfarerTileConfig`) instead of hardcoded 6 (#206)
- Slow retry delay now derived from server's `retryAfterSeconds * 3` (injected via `wayfarerTileConfig`) instead of hardcoded 30s (#206)
- `TilesController.BudgetRetryAfterSeconds` changed from `private string` to `internal int` for config injection (#206)
- `TileCacheService.OutboundBurstCapacity` added as public accessor for `OutboundBudget.BurstCapacity` (#206)
- `wayfarerTileConfig` in `_Layout.cshtml` now includes `burstCapacity` and `retryAfterSeconds` from server config (#206)

## [1.2.23] - 2026-03-26

### Fixed
- **MEDIUM:** Tiles that exhausted fast retries on 503 went permanently gray with no recovery path — after the per-IP budget window decayed, those tiles could have loaded but never retried again (#206)

### Added
- Slow retry phase in `retryTileLayer.js` — after 5 fast retries exhaust on 503 or network error, tiles enter indefinite 30-second polling (with ±25% jitter) until they load or are removed; ensures all tiles eventually appear even when per-IP budget temporarily blocks them (#206)
- `_scheduleSlowRetry` method and `slowRetryDelayMs` option (default 30s) on `RetryTileLayer` (#206)

## [1.2.22] - 2026-03-26

### Fixed
- **HIGH:** Cascading 503 on cold-cache tile loading — per-IP outbound budget counter incremented on every request (including those rejected by the global budget), so client-side retries found the counter already past the limit and failed immediately, causing all tiles to gray out permanently (#206)

### Added
- Client-side concurrency pool (6 slots) in `retryTileLayer.js` — tiles queue client-side and stream in progressively instead of blasting ~35 simultaneous requests that overwhelm server budgets (#206)
- Two-phase per-IP rate limiting: `WouldExceedRateLimit` (peek without increment) and `RecordRateLimitHit` (increment only) in `RateLimitHelper` — enables check-then-record pattern where only actual upstream fetches count against the per-IP limit (#206)
- `PeekCount` method on `RateLimitEntry` — read-only weighted sliding-window count for speculative checks (#206)

### Changed
- `SendTileRequestCoreAsync` now uses two-phase per-IP budget: peeks first (fast-fail), then records the hit only after global budget token is acquired (#206)

## [1.2.21] - 2026-03-26

### Added
- `RetryTileLayer` — custom Leaflet TileLayer subclass using `fetch()` for HTTP status code access; retries on 503 with exponential backoff and `Retry-After` header support (#206)
- `createTileLayer()` factory in `retryTileLayer.js` — centralizes tile layer creation, replacing duplicated boilerplate across 13 JS files (#206)
- `TileRetrievalResult` — typed result class distinguishing tile success, not-found, and budget-throttled states (#206)
- `RequestIdLoggingMiddleware` — pushes `HttpContext.TraceIdentifier` into Serilog `LogContext` so every log entry includes `RequestId` automatically (#206)
- Serilog `.Enrich.FromLogContext()` and `{Properties:j}` output templates for console and file sinks (#206)
- `DbMetadataZoomThreshold` constant replacing magic number `9` across `TileCacheService` (#206)
- Inline `tileerror` retry fallback for HiddenAreas Create/Edit views (cshtml inline scripts) (#206)

### Fixed
- **HIGH:** Cold-cache tile loading returned 404 for budget-exhausted tiles — Leaflet treated as permanent failure, showing persistent gray areas. Now returns 503 + `Retry-After` header; client retries automatically (#206)
- **MEDIUM:** Ghost metadata rows stored in DB when tile fetch was aborted by budget exhaustion — rows had `Size=0`, null `ETag`/`ExpiresAtUtc`, pointing to non-existent files (#206)
- **MEDIUM:** Potential blob URL memory leak in `RetryTileLayer` — if a tile was removed (panned/zoomed away) while blob was being read, the revoke callback never fired; now guarded with `signal.aborted` check (#208)
- **LOW:** Client-side retry thundering herd — all 503'd tiles retried at identical intervals; now adds ±25% jitter to backoff delays (#208)
- **LOW:** Zero or negative `Retry-After` header values caused immediate retry; now clamped to base delay floor (#208)
- **LOW:** `CacheTileAsync` upstream failure path relied on downstream null guard; now returns early with explicit intent (#208)

### Changed
- `CacheTileAsync` now returns `bool` (`false` = budget exhaustion) instead of `void` (#206)
- `RetrieveTileAsync` now returns `TileRetrievalResult` instead of `byte[]?` (#206)
- `PerformanceMonitoringMiddleware` log line now includes explicit `RequestId` parameter (#206)
- `BudgetRetryAfterSeconds` constant extracted with doc linking to `OutboundBudget` config (#208)
- `ReadAsByteArrayAsync` and inter-retry `Task.Delay` now pass `CancellationToken` for prompt cancellation (#208)
- `TileCacheServiceTests` and `TilesControllerTests` now share `[Collection("OutboundBudget")]` to prevent parallel test interference (#208)

## [1.2.20] - 2026-03-22

### Added
- Per-IP outbound budget tracking (default 30 cache misses/min/IP) — prevents a single client from monopolizing the global outbound token budget (#204)
- Admin UI field for configuring per-IP outbound budget limit (0 = disabled) (#204)

### Fixed
- **HIGH:** Outbound budget starvation DoS — a single attacker could exhaust all outbound tokens with uncached tile requests, denying service to legitimate users (#204)
- **HIGH:** IPv4-mapped IPv6 addresses not normalized on direct-IP path — `::ffff:x.x.x.x` and `x.x.x.x` created separate rate-limit buckets, bypassing limits (#204)
- **HIGH:** Concurrent insert race in `CacheTileAsync` — two requests for the same uncached tile could trigger an unhandled `DbUpdateException` from the unique index; now caught as a benign race (#204)
- **MEDIUM:** `PurgeBatchAsync` and `PurgeLRUCacheAsync` decremented `_currentCacheSize` using stale projected sizes instead of re-fetched entity sizes, causing cache size drift (#204)
- **MEDIUM:** `PurgeAllCacheAsync` loaded full entities into memory for the metadata dictionary; now projects only `Id` and `TileFilePath` with `AsNoTracking` to reduce memory usage on large caches (#204)
- **MEDIUM:** `RetryOperationAsync` caught all exceptions including non-transient ones; now catches only `DbUpdateException` so non-recoverable errors propagate immediately (#204)
- **MEDIUM-LOW:** Revalidation coalescing captured first caller's `CancellationToken` — client disconnect cancelled outbound request for all coalesced waiters (#204)

## [1.2.19] - 2026-03-22

### Added
- Unique composite index on `TileCacheMetadata(Zoom, X, Y)` — eliminates sequential scans on every tile request (#204)
- Periodic tile cache size reconciliation via `RateLimitCleanupJob` — corrects `_currentCacheSize` drift from non-atomic updates every 5 minutes (#204)
- Hard cap (50K entries) on rate limit caches with oldest-entry eviction — prevents unbounded memory growth from sustained low-rate attacks (#204)
- `CancellationToken` propagation through tile request chain — requests abort when client disconnects instead of blocking threads (#204)

### Changed
- Outbound budget `AcquireTimeout` reduced from 10s to 3s to prevent thread pool starvation under sustained cold-cache load (#204)
- `PurgeAllCacheAsync` loads all DB metadata in a single query instead of O(N) individual queries per file (#204)
- `PurgeLRUCacheAsync` now deletes in chunks of 1000 IDs to prevent PostgreSQL query plan explosion from large IN clauses (#204)
- Eviction and purge file deletion consolidated into single lock acquisition per batch, eliminating convoy effects (#204)
- `X-Forwarded-For` IP addresses normalized to canonical form — prevents IPv4/IPv6 aliasing from creating separate rate limit buckets (#204)
- Eviction `_currentCacheSize` decrement now uses re-fetched entity sizes instead of stale projected sizes (#204)

### Fixed
- **CRITICAL:** Missing database index on hot-path tile lookup queries (`Zoom, X, Y`) — every tile request was a sequential scan (#204)
- **CRITICAL:** `PurgeAllCacheAsync` issued individual DB query per cached file — 100K files caused 100K sequential-scan queries (#204)
- **HIGH:** `_currentCacheSize` drift from eviction using pre-fetched sizes instead of actual deleted sizes (#204)
- **HIGH:** Thread pool starvation risk from 10-second outbound budget timeout under cold-cache load (#204)
- **HIGH:** Lock convoy during eviction/purge — per-file lock acquisition serialized all concurrent writes (#204)
- **MEDIUM:** Sliding-window rate limiter documentation understated worst-case jitter (up to full prevCount, not ~0.5) (#204)

## [1.2.18] - 2026-03-22

### Added
- Sliding-window rate limiter replacing fixed-window — prevents boundary-batching attacks where bursts at window edges could double the effective limit (#204)
- Authenticated user rate limiting by user ID (default 2000 req/min) — previously authenticated users bypassed rate limiting entirely (#204)
- `TileRateLimitAuthenticatedPerMinute` application setting for configurable authenticated tile rate limit, exposed in Admin Settings UI (#204)
- Outbound request budget (token-bucket at 2 req/sec, burst 10) — prevents cache-miss cascading from overwhelming upstream OSM and risking a fair-use block; complies with OSM 2-connection policy via transport-level enforcement (#204)
- `X-Content-Type-Options: nosniff` header on tile proxy responses to prevent MIME-sniffing (#204)

### Changed
- Rate limiter now uses sliding-window counter approximation instead of fixed-window, smoothing request counting across window boundaries (#204)
- Default anonymous tile rate limit increased from 500 to 600 req/min to compensate for the stricter sliding-window algorithm (#204)
- Rate limiting applies to both anonymous (by IP) and authenticated (by user ID) requests with separate configurable thresholds (#204)
- Admin Settings UI updated to show both anonymous and authenticated rate limit fields; removed incorrect "never limited" text (#204)
- Outbound tile requests gracefully degrade (serve stale cache) when upstream budget is exhausted (#204)
- Rate limit cleanup flag is now per-cache instance instead of a shared global flag, allowing independent cleanup of anonymous, authenticated, and image proxy caches (#204)
- `X-Forwarded-For` header values are now validated with `IPAddress.TryParse` before use as rate limit keys (#204)
- Outbound budget `StopReplenisher` now cancels the old CTS before creating replacements, eliminating brief replenisher overlap (#204)

### Added
- `RateLimitCleanupJob` — periodic Quartz job (every 5 minutes) sweeps expired entries from all in-memory rate limit caches, preventing unbounded memory growth (#204)
- Log warning when authenticated user lacks `NameIdentifier` claim and falls back to IP-based rate limiting (#204)

### Fixed
- Eviction `_currentCacheSize` tracking now decrements after successful DB commit, preventing permanent undercount on failed eviction (#204)
- Tile cache eviction now commits DB deletions before deleting files — previously files were deleted first, leaving orphaned DB records pointing to missing files if `SaveChangesAsync` failed (#204)
- Admin settings checkbox hidden-field fallback for `TileRateLimitEnabled` and `IsRegistrationOpen` — unchecking now correctly posts `false` instead of falling back to C# default (#204)
- **CRITICAL:** Remove global read-lock on tile cache — file reads no longer serialize through `_cacheLock`, eliminating a throughput bottleneck under concurrent map viewers. Writes and deletes retain the exclusive lock; reads catch `IOException` as cache miss (#204)
- **CRITICAL:** Increase outbound budget burst capacity from 2 to 10, reducing cold-cache map load times. OSM's 2-connection policy is now enforced at the transport layer via `SocketsHttpHandler.MaxConnectionsPerServer` (#204)
- **HIGH:** Eviction coalescing — concurrent `CacheTileAsync` calls can no longer trigger simultaneous eviction runs (double-evict). Uses `Interlocked.CompareExchange` guard with `DbUpdateConcurrencyException` handling (#204)
- **HIGH:** `EvictDbTilesAsync` now uses a dedicated `IServiceScope` instead of the per-request `_dbContext`, preventing disposed-context failures when eviction outlives the originating request (#204)
- **HIGH:** `CacheTileAsync` no longer retries on outbound budget exhaustion — breaks immediately instead of blocking up to 30 seconds (3 retries × 10s timeout) (#204)
- **MEDIUM:** Admin settings cross-field validation: authenticated rate limit must be >= anonymous rate limit (#204)

## [1.2.17] - 2026-03-22

### Added
- Conditional requests (ETag / If-Modified-Since) for tile cache re-validation — expired tiles send conditional headers to upstream, serving cached data on 304 Not Modified (#201)
- Cache header compliance — parse and honour `Cache-Control: max-age` and `Expires` headers from upstream tile servers, with 7-day default fallback per OSM policy (#201)
- Per-tile request coalescing — concurrent requests for the same expired tile are coalesced into a single upstream HTTP request (#201)
- In-memory sidecar metadata cache for zoom 0-8 tiles, eliminating disk I/O on the hot path (#201)
- Sidecar `.meta` JSON files alongside zoom 0-8 tiles to persist ETag/Last-Modified/expiry across restarts (#201)
- `ETag`, `LastModifiedUpstream`, and `ExpiresAtUtc` columns on `TileCacheMetadata` for zoom >= 9 tiles (#201)

### Changed
- Use canonical OSM tile URL `https://tile.openstreetmap.org/` instead of non-canonical `https://a.tile.openstreetmap.org/` (#201)
- Enforce minimum tile cache size of 256 MB in Admin Settings (OSM requires at least 7 days of cached tiles) (#201)
- Throttle `LastAccessed` DB updates to once per 5 minutes per tile, reducing DB writes by ~99% for popular tiles (#201)
- Graceful degradation: serve stale cached tiles when upstream re-validation fails (#201)

### Fixed
- `MaxCacheTileSizeInMB = -1` (disable cache limit) now correctly skips LRU eviction instead of silently defaulting to 1024 MB (#201)

### Performance
- Single DB round-trip for metadata load + conditional LastAccessed update on zoom >= 9 hot path (#201)
- Request coalescing reduces outbound HTTP requests under concurrent load (#201)
- 304 Not Modified responses avoid re-downloading unchanged tile content (#201)

## [1.2.16] - 2026-03-22

### Fixed
- Fix OSM tile 403 "Referrer is required" by adding per-request Referer header and honest User-Agent to outbound tile proxy requests (#199)

### Changed
- Move HttpClient header configuration from TileCacheService constructor to AddHttpClient DI registration for correct lifecycle management
- Remove redundant AddScoped<TileCacheService> registration (AddHttpClient already registers scoped)
- Use TryParseAdd for User-Agent with fallback when Application:ContactEmail contains invalid RFC 7230 characters
- Update TilesController IsValidReferer doc to clarify it is an abuse deterrent, not a security boundary

### Added
- `Application:ContactEmail` configuration setting for tile provider User-Agent compliance (configurable via systemd env var `Application__ContactEmail`)
- Startup warning when ContactEmail is not configured in non-Development environments
- Deployment template and install.sh support for the new ContactEmail setting

## [1.2.15] - 2026-03-08

### Added
- Server-side pagination for the user trips index page with page navigation (first, last, previous, next, go-to-page) and configurable entries per page (10/25/50, default 10) (#195)
- New `/api/Trips/search` endpoint for paginated trip queries with text search and visibility filtering

### Changed
- Trip index page now loads data via AJAX instead of server-rendering all trips, improving performance for users with many trips

## [1.2.14] - 2026-03-08

### Added
- Trip index page now shows a stats summary bar (total, public, private counts) that updates dynamically with search and filters (#194)

## [1.2.13] - 2026-03-08

### Fixed
- Fix trip images appearing broken until first cache warm-up runs (#193)
  - Reduce debounce delay from 5 minutes to 1 minute
  - Add immediate mode (~5 seconds) for first-time image introductions
  - Schedule warm-up on trip creation, cloning, and API trip updates (previously missing)

## [1.2.12] - 2026-03-08

### Performance
- Add loading="lazy" to proxied images in trip notes to defer off-screen image loading

## [1.2.11] - 2026-03-08

### Fixed
- Fix Wikipedia/Wikimedia images returning 403 when proxied (missing User-Agent header)
- Use admin-configurable image cache expiry for browser Cache-Control headers instead of hardcoded 24h
- Add cache-busting to trip cover image URLs to prevent stale browser cache after URL changes

### Changed
- Max proxy image download size is now admin-configurable (default raised from 20 MB to 50 MB)

## [1.2.10] - 2026-03-08
- Improved image cache read performance by removing global lock serialization from cache hits
- LastAccessed updates are now conditional (only when stale >1 hour) reducing DB writes
- Added background cache warm-up: external images in notes and cover images are pre-cached
  5 minutes after trip/region/place/area save (debounced)
- Extracted ImageProxyService for shared image fetch+optimize+cache logic
- Extracted ImageProxyHelper utility (IsUrlAllowed, ComputeImageCacheKey, OptimizeImage) to
  fix inverted service→controller dependency
- Added dedicated tests for HtmlHelpers.ExtractExternalImageUrls and CacheWarmupScheduler
  TOCTOU fallback path

## [1.2.9] - 2026-03-07
- Fixed map snapshot URL returning 404 due to query string not being stripped from file path
- Added server-side proxy rewriting for external images in trip/region/place notes HTML
- Notes images now load through /Public/ProxyImage cache endpoint instead of directly from external servers

## [1.2.8] - 2026-03-07
- Routed public cover images through ProxiedImageCacheService disk cache instead of raw 302 redirects
- Cover images in public trip grid, list, and Viewer hero are now served via /Public/Trips/{id}/CoverImage endpoint
- Cached cover images benefit from SSRF protection, ImageSharp optimization, ETag/304 support, and LRU eviction
- Private (non-public) trip cover images in Viewer continue to load directly from external URL for the owner
- Extracted shared FetchAndCacheImage pipeline used by both ProxyImage and CoverImage endpoints

## [1.2.7] - 2026-03-07
- Fixed copy cover image and map snapshot URL options showing on public trip page to non-owners (#181)
- These options now only appear for the trip owner in the Viewer dropdown

## [1.2.6] - 2026-03-07
- Added visual hint in backfill "Consider Also" tab for suggested locations already linked to the trip (#183)
- Suggested locations whose place is already confirmed or existing show a green lightbulb icon with tooltip

## [1.2.5] - 2026-03-07
- Added search and filter functionality to user trips index page (#182)
- Search field filters trips by name and notes with debounced input
- Tri-state radio filter for All/Public/Private trip visibility
- Client-side filtering with combined AND logic

## [1.2.4] - 2026-03-07
- Added public endpoints for trip cover image and map snapshot (#181)
- Added GET /Public/Trips/{id}/CoverImage — 302 redirect to cover image URL
- Added GET /Public/Trips/{id}/MapSnapshot — serves map snapshot JPEG directly
- Added GET /api/trips/public/{id}/images — JSON metadata with absolute image URLs
- Extracted shared rate limiting utility (RateLimitHelper) from TripViewerController and TilesController
- All new endpoints are rate limited for anonymous users
- Added copy URL options for cover image and map snapshot in trip Viewer dropdown and User Trip Index public dropdown

## [1.2.3] - 2026-03-07
- Added area stats to trip summaries in list, grid, and quick preview views (#179)

## [1.2.2] - 2026-03-07
- Added site-wide back-to-top button that appears after scrolling, with smooth scroll and theme support (#175)

## [1.2.1] - 2026-03-07
- Fixed trips with no cover image showing broken image instead of map snapshot fallback in grid view (#176)
- Added map snapshot fallback to list view cover image column for trips with coordinates but no cover image (#176)

## [1.2.0] - 2026-03-01
- Added disk-cached image proxy with LRU eviction for proxied images (#169)
- Added SSRF protection to ProxyImage endpoint blocking private IPs and non-HTTP schemes (#169)
- Added Cache-Control and ETag headers to proxied images and tile responses (#169)
- Added response compression middleware (Brotli + Gzip) (#169)
- Added admin-configurable image cache size limit and expiry duration (#169)
- Added image cache stats to admin settings dashboard (#169)
- Updated deployment docs and scripts for ImageCache directory (#169)

## [1.1.4] - 2026-03-01
- Added trip progress share link toggle and copy button to trip Viewer page (#170)
- Added copy progress link option to trip Index public dropdown (#170)
- Fixed flaky SSE broadcast test timing on slow CI runners

## [1.1.3] - 2026-03-01
- Fixed public trips grid view title unreadable in dark theme (#168)

## [1.1.2] - 2026-02-27
- Fixed search clear button not cancelling pending debounce timer (#166)

## [1.1.1] - 2026-02-27
- Fixed region headers not respecting dark theme in trip analysis modal
- Added inline clear button to analysis search field

## [1.1.0] - 2026-02-27
- Improved trip analysis: group results by region and place name across all tabs (#163)
- Added fuzzy search filtering across all analysis tabs (#163)
- Fixed duplicate suggestions in Consider Also tab (#163)
- Increased analysis modal list height responsively for better data visibility (#163)

### 2026-02-21
- Fixed EF Core warnings for First/FirstOrDefault without OrderBy on ApplicationSettings queries (#159)
- Fixed latent crash in LocationImportController when ApplicationSettings table is empty
- Added deterministic ordering to in-memory GroupBy deduplication patterns
- Fixed frontend.config.yaml missing from publish output causing startup warning (#160)
- Upgraded MvcFrontendKit from 1.0.0-preview.24 to 1.0.0

## [2026-02-10]
### Changed
- Bumped HtmlSanitizer dependency from 8.1.870 to 9.0.892 (PR #158)

### 2026-01-26
- Fixed API logging privacy for production release (#157)
- Changed authentication success logs to Debug level (silent in production)
- Removed usernames from logs, replaced with UserId
- Removed token info from success logs (retained in failure logs)
- Downgraded routine operation logs to Debug level

### 2026-01-24
- Restructured documentation for open-source release (#146)
- Added 50+ screenshots throughout user and developer documentation
- Added Docsify theme with Wayfarer brand colors (teal/coral)
- Added local docs serving at /docs/ via ASP.NET static files
- Added Docs and Mobile links to navigation and footer
- Fixed broken internal documentation links
- Fixed missing API endpoint documentation (Icons, Tags, Users, Visit, Backfill)
- Simplified technical jargon in user-facing documentation
- Updated home page tagline to "Track Your Timeline - Manage Your Trips"
- Improved 404 page with larger transparent logo and bigger text

### 2026-01-22
- Added centralized Wikipedia search utility with dual search strategy (#142)
- Combines geosearch and text search for better Wikipedia article discovery
- Migrated 8 files to use new shared module, removing ~600 lines of duplicate code
- Added place context map modal to trip visit analysis (#139)
- Map shows place marker and location pings that contributed to the match
- Includes ruler measurement tool, auto-fit bounds, and ping tooltips with details
- Added "Consider Also" suggestions feature to backfill analysis (#134)
- Added 4-tab interface for backfill modal: Confirmed, Consider Also, Stale, Existing
- Added cross-tier evidence logic to catch near-miss visits while filtering GPS noise
- Added SuggestedVisitDto with tier hit counts and suggestion reasons
- Added VisitedSuggestionMaxRadiusMultiplier setting (default 50×, configurable 2-100×)
- Added derived suggestion tier properties (Tier 1-3 radii and hit requirements)
- Added Source property to PlaceVisitEvent to track visit origin (realtime, backfill, backfill-user-confirmed)
- Added user check-in detection as strong signal for suggestions
- Added admin settings UI for suggestion multiplier with derived tier info panel
- Added unique index on PlaceVisitEvents (UserId, PlaceId, Date) to prevent duplicates at DB level
- Added chunking for batched spatial queries when places > 10,000 (PostgreSQL parameter limit)
- Added CancellationToken propagation to individual place analysis queries
- Added frontend validation for date range (fromDate must be ≤ toDate)
- Fixed potential KeyNotFoundException with TryGetValue pattern for region lookups

### 2026-01-21
- Added Visit Backfill feature to analyze location history and create visit records (#104)
- Added backfill preview with new visits, stale visits, and existing visits sections
- Added confidence scoring based on location count and proximity
- Added stale visit detection (place deleted/moved beyond radius)
- Added manual visit deletion with checkboxes in existing visits
- Added select/deselect all functionality for visit selections
- Added action summary showing what will happen on Apply
- Added Clear All Visits option in trip dropdown menu
- Added navigation from Visit to underlying Location records (#127)
- Added Relevant Locations card on Visit/Edit page
- Added Locations column with lazy-loaded counts in Visit Index
- Added visit notification cooldown setting to reduce SSE spam (#128)
- Fixed duplicate visit prevention with timezone-aware date comparison
- Fixed duplicate detection to check by PlaceNameSnapshot in addition to PlaceId
- Fixed settings persistence for cooldown and rate limit settings (#128)

### 2026-01-20
- Added location metadata fields: accuracy, speed, altitude, heading, source (#121)
- Added import deduplication to prevent duplicate location entries (#121)
- Added metadata support to all location exporters (GeoJSON, CSV, GPX, KML)
- Added metadata parsing to GPX, KML, GeoJSON, and CSV importers
- Added capture metadata display to Location Edit view
- Added test coverage for metadata parsing and deduplication boundaries (#124)
- Fixed Source field extraction in GeoJSON and CSV parsers
- Removed location timestamp unique index that caused import failures (#125)

### 2026-01-19
- Added inline activity view/edit mode for location modals and tables
- Added table activity editing with preselected activity values
- Added cookie-auth fallback for location activity updates
- Added admin tile provider settings with presets, custom templates, and API key support
- Added tile provider validation and cache purge on provider change
- Added dynamic map attribution from the active tile provider
- Added tile request rate limiting for anonymous users (configurable, default 500/min per IP)
- Added X-Forwarded-For support for correct IP detection behind reverse proxies
- Added tile coordinate validation (z: 0-22, x/y: 0 to 2^z-1)
- Fixed XSS vulnerability in tile provider attribution via HTML sanitization (#115)
- Fixed race condition in tile cache size tracking with Interlocked operations (#115)
- Fixed API key exposure in tile service logs via URL redaction (#115)
- Fixed X-Forwarded-For spoofing by only trusting header from localhost/private IPs (#115)
- Fixed race condition in rate limiter with atomic ConcurrentDictionary operations (#115)
- Fixed rate limiter TOCTOU on window reset with CompareExchange (#115)
- Fixed tile cache lock not being shared across scoped service instances (#115)
- Fixed tile cache size not initialized from database on startup (#115)
- Fixed file read race condition after CacheTileAsync (#115)
- Fixed synchronous DB query in GetLruCachedInMbFilesAsync (#115)
- Fixed group map selection filters to honor Show/Hide All and historical visibility (#117)
- Security: Added HtmlSanitizer for safe attribution rendering
- Security: Added CSRF protection to cache deletion endpoints (#115)
- Security: Added anti-forgery tokens to cache deletion AJAX calls (#115)

### 2026-01-17
- Added CHANGELOG.md

### 2026-01-14
- Fixed popup dark theme styling
- Fixed API endpoint DTO responses (#101, #102)

### 2026-01-11
- Added location idempotency keys for duplicate prevention
- Fixed area notes layout stretch

### 2026-01-10
- Added GPS accuracy threshold filter for location logging
- Added PUT endpoint for updating trip areas
- Expanded admin threshold options (time and distance)
- Fixed GPS accuracy threshold persistence (default now 50m)
- Fixed duplicate location markers from race conditions (#93)
- Moved threshold display to User Settings page (#85)

### 2026-01-03
- Reduced check-in rate limit from 30s to 10s

### 2026-01-01
- Added user display name in navigation
- Fixed groups marker popup showing wrong user
- Fixed dark theme QR code readability for 2FA

## 0.9

### 2025-12-31
- Exposed accuracy and speed properties in location views
- Improved marker clustering (exclude live/latest markers)
- Fixed dark theme inconsistencies across multiple views
- Fixed live-to-latest marker transition

### 2025-12-30
- Added API token hashing for secure storage
- Added account lockout to prevent brute-force attacks
- Fixed hashed token authentication for mobile
- Added secrets management via systemd environment variables

### 2025-12-28
- Added real-time job status updates via SSE
- Added job control panel (pause/resume/cancel)
- Added mobile visits recent endpoint for background polling
- Added 3-minute threshold option in admin settings
- Fixed orphan visit cleanup

### 2025-12-27
- Added Visit management feature
- Added visit started SSE notifications
- Fixed visit search case sensitivity
- Fixed visit image sizing and marker size

## 0.8

### 2025-12-21
- Added trip Areas feature with notes and images
- Added route progress tracking

### 2025-12-14
- Added trip Places with route segments
- Added drag-to-reorder for places

### 2025-12-07
- Added trip creation and basic editing
- Added trip privacy controls (public/private)

## 0.7

### 2025-11-23
- Added location clustering for performance
- Added cluster statistics modal

### 2025-11-16
- Added dark theme support
- Added theme toggle in user settings

### 2025-11-09
- Added location search with filters
- Added date range filtering

## 0.6

### 2025-10-26
- Added Google Timeline JSON import
- Added location export (JSON)

### 2025-10-19
- Added reverse geocoding for locations
- Added location editing

### 2025-10-12
- Added hidden areas feature for privacy

## 0.5

### 2025-09-28
- Added Groups feature for sharing locations
- Added group invitations

### 2025-09-14
- Added live location tracking via SSE
- Added latest location marker

## 0.4

### 2025-08-31
- Added public timeline sharing
- Added embeddable timeline widget

### 2025-08-17
- Added user statistics dashboard

## 0.3

### 2025-07-26
- Added API token management
- Added mobile app authentication

### 2025-07-12
- Added location logging API endpoint
- Added distance and time thresholds

## 0.2

### 2025-06-21
- Added user registration and login
- Added two-factor authentication

### 2025-06-07
- Added basic map view with OpenStreetMap tiles
- Added tile caching for fair use

## 0.1

### 2025-05-24
- Added location display on map
- Added location CRUD operations

### 2025-05-03
- Initial project setup
- Basic ASP.NET Core MVC structure
