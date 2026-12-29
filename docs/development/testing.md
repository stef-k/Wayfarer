---
title: Testing
---

# Testing

Prove each requirement at the lowest reliable seam. A focused service/controller/client test is preferable to a browser workflow when it owns the behavior directly; PostgreSQL and browser evidence are added when the requirement actually crosses those boundaries.

Repository merge/review policy is owned by [AGENTS.md](../../AGENTS.md). This page describes evidence and commands, not the implementation workflow.

## Focused .NET tests

The main test project is `tests/Wayfarer.Tests/Wayfarer.Tests.csproj`. Start with a class/name filter that exercises the changed owner, then broaden only as needed.

An ordinary non-browser run is:

~~~sh
dotnet test tests/Wayfarer.Tests/Wayfarer.Tests.csproj --filter 'Category!=RequiresSpatialite&Category!=RequiresPlaywright'
~~~

Tests that opt into PostgreSQL may still skip when the guarded database is not attached. A skip is evidence that the prerequisite was unavailable to that process, not evidence that the behavior passed.

Mocked/InMemory/controller tests prove their own seam. They do not automatically prove PostgreSQL constraints, transactions, migrations or PostGIS behavior.

## Qualified host for ordinary CI

The repository-root `global.json` selects the latest installed stable .NET 10 SDK
at or above 10.0.100, including newer minor, feature-band and servicing versions.
It excludes previews and other majors; installing .NET 10 with setup-dotnet alone
does not constrain CLI selection on a host with multiple SDKs. Run `dotnet --version`
and `dotnet --list-sdks` from the checkout to record effective selection and availability.
Ordinary CLI invocation from nested tool directories inherits this selection.
Temporary source clones retain the file. Docker admits it explicitly and copies it
before restore. Application target frameworks, runtime requirements and image pins
remain separate authorities.

The ordinary test job and AMD64 application-image/operator host use `ubuntu-24.04`,
matching the maintained Noble history globalization profile. Keep host execution
explicit: `ubuntu-latest` can change its distribution and ICU independently of the
selected .NET SDK. Container image pins do not control host-executed tests or probes.
Other jobs that do not execute history code need no new platform pin.

After building, CI runs the existing history-qualification regression before the
ordinary suite. A failure reports the actual runtime, package identities and ICU
sort/normalization facts, preventing a long cascade of failed writes. This checks
the existing production contract; it adds no runtime gate or relaxed profile.
New host profiles require the established compatibility qualification described in
[History preparation](../maintainer/history-preparation.md), not an allowlist bypass.

## Native rich Notes editors (W1–W3)

`npm run test:rich-notes` uses the installed, version-matched Playwright Chromium
for native Tiptap commands in a real DOM without an application host. It checks
independent text/link/image/style facts, selection/marks, native paste/list commands,
Remove formatting, unchanged input and undo. It is separate from the ordinary
Node-only `test:client` selection; provision Chromium using the existing browser
instructions below. `test:client` continues to own protected-form save/recovery.

Run the single mounted W1 smoke with the existing managed supervisor:

~~~sh
npm run test:e2e:shared-layout -- --grep 'Location Tiptap toolbar'
~~~

It creates run-owned Location data, uses actual toolbar/dialog/typing and the real
secure proxy against `https://httpbin.org/image/png`, then verifies canonical saved
references and standard font CSS from actual server publication. This focused
integration smoke needs outbound server HTTPS to that public image. It does not
mock the proxy or turn an unavailable origin into a product failure.

Vite builds seven entries under `wwwroot/vite/trip-editor` for the Trip Editor,
My Trips recovery, viewer sharing, Location notes (create, edit and bulk edit)
and Visit notes editing. Razor uses `ViteAssets.Read` for each entry and its
transitive CSS. The build base must match `/vite/trip-editor/` so lazy imports
and their preloads also use the public origin and published path.

After `npm ci`, run `npm run build` and then `npm run smoke:trip-editor:assets:built`.
The built smoke uses the project's pinned Playwright CLI to install or reuse
the matching Chromium headless shell in the Playwright cache (honoring
`PLAYWRIGHT_BROWSERS_PATH`). Install the browser's system libraries beforehand.
A cold cache needs download access. To check another build, append
`-- --build-output=/path/to/trip-editor` to the smoke command.

The smoke checks all seven static and dynamic file graphs on disk. It also
executes the editor entry in Chromium on an intercepted nested HTTPS route,
checking actual script and stylesheet requests against the manifest without
a database or application server.

For authenticated qualification, configure the [browser prerequisites](#browser-and-playwright-evidence)
and generate global assets with `dotnet frontend build`. Run
`npm run smoke:trip-editor:assets:dev` without built Vite output. Check hot reload
in a retained development tab by changing and restoring a style without reloading.
Stop Vite on port 5173 before `npm run smoke:trip-editor:assets:published`, which
builds and serves a fresh Release publication. Both smokes are read-only.
Verify saves separately on a disposable shared-layout Trip, reopening in a new
authenticated context and verifying receipt cleanup.
See [Notes reconciliation](rich-notes.md) for inventory and ownership.

W2's focused native DOM selection uses actual compiled Vue components, forms,
feature draft owners and Vue scheduling. Only HTTP, geography and unrelated
confirmation UI are substituted. No alternative editor model or normalizer is used:

~~~sh
node --test tests/editor/consumerNotes.test.mjs tests/editor/razorNotes.test.mjs tests/editor/notesRendering.test.mjs
npm run test:e2e:shared-layout -- --grep 'Trip Tiptap Vue interaction'
~~~

The component checks connect real emissions to Trip metadata, Region, Place, Area
and Segment requests. They cover untouched input, delayed acknowledgement/newer
input, refresh, edited empty, explicit reset (including unchanged-value reset with
pending redo), prop echoes, two editor instances, dialogs and disposal/remount.
Ordinary Razor entry tests own hidden-field submission/validation retention and
bulk operation selection. Existing controller tests retain bulk filtering and
Apply-time execution authority; the editor never freezes preview counts or adds
retry/receipt semantics. `RichNotesImportExportTests` owns existing native transport
normalization for all five Trip Notes fields. Display helpers and shipped passive
CSS cover standard formatting and proxied images without
read-only editor instances.

The hosted Vue smoke is one typing/toolbar/dialog/save/reload journey against a
run-owned Trip. Native engine command/transfer/security cases remain in W1's
`richNotes.test.mjs`; reuse accepted evidence after comparing its production source,
rather than repeating its matrix for each consumer. Earlier hosted Quill parity
and terminal-DOM matrices were replaced by the native component/owner checks and
this smoke. Historical-list edited parity and Quill artificial continuation-line
structure are superseded; native keyboard continuation remains supported. Other
journeys use semantic controls and native HTML expectations; updating their
selectors is not fresh evidence that those broader journeys ran.

`RichNotesEditor.vue` keeps its public props, v-model event and `focusEditor` method.
Each mount owns a native document/history and uniquely labelled URL dialog. Echoes
acknowledge emitted values without replacing the live document. Distinct owner
values explicitly adopt into the engine. Owner reset/session identities key only
the Notes child, retiring its history even when the displayed Notes value is
already equal after Undo. HTTP, nullable originals, immutable attempts, drafts,
conflicts and unknown outcomes stay in the existing owners. Location Create and
Visit Edit remain ordinary MVC forms; Bulk's editor Clear remains separate from
ClearNotes. Images use the shared canonical URL/proxy policy; failed previews
retain their URL and report feedback. Remove formatting keeps links/images/text.
Older formatting may require manual adjustment after deliberate editing; mount,
focus and unrelated field saves do not author Notes. Ordinary MVC normalization
still applies at the server's published-input boundary.

## Coverage reports

From the checkout, use Python 3.12+ and the installed .NET SDK:

~~~sh
python3 tools/coverage_report.py
~~~

On Windows, use `python tools/coverage_report.py`. The utility restores the pinned
.NET tools, builds Debug tests, runs ordinary tests with `coverlet.runsettings`,
and consumes exactly one valid Cobertura XML to generate a nonempty HTML report.
Spatialite, Chromium and privileged setup selections remain separate.

Open the printed `coverage-report/<GUID>/index.html`. Each invocation creates the
same fresh lowercase GUID child beneath the report and test-results roots. It
removes only current-run results and, on failure, its own partial report. Earlier
reports survive failure; after a validated success, only ordinary GUID report
siblings are pruned. Unknown files and linked/reparse trees are preserved. Links
in any artifact ancestor or descendant and replacement directories fail closed.
Cleanup errors are reported separately and never replace a primary tool exit code.
The CLI accepts no caller-selected output or deletion paths.

## PostgreSQL and PostGIS tests

Maintainer/guarded relational evidence uses PostgreSQL 18 with PostGIS and the dedicated persistent database named exactly `wayfarer_import_tests`. Attach it with `WAYFARER_TEST_POSTGRES_CONNECTION`.

If that connection is configured, the connected server must report PostgreSQL major 18. An unsupported configured major fails the guarded prerequisite rather than counting as relational evidence. An absent connection retains the opt-in skip behavior.

In GitHub Actions, the existing ordinary Release invocation always receives this
connection when `run_dotnet=true`. Its native service uses the upstream Debian
[`postgis/postgis:18-3.6`](https://hub.docker.com/r/postgis/postgis) image, pinned by
digest in `tests.yml`. The workflow checks healthy TCP readiness, the exact database
name, PostgreSQL major 18, PostGIS 3.6 and the administrative permissions the existing
extension/migration fixtures need. Fixtures apply the current migrations themselves.
The job also installs `postgresql-client-18` from PostgreSQL's signed Ubuntu apt
repository and selects its binaries ahead of the runner defaults. The prerequisite
check verifies and reports both client versions: the existing CLI database-copy test
needs host `pg_dump`/`pg_restore` compatible with server major 18.
The fixed `wayfarer_ci` superuser uses password-free trust only in this disposable
service, with the host port bound to `127.0.0.1`; no password enters initialization
logs, application configuration or artifacts. Never reuse this authentication setup
for a persistent database.

The same ordinary test discovery and Spatialite/Playwright/root exclusions apply;
there is no relational test-name allowlist or fixed count. The
`ordinary-test-results` artifact retains `ordinary.trx`, including pass/skip details.
A missing result or a skipped result whose reason mentions PostgreSQL, PostGIS or
the guarded database fails the job. Unrelated intentional skips remain permitted.
After the run, read-only checks reject leaked `wayfarer_migration_tests_*` databases
and fixture-owned users, and report the applied migration count. They never widen
fixture cleanup authority.

When `run_dotnet=false`, the native service's image expression resolves to an empty
string, so GitHub starts no PostgreSQL service. Documentation-only PRs still run
classification and Code Guard. PostgreSQL adds no recurring image, Compose,
operator, recovery or ARM64 qualification; editing the workflow itself retains the
existing one-time broad gate self-qualification. Measure the hosted `Initialize
containers`, `Run ordinary tests`, `test` job and complete workflow durations when
changing this wiring; these distinguish database startup and suite cost from the
separate broad qualification. Stop for a maintainer decision if ordinary CI adds
over roughly eight minutes or threatens its existing 30-minute job timeout.

Never point guarded fixtures at the normal `wayfarer` development database or at production. The fixtures validate the database name and use separate disposable schemas/databases where a test requires destructive migration ownership.

On Linux/WSL, reuse a privately stored connection rather than creating a database
for each agent, checkout or browser run. The conventional workstation location is
`~/.config/wayfarer/test-postgres.env`, owned by the developer with mode `0600`
inside a private directory. Its contents export the existing guarded variable:

~~~sh
export WAYFARER_TEST_POSTGRES_CONNECTION='Host=127.0.0.1;Port=5432;Database=wayfarer_import_tests;Username=wayfarer_tests;Password=...'
~~~

Keep the actual secret outside Git, logs and handoffs. Before provisioning, inspect
the current environment and this private file without printing their values. Load
the same connection in every checkout and installer/test process that needs it:

~~~sh
source ~/.config/wayfarer/test-postgres.env
umask 022
dotnet test tests/Wayfarer.Tests/Wayfarer.Tests.csproj --filter 'Category!=RequiresSpatialite&Category!=RequiresPlaywright'
~~~

Use `umask 022` for ordinary Linux checks: the release-bundle fixtures intentionally
reject group-writable payload directories. A workstation shell inheriting `0002`
otherwise creates unsafe fixture directories before product validation starts;
retain that failure separately and rerun with the normal non-writable-group mode.
Do not weaken the release validator or its assertions.

The configured Linux workstation reuses the existing PostgreSQL 18 system cluster
(`18/main`) on `127.0.0.1:5432`, with PostGIS, citext and pg_trgm. There is one
permanent Wayfarer test database, `wayfarer_import_tests`, and one private connection
file. Do not create another cluster, service or permanent project test database for
an agent, checkout or test run.

The existing `wayfarer_tests` role has administrative rights on this
development-only server. Migration and protected-mutation fixtures
need those rights to create temporary databases and install untrusted PostGIS;
`CREATEDB` alone is insufficient. Do not use this role for the application or grant
these rights on a shared/production server. Reload the private connection in
processes that previously sourced another port.

Ordinary tests reuse `wayfarer_import_tests` and remove their own rows. Destructive
migration fixtures create `wayfarer_migration_tests_*` databases on the same test
server, share them at their existing class/collection scope and automatically drop
only their owned database, including after initialization failure. These temporary
databases are permitted; leaving a duplicate database behind is not. After a run,
check for leaked `wayfarer_migration_tests_*` databases. Do not remove a database
owned by another active run. Preserve the existing system service, private
connection and permanent database when cleaning an agent's disposable resources.

For a new workstation, inspect existing services and private configuration first.
A missing environment variable alone does not authorize a new cluster or password
reset. If fresh-PostGIS permissions are genuinely missing, ask the developer to
configure the existing development role; do not provision a second instance as a
workaround. Do not weaken fixture guards or skip the affected checks to conceal an
incomplete prerequisite. On Windows, the same guarded variable can be stored at
user scope and copied into the current test process.

Build the intended source under its admitted runtime, then use its existing offline
`database migrate` and `database seed` commands with
`ConnectionStrings__DefaultConnection` set to the guarded connection. These maintain
EF/Quartz, history generations and reference ActivityTypes without starting a host
or creating the legacy administrator. Confirm `history-data status both` reports
both generations Qualified and Ready before managed browser execution. The existing
supervisor owns per-run accounts, private keys/storage, host and cleanup; do not
replace it with a second fixture or manual login. Keep this persistent database,
private connection and reusable Playwright cache when removing disposable runs.

Use relational tests when the claim depends on migrations, Npgsql/PostGIS translation, database constraints, transactions, concurrent writers or persisted workflow state.

Receipt cleanup is tested through `LocationMutationCleanupJob.Execute`, including
fresh/partial Quartz data, the persisted continuation, busy-owner deferral,
retention eligibility, cancellation and the bounded follow-up trigger. Service-only
checks cannot establish that fresh job registration reaches cleanup. Run the
`LocationMutationPostgresTests` cleanup cases with the guarded connection above.

`EditorAndWarmup_PreserveMultiChildGraphWithSnapshotSplitQueries` exercises the real
editor endpoint and cache job with multiple Regions, Places, Areas, Segments,
Waypoints and tags. It checks complete content, a committed child edit between
snapshot queries, bounded collection queries and snapshot release before external
image fetches. Editor reads reuse their existing RepeatableRead transaction;
cache warmup captures under RepeatableRead and disposes it before network work.
The Segment creation reread splits inside its existing Serializable transaction.
Other mutation graph loaders deliberately retain one-statement originals without
adding read transactions; Area's single nested collection path grows linearly.
No global query-splitting default or warning suppression is used. Single-query
Segment mutation loaders still have join-amplification cost on large Trips; this
choice preserves their current consistency/authority boundary, not a broad
performance qualification. Internal request cancellation remains a server error;
the middleware tests separately prove aborted requests and managed-import ownership.

Historical migration tests may use one outer transaction for rollback isolation.
In that transaction, reapply only the migration being qualified: unrelated later
migrations can retain `ON COMMIT DROP` temporary tables until the outer transaction
ends. Check repaired historical data at the target revision, then upgrade to the
current schema before exercising current controllers and services. In the shared
migration fixture, compare audits before and after the operation instead of assuming
unrelated scenarios leave the entire audit table empty.

`HistoryQueryPlanPostgresTests` records natural production plans before test-local
planner controls. A small fixture may legitimately choose an owner index or a
sequential scan for rare text, including while bulk-preparation entries remain in
GIN's pending list. Text eligibility therefore checks the exact production LIKE
clause and parameter independently, after fixture-only GIN maintenance, and requires
the intended valid/ready index with one candidate plus the full query's expected ID.
Time/geometry paths and no-spill checks remain separate. This is bounded database
design evidence, not a production planner setting or renewed scale qualification.

### Location-import generation and recovery evidence

`LocationImportQuartzPostgresTests` exercises persisted historical job rejection,
bounded projection repair and the real worker across scheduler reconstruction.
`RealWorker51Rows_InterruptedAfter50_ReconstructsAndResumesWithoutStaleWrites`
commits 50 rows and their checkpoint, interrupts Quartz through the existing batch
observer, reconstructs the worker/scheduler graph and resumes in a new generation.
It verifies 51 distinct committed identifiers, checkpoint 51, zero duplicate skips
and no writes by the previous generation. This is controlled interruption evidence;
it does not qualify a hard process kill.

The compatibility `ProcessImport` contract requires an explicit epoch. Missing,
invalid or identity-conflicting Quartz payloads cannot enter the worker or lifecycle.
Current job keys must match both payload numbers; recognized historical one-number
keys must match the import ID and still supply an explicit epoch. Explicit zero
authorizes only durable zero. `LocationImportBoundedPostgresTests` covers rejection
through both worker entry points and preservation of transactional deduplication/savepoints.

The same PostgreSQL fixture covers legacy checkpoint compatibility through the real
worker, `LocationImportJob` and fenced terminal convergence. A saved total/checkpoint
of 51/50 against 50 newly yielded records fails without changing progress or history,
including on repeated Start. A new checkpoint-zero import recovers the missing valid
UUID and preserves earlier owner edits; a matching nonzero checkpoint still resumes.
Missing/unusable totals and checkpoints beyond the new count also fail closed.

`CorruptTriggerLink_ReconcilesTwiceAndRealWorkerCompletes` first asserts a persisted
wrong link, repairs it with and without an existing current job, verifies idempotence
and completes through the real worker. Replacement preserves even a non-durable
unrelated job that would be deleted by removing its last trigger. Reconciliation
verifies job identity/payload and the trigger link before clearing pending intent;
`FailedOrUnverifiedTriggerRepair_RemainsPendingAndRetries` covers repair failure,
ineffective replacement and successful retry at the lifecycle contract seam.

## Client and frontend checks

`package.json` owns the current frontend commands:

~~~sh
npm run typecheck
npm run test:client
npm run build
~~~

`npm run typecheck` checks the Vue/TypeScript client, `npm run test:client` runs the Node client tests, and `npm run build` produces the Vite Trip Editor assets. Run the narrower named client scripts when they are the exact owner of a change.

MvcFrontendKit/Razor asset changes may also require:

~~~sh
dotnet tool restore
dotnet frontend build
~~~

## Browser and Playwright evidence

Wayfarer has both .NET Playwright capture tests and JavaScript Playwright user-journey tests. Before declaring Chromium unavailable, check the established Playwright cache/install path and the version-coupled installation command in the built .NET application. The in-app browser, when available, is not the only supported browser path.

The #939 update keeps `Microsoft.Playwright`, `@playwright/test`, `playwright`
and `playwright-core` at **1.64.1** (previously 1.63.0). Both package metadata
files select Chrome for Testing and headless shell **156.0.8078.4**, revision
**1248** (previously 153.0.8010.12 / 1243), and FFmpeg **1013** (previously 1011).
The npm runner is pinned exactly so its browser family stays aligned with .NET.
Node 24 and .NET 10 remain the development prerequisites.

Production PDF, map and thumbnail captures use the application's published .NET
driver and provisioned browser. npm supplies test journeys and asset smokes; its
installation does not provision a deployed application. They may share a local
cache only when their generated metadata matches. Retain older release caches
when still needed; do not rename a revision directory or substitute system Chrome.

A typical .NET Playwright prerequisite after a Release build is:

~~~sh
dotnet build tests/Wayfarer.Tests/Wayfarer.Tests.csproj -c Release
bash deployment/check-trust.sh --node
export PLAYWRIGHT_NODEJS_PATH="$(command -v node)"
dotnet tests/Wayfarer.Tests/bin/Release/net10.0/Wayfarer.dll playwright install chromium
~~~

The explicit `playwright` command calls the
[documented Playwright .NET API](https://playwright.dev/dotnet/docs/browsers#install-browsers-via-api)
from the same package as the application/tests, returns its exit status, and exits
before web startup, configuration, database access or logging. For an installation
preview append `--dry-run`; for Linux OS libraries use
`sudo dotnet tests/Wayfarer.Tests/bin/Release/net10.0/Wayfarer.dll playwright install-deps chromium`.
`install --with-deps chromium` combines both steps when run with the required
privileges. Set `PLAYWRIGHT_BROWSERS_PATH` to the same directory for installation
and test execution if using a private cache; otherwise Playwright uses its normal
per-user cache. Windows uses the same `dotnet` command from Command Prompt.
No PowerShell installation is required. Any vendor-generated `.ps1` is unused.

CI validates exactly one generated `browsers.json` and numeric Chromium revision
with `tools/playwright_metadata.py`. The browser cache key includes runner OS,
architecture and revision. For published Linux capture checks set
`WAYFARER_TEST_PUBLISH_DIRECTORY` to the release publish, load the guarded
PostgreSQL connection and set `WAYFARER_TEST_ARTIFACT_DIRECTORY` to a private
output directory. Run `dotnet test tests/Wayfarer.Tests -c Release --filter FullyQualifiedName~PublishedReadOnlyRuntimeTests`
as a non-root user and confirm execution. Inspect the orange triangle and red
marker in `public.jpg` and the blue overview in `owner.pdf` (Cobalt Route 681).
Keep host logs private. Capture success alone cannot establish renderer isolation.
For native ARM64 requalification see [#681](https://github.com/stef-k/Wayfarer/issues/681)
and the [native prerequisites](../self-hosting/native-manual.md#native-linux-arm64-sandbox).

Python coverage/browser filesystem tests and Node cleanup tests run on Linux
and Windows:

~~~sh
python3 -B -m unittest discover -s tools/tests -v
npm run test:cleanup:safety
~~~

For JavaScript Playwright:

~~~sh
npm ci
bash deployment/check-trust.sh --node
npx --no-install playwright install chromium
~~~

Run both matching installers after this update, using the same
`PLAYWRIGHT_BROWSERS_PATH` for installation and execution. The existing CI key
automatically changes to revision 1248 through generated .NET metadata; no cache
override or eviction is needed. Linux OS libraries still come from
`install-deps chromium`. Application images must be rebuilt with their published
CLI; a test-browser cache is not shipped runtime evidence.

Managed browser journeys use one Python supervisor (Python 3.12+ on Linux/WSL or
Windows), the guarded PG18 connection above, Node/npm and installed Chromium:

~~~sh
npm run test:e2e:shared-layout
npm run test:e2e:shared-layout -- --grep 'connect apps'
npm run test:e2e:shared-layout -- --headed --grep 'Batch 4 Layout B'
npm run test:e2e:waypoint
python3 -B -m unittest discover -s tools/tests -v
~~~

Load the persistent connection with `source ~/.config/wayfarer/test-postgres.env`
and use Node 24 (`nvm use`) before invoking the runner. `--headed` is a supported
supervisor option forwarded only as Playwright's fixed headed switch; omitting it
keeps ordinary headless operation. On Linux, headed execution requires a working
X11 `DISPLAY` (the maintained workstation uses `:0`). The Batch 4 native-zoom
observation also needs `xdotool` and its `libxdo` dependency on the library path;
`WAYFARER_NATIVE_KEYBOARD_TOOL` can select an installed executable. It verifies
the visible window's ancestry against the current Playwright worker before
targeting that exact window. CSS zoom and device emulation do not qualify native
browser zoom. Check `python3 -B tools/browser_e2e.py --help`, the selected display,
and pinned Chromium launch/open/close before application/database provisioning
when repairing browser prerequisites.

The supervisor copies source/build output into a private UUID temporary root,
verifies the effective application connection, prepares the maintained schema,
and records exact fixture IDs before inserting missing Identity prerequisites.
Existing ActivityTypes are required. It seeds a run-owned User and public sample
Trip for shared-layout; token replacement affects that User only. Human credentials
and `.local/manual-verification.md` are never used by the managed mutation profile.
All four Storage roots and legacy caches are private to the run. The selected
Data Protection ring is copied into private storage with its stable application
identity; existing keys and protected credentials must remain readable. The
maintainer's key ring is never written by the managed host.

Shared-layout retains a Development HTTPS host on 7150 (an installed .NET
development certificate is required) and its owned Vite server on 5173. Both ports
must be free. Waypoint retains a published Production host and the historical
two-spec aggregate/route-work selection with real C# provider rereads. Runs use
one worker and zero retries. Playwright owns assertions and browser installation;
reusable Chromium caches stay outside disposable roots.

For shared-layout, keep the run UUID and manifest together. Stop and reap the
managed host before running `cleanup-layout` and `verify-cleanup-layout`.
Do not share this database with another running scheduler. Cleanup removes only
the owned Trip's pending CacheWarmup pair in the fixture transaction. A fired
entry, inconsistent link or uncertain ownership requires inspection of the
retained run before retrying. Never clear a scheduler group to recover a run.

Python stops and reaps its owned host, Node/browser and helper children, verifies
endpoint release, runs fixture cleanup and a separate verification, then deletes
only its exact owned root. Cancellation uses the same finalizer. Primary failure
status is preserved if cleanup also fails. Unproved ownership retains marked
residue; no stale process/root is adopted. On Linux only, final removal accepts
the exact CLR debug FIFOs and diagnostic socket directly in that root's `TempRoot`
for retained children whose stop/reap completed. Names must match their same-boot
PID/start token, including Linux's byte-limited socket path; an occupied/reused
PID, wrong type/owner, shared inode, link or other special file is refused.
The default filesystem checks remain ordinary-only, and JSON evidence never grants
deletion authority. Private failed-run logs are retained
under `.local/browser-e2e/<run UUID>`. Managed traces/videos and shared-layout
automatic failure screenshots are disabled because pairing/typing can reveal
credentials; the existing safe post-hide screenshot remains local.
Unexpected supervisor errors include frame filenames, line numbers and function
names on stderr and in private `supervisor.log` diagnostics. Exception values,
source lines, directory paths and local variables are omitted.
Diagnostic file writes require verified root ownership and pinned directory/file
descriptors, rejecting links and replaced targets. Unsafe storage or platforms
without descriptor-relative, no-follow opens (including Windows) use sanitized
stderr only and report the retention failure without interrupting cleanup.
Diagnostic appends verify the root/marker and pinned log, without traversing
unrelated active IPC; recursive deletion retains all special-file checks.
Linux roots use `wf-<full UUID>`: under `/tmp`, the pinned Chromium singleton
socket pathname is 98 bytes against the 107-byte payload limit. The supervisor
checks encoded byte length before creating the root and refuses an overlong OS
temporary-directory prefix. Detached unproved helpers never acquire signaling
authority: cleanup stops pinned writers first and waits briefly for helpers to
exit naturally. Remaining unproved live writers still retain the entire root.
Terminal inspection may discover a proved TERM-time helper after an earlier
liveness check. A final liveness barrier retains handles and the root until that
writer exits; `closed` never grants removal while a newly retained writer lives.
The focused tooling regression uses the real process/root owners and synchronizes
only the fork timing. It also verifies safe removal after natural helper exit.

`npm run test:e2e:trip-editor` remains the externally attached mode. The distinct
Lifecycle spec's real database outage requires an independently owned disposable
server; it is outside the managed waypoint selection. Never point its stop controls
at the maintained PG18 service. Coverage reporting remains separate from the
managed browser supervisor.

Keep browser proof bounded: normally one critical happy-path smoke and, only when risk warrants it, one focused negative/race observation. Do not reproduce every role, lifecycle, viewport, provider or persistence permutation in one browser workflow when lower seams already own them.

A browser fixture, locator, port, cache or setup failure is infrastructure evidence, not automatically a product defect. Diagnose the prerequisite and allow at most a bounded rerun. If browser evidence remains unavailable, report that honestly rather than calling it a pass.

## CI classifier

`tools/ci/application_image_scope.py` classifies the exact PR base/head diff into evidence-owner domains. Current domains include `dotnet`, `playwright`, `frontend`, `cleanup_safety`, `release_tooling`, `app_image`, `db_compose`, `operator`, `recovery`, `update` and `arm64`; some domains add explicit execution prerequisites for others.

The classifier is path-owner based and fail-broad when it cannot obtain a valid exact diff. Inspect a real diff locally with full SHAs:

~~~sh
python3 -B tools/ci/application_image_scope.py --base <full-base-sha> --head <full-head-sha>
~~~

Ordinary Markdown documentation has no product evidence owner (except executable release inputs such as the changelog/release installer documentation), so a documentation-only PR should take the cheap CI path. If a docs-only diff unexpectedly selects product .NET/frontend/browser/image/Compose qualification, diagnose the changed path/classifier result instead of accepting unrelated expensive work.

The gate checks conditional outcomes and execution prerequisites independently.
Playwright requires .NET. Update requires recovery, operator, DB Compose and
application image in sequence. ARM64 requires a native image. Standalone Rust
validation follows helper ownership while application builds retain the toolchain.
Replacement and historical Planning have separate selectors. The refresh output
identifies [release qualification](../maintainer/qualification.md) work even
when CI deliberately skips native ingress. Program.cs registers the ingress
middleware. It and the shared writer guards require both witnesses.

Both managed journeys sign in before and after the update. They also reuse the
old cookie to require HTTP 200 from `/Admin/Users`. LifecycleCli and Program
share the Identity password policy and DataProtectionAuthority. The latter
registers TripMetadataProofs for TripLifecycleWebController and persists the
keys that protect the login cookie. Both selectors therefore cover these
registrations, the user store, Login form and page model, IdentityAttemptAdmission,
ActiveAccountCookie, MVC admission, UsersController and the server-rendered
Index, user list and layout. The curl probes skip client scripts, password
recovery and unrelated Admin pages.

The Web replacement exercises TripImportController and TripCompositionController
legacy routes, TripMetadataReceiptRoutes cookie authority, the Create form
and the committed Trip and Region. Those direct Web inputs select native
replacement on both architectures independently of the historical Planning
PATCH. The replacement issues a permit, writes the Trip and looks up the
receipt after discarding the write response. Existing controller, dispatch
and receipt directories retain their broader coverage. Refresh alone cannot
satisfy that gate.

The local managed workflow runs the published bridge even for an ordinary
release predecessor when replacement regression was selected. In that case
the v1.9.22 regression and the actual installed-owner inspection remain
separate. Historical Planning starts at pinned v1.9.23. Its v1.9.24 target
uses HEAD while the fixture version is current, then the pinned historical
revision once the version advances. Sealing requires successful steps and actual joined operations.
A first Segment transition cannot use an inspection-only result.

The exact Git tree binds tracked paths, modes and blobs for release qualification. The Web SDK can
compile C# and publish JSON under docs, and embed resources even under tests
and tools. Native projects inherit build declarations under tools. Ordinary
root, deployment and docs Markdown has no shipped consumer. Native project
README files are unshipped SDK None items. The helper Docker allowlist excludes
its root README and VALIDATION files. Both stay cheap before native selection.
Keep shipped INSTALL.md, public wwwroot assets and executable changelog
checks with their actual consumers. Test-only sources
removed from product compilation do not affect managed behavior. Only the
literal version number is masked when classifying build declaration changes. Other Version.props edits affect
the imported build and select broad validation.

| Representative change | PR evidence and deferred work |
|---|---|
| Documentation, test-only dependency lock | Cheap checks for prose, .NET for the test lock. Neither changes shipped behavior. |
| Backend, embedded WebLocales | .NET and material refresh. Imported browser scripts also require frontend and Playwright. |
| Login page or cookie validator | .NET and refresh plus replacement and Planning on AMD64 and ARM64. DataProtectionAuthority also retains the update chain. |
| Trip shell creation | .NET and refresh plus replacement on both platforms. No historical Planning step. |
| Forgot Password or Admin Jobs controller | .NET and refresh without the managed pair. |
| npm lock | Frontend, cleanup safety, application image and ARM64. Refresh replacement before release. |
| Dockerfile or Docker context policy | Both native images and applicable release refresh. |
| Release tests | Release tooling without image builds. |
| Operator diagnostics | Operator with DB and image prerequisites. No automatic ingress pair. |
| Uninstall owner | Complete joined recovery and update journey. |
| Workflow or gate | All eleven domains and both native ingress campaigns. |

The ordinary Compose and restore lanes do not prove the standalone
`qualify_sse.py` reconnect or privileged `qualify_restore_daemon.py` restart
witnesses. Retain separate disposable-host results when those claims change.
Historical elapsed costs were 1m30s for frontend plus tooling (47693765258),
19m19s for ordinary application work (48098562141) and 48m21s for broad P1
(49095777104). These are examples, not budgets.

## Code Guard

The repository currently pins Agent Code Guard 0.5.1. Install that published version in an isolated environment such as pipx:

~~~sh
pipx install agent-code-guard==0.5.1
code-guard --version
code-guard doctor --json
~~~

`doctor` must report healthy installation, configuration, Git, skill and parser providers.

During development, inspect the changed scope:

~~~sh
code-guard . --changed-only --json --json-mode compact
~~~

Before completion, inspect the complete branch relative to `main`:

~~~sh
code-guard . --base-ref main --ci
~~~

`code-guard . --ci` without a base ref is a deliberate full-tree audit, not the normal branch check.

Interpret results rather than suppressing them:

- `PASS`: no blocking finding; normal exit 0.
- `REVIEW`: inspect every finding and either improve the change or record why the finding is acceptable. Normal mode exits 1; `--ci` keeps REVIEW visible but exits 0.
- `FAIL`: blocking finding, exit 2.
- `INCOMPLETE` or tool/configuration failure: evidence is incomplete and completion is blocked, exit 3.

`doctor` uses its own status contract: healthy 0, unhealthy 1, invocation/internal error 3. CI also runs the pinned Code Guard gate for documentation-only PRs.

Code Guard complements compilers, tests, linters, security analysis and review; it does not replace them.

## Packaged update, restore and removal qualification

The `application-image` job prepares a disposable target with
`tools/compose/qualify_update.py`, then runs the existing
`qualify_recovery.py --update-bundle` journey through setup, backup, failed
migration, stopped-DB reconciliation, lost acknowledgement, private postflight
failure, source restore, forward acceptance, target restore, uninstall,
reactivation, purge and fresh setup. Completion requires the final lifecycle
receipt and fixture cleanup; candidate preparation alone is not journey evidence.

The failed-migration fixture creates an empty application-owned table that
collides with the disposable target migration. It must observe the real PostgreSQL
duplicate-table error and a recorded nonzero helper exit while source migration
history remains unchanged. Keep the helper's image, command, environment, user,
mounts and other authority exactly as authorized. Changing its password-file
environment tests authority refusal and cannot represent recoverable migration
failure. The source archive retains the collision, so remove it only after the
actual source restore succeeds. The focused managed-update tests retain the
altered-environment refusal control for both helper kinds.

Retain historical failures and distinguish setup/infrastructure failures from
product counterexamples. Passing an early assertion does not establish later
phases; record the final joined result and any unobserved boundary. Reuse
unrelated passing ordinary/native evidence only after proving the delta is
outside its scope.

## Managed Caddy replacement qualification

`tools/compose/qualify_caddy_replacement.py` uses genuine predecessor bundles and a
retained target owner. Prepare the private ACME issuer, its directory and both native
trust bundles before executing any release proxy. Keep issuer preparation outside
the installation namespace so the genuine old operator still enforces fresh-target
admission. The adapter attaches the ready issuer to the normal edge at the first installation
mutation, then changes the old operator's proxy `up` into create, DNS/trust injection and start.
Before proxy execution, temporary qualification-host `DOCKER-USER` rules reject
off-subnet traffic from both fixture Caddy IPs. The host needs its existing iptables
backend and root/password-free sudo, as the native Ubuntu qualification jobs provide.
Retain the normal published ports and loopback HTTPS clients with the original
hostname and CA verification. Cleanup removes the exact fixture rules; no managed
leaf certificate is supplied in advance.

Initial issuance must succeed before exercising replacement. Keep the unchanged
old/new native digests, release payloads, configuration and named TLS mounts, lost
start acknowledgement, fencing, exact-target-owned restore, backward TLS-state
readability, subsequent forward acceptance and authenticated cookie continuity.
Retain local account URLs, operation receipts and actual proxy facts. A local AMD64
journey does not establish hosted ARM64 execution or authorize publication.

## Claim boundaries

- A skipped or unavailable check is not a pass.
- Client/mocked tests do not prove persistence unless they execute the relevant database seam.
- An InMemory EF test does not prove PostgreSQL/PostGIS translation or constraints.
- Browser infrastructure failure is not automatically a product failure.
- A green broad suite does not replace a focused regression proof when a practical seam exists.
- Do not add higher-layer evidence merely to duplicate behavior already proven at the owning lower seam.

### Personal history reads (#918 I918-B/C)

Use the existing guarded PostgreSQL 18/PostGIS prerequisite above. The focused
selection is `HistoryQueryTests`, `HistoryCursorTests`, `HistoryPredicatePostgresTests`,
`LocationHistoryHttpPostgresTests` and `HistoryQueryPlanPostgresTests`. Pure tests own
transport/wall boundary and cursor rules; direct SQL tests own the semantic matrix;
real MVC/PostgreSQL tests own bearer authority, snapshots, coverage, independent
overview/detail, preparation gates, live paging, protected errors and cancellation.
No browser or provider is needed. The disposable migration fixture owns its database.

The plan probe prepares 10,000 distinct synthetic records through I918-A, then
records parameterized production predicates, natural EXPLAIN ANALYZE/BUFFERS for
UTC/viewer/capture/text/geometry and whole-scope uncertainty, plus separately labelled
forced index eligibility. Its actual executed overview plan also checks that
grouping uses compact numeric coordinates instead of expanding PostGIS validation
and conversion into every edge comparison. `OverviewRetainsEveryCellAcrossAllSupportedGridSizes`
checks every occupied cell, decoded bounds/order, singleton and unmapped accounting
at each supported grid from 1 through 16, and rejects a grid beyond that bound.
The nullable digits fit radix 17 and keys 0–288 in PostgreSQL's integer type.
These checks make no endpoint timing or capacity assertion. Retain
detailed xUnit output with `--logger 'console;verbosity=detailed'`.

`CollectionReadinessRetainsAllOwnerAndSnapshotGuarantees` checks the request gate
against another owner's stale generations, terminal unresolved evidence, scanning
checkpoints, writer identity, missing physical indexes and a concurrent edit across
a repeatable-read snapshot. Operator totals remain separately covered by the
existing preparation tests.

I918-C extends the existing routed fixture, without a browser or a benchmark
framework. `IndependentOverviewRetainsDistantAndCoincidentRecords` qualifies the
map-first journey: full-period dense home plus sparse destinations, repeated
refinement using the exact returned bounds, bounded coincident choices, direct
detail, then independent chronology pages with the same scope/identities.
`CompleteDetailPreservesFieldsAndClassifiesUnrepresentableValues` checks full
multilingual Notes (873,632 UTF-8 bytes), all address/provenance fields, original
identity/clocks and known-null versus unavailable publication. The existing
`CandidateCoverageAndPendingPreparationAreDifferent` owns incomplete coverage,
candidate inspection, preparation gates and unaffected reads.

With the guarded connection attached, reproduce those focused product contracts:

~~~sh
dotnet test tests/Wayfarer.Tests/Wayfarer.Tests.csproj \
  --filter 'FullyQualifiedName~LocationHistoryHttpPostgresTests' \
  --logger 'console;verbosity=detailed' --logger trx
~~~

The retained I918-C scale receipt is separate from ordinary CI. It uses the same
guarded disposable migration fixture and actual registered MVC routes, with
210,240 and 1,051,200-record owners plus 210,240 unrelated-owner records. Its
single-purpose probe/source, exact commands, raw response examples, stage timings,
parameterized SQL/plans and failed attempts are preserved under
`/home/stef/.local/share/wayfarer-investigations/918-20261024/i918-c/`.
The corrected scale receipt is in `qualified/`; superseded root-level attempts
are explicitly excluded from agreed full-period qualification. The receipt's
`commands.md` explains reproduction; only its project-reference
checkout path needs adjustment. It requires the established guarded connection,
not a production database. Scale seeding generates prepared synthetic values and
checks representative samples against production derivation; it is not backfill
throughput. The independent I918-A preparation/write/storage trial is reused.

Report routed request duration/bytes separately from companion calls to serving
production preparation/query/projection and JSON serialization stages. EF
execute-reader/drain timings are client observations; natural EXPLAIN ANALYZE is
separately replayed database execution, not a subtractable component of that same
request. Raw Npgsql detail bypasses EF interception. Cache/JIT, Debug build,
background activity and in-process TestServer transport must remain explicit.
Neither a bounded response nor fast first page qualifies complete overview work.

The bounded performance correction repeats the retained workload in
`/home/stef/.local/share/wayfarer-investigations/918-performance-20261024/`.
Its `before/` and `after/` use identical probe/seed source and fresh guarded databases;
`commands.md` records conditions and reproduction. Each contains exactly 158 unique
intact routed observations. Receipt appends are serialized, and all five four-read
rounds exclude diagnostic replays. Keep the older collision/recovery and failed
results as historical evidence. Compare complete routed requests with complete
routed requests; separate stage calls and natural plan replays retain their own
labels. Bounded 250 ms application/whole-cluster CPU/RSS sampling includes an explicit
shared-page caveat for summed PostgreSQL RSS. Report the under-one-second target's
successes and misses separately from five-second cancellation success.

The compact-cell follow-up retains the read-only query-shape investigation at
`/home/stef/.local/share/wayfarer-investigations/918-query-shape-20261024/`.
Its full response/filter/detail and five four-read comparisons remain reusable;
the compact key did not demonstrate a concurrency improvement. The bounded
production repeat is in
`/home/stef/.local/share/wayfarer-investigations/918-compact-cell-20261024/`:
broad, recurring/common-text and combined Tokyo overviews at both retained scales,
plus the same 500-row post-write control. It compares unchanged production SQL
with only the previous two-key grouping reconstructed on the same guarded fixture.
Do not repeat the unaffected broad matrix or attribute whole-cluster CPU/RSS to
these queries. Keep raw plan temporary I/O, query time and routed time separate;
the five-second deadline and every match/filter/readiness rule remain unchanged.

The deferred singleton UUID follow-up retains its bounded delivery receipt at
`/home/stef/.local/share/wayfarer-investigations/918-singleton-delivery-20261024/`.
It reuses the research seed and selects broad and recurring/common-text overviews
at both scales, plus one large-owner post-write broad control. Candidate commands
are unchanged compiled production SQL; the baseline aggregate is reconstructed
and checked against the retained pre-change production SQL before execution.
Use `qualified/` for the comparable results; the preserved root attempt failed
its baseline reconstruction check on a missing final newline. The corrected
driver verifies all five SQL shapes before creating the replacement fixture.
Three routed observations, one separate query/projection/serialization companion
and one natural plan per variant/scope retain complete response parity and resource
evidence. The wider workload, preparation/write/storage and four-read concurrency
receipts are explicitly reused; no new concurrency improvement is claimed.

`OverviewSingletonIdentityKeepsNullsAndOwnerIsolation` checks real singleton
IDs/nullable UUIDs, a foreign owner sharing a portable alias, multi-record cells
and unmapped accounting. All-grid checks include null singleton UUIDs. The routed
snapshot test now also deletes a singleton after the response snapshot is taken,
then verifies that both its ID and UUID remain visible together. Exact shared-edge,
drill-down, uncertainty, readiness, cancellation and deadline regressions remain
in the focused selection above. This incremental optimization does not complete
I918-C or waive its measured performance target misses.

### Final history operating-range qualification (#918)

The approved collection evaluation ceiling is now **15 seconds** for both history
and overview; detail keeps its separate 30 seconds. The remaining-time database
timeout stays local to the read transaction. Admission and disconnect cancellation
are unchanged. `CollectionsCanCompleteAfterFormerDeadline` exercises both real
routes with six seconds of database work; the deadline regression verifies a
controlled 503 near fifteen seconds without a partial success. Earlier reports'
five-second settings are historical, not the current ceiling.

The [final bounded qualification](history-final-qualification.md) records the new
2,628,000-record owner, equivalent-selectivity text selections on the shipped
Notes/address OR predicate, warm/post-write observations, ordinary reads and durable
location ingestion alongside heavy searches. Reuse the retained single-purpose
routed fixture/receipt; this is a local qualification, not a CI benchmark, load
framework or 25-active-user capacity claim. Keep the sub-second target, the
protective ceiling and the maintainer acceptance decision distinct.

## Managed upload boundary (#887 packages 1–3)

Use the existing guarded PostgreSQL 18/PostGIS database and routed Identity host:

~~~sh
dotnet test tests/Wayfarer.Tests/Wayfarer.Tests.csproj --filter FullyQualifiedName~ManagedImport
~~~

Focused cases exercise same-request publication, unknown reservation/acceptance
commits, interruption, accepted replay before dynamic policy without body reads,
DB-session termination immediately before first open (R3), publisher versus cleanup,
unlink crash/retry and filesystem deletion failure, shared Web controls, epoch
recovery/stale Stop, resumable retention/pending handoff, account erasure, owner/
credential isolation, limits/media and Web antiforgery. Native CSV/GeoJSON cases
run through the existing importer; unchanged parser/checkpoint/deletion suites
remain the lower-seam regression owners. No provider/browser/Docker/native matrix
is required for this boundary. Store/topology qualification is separate deployment
evidence; local tests do not qualify arbitrary mounts or multiple hosts.

The retained cleanup/Start regression enters recurring maintenance on a due stopped
import, pauses scheduler observation, commits Start and verifies its real queued
Quartz job before releasing cleanup. It asserts survival **before** reconciliation,
then checks same-target missing-projection recovery and cleanup-winning custody.
Only observation timing is intercepted; scheduling/deletion, PostgreSQL and files
are real. Standby preserves the queued job rather than racing worker completion.
The production DI registration uses the same `LocationImportProjectionCoordinator.Shared`
owner as managed Start/cleanup; reconciliation delegates managed deletion outside
its projection lease to avoid re-entry. DB transactions finish before projection
waits; no scheduler call runs inside the storage gate. Active same-target Start
can repair a genuinely missing job without changing epoch; terminal replay never
restarts. Startup still performs full repair, while recurring repair remains
bounded to durable pending/deletion intent.

`ManagedImportMigrationPostgresTests` uses the existing **disposable** migration
fixture, never a downgrade of the shared import database. It inspects valid/ready
unfiltered owner and partial unique active-owner indexes across Down/Up, exercises
mixed managed/unmanaged terminal history and active uniqueness, and records the
owner query plan without requiring index selection on a tiny fixture.

### Shared enrichment integration qualification

Use focused existing seams, with no live paid-provider contact:

~~~sh
dotnet test tests/Wayfarer.Tests/Wayfarer.Tests.csproj --filter 'FullyQualifiedName~LocationEnrichment|FullyQualifiedName~ManagedImportHttpPostgresTests|FullyQualifiedName~RunningEmptyScanRetainsImportedCheckpoint|FullyQualifiedName~AcceptedEarlierCheckpoint|FullyQualifiedName~ImportOptInWaitsForBudget|FullyQualifiedName~PauseOrCancelSurvivesDelayed'
~~~

The R1 case pauses **after the real backfill's final empty scan**, runs the managed
intake/importer to a committed candidate and Completed import, confirms Running
retains pending, removes the file and refuses premature history retirement. After
the old worker completes, reconstructed shared recovery/maintenance establishes a
projected continuation, conditionally clears pending and the real backfill observes
the candidate. A separate checkpoint interleaving proves a later batch cannot clear.
Routed tests qualify both upload choices in CSV/Wayfarer GeoJSON, conditional stale
controls, separate authority/budget/user-hold status and saved scheduling-pending intent.

Initial and mid-run exhaustion use the real provider gate/accounting and existing
Quartz job/worker for Geoapify and Mapbox Permanent. Fixtures rebase only their own
persisted meter/wake clocks to model rolling expiry/month rollover deterministically;
no production clock, retry policy or scheduler is replaced. They assert the original
policy wake and no contact before eligibility, then dispatch the due continuation.
Pause/Cancel survive missing credentials, reset and reconstructed owners; only a
new explicit eligible action proceeds. Existing first-writer/deletion/manual-address,
generation/consent/final-publication and admitted-accounting qualification remains
applicable. Reuse unchanged package-1/2 storage/Docker and provider matrices rather
than repeating broad browser, Docker lifecycle or native runs.

Production registration in `Program.cs` binds one scoped shared handoff/progress/
projector, the existing worker/backfill and workflow schedule projection. Import
maintenance resolves these owners and recovers enrichment leases before retrying
one indexed page of pending imports, including Web imports. Its rotating cursor
prevents permanently Running rows from starving later obligations. The shared
projection coordinator remains the existing singleton `Shared` instance across
Web, managed lifecycle/cleanup and reconciliation. Payload cleanup never deletes
independent enrichment workflows, attempts or usage.

Focused routed discovery tests verify effective upload limits and qualified-store
configuration against actual intake, including disabled and unqualified rejection
without body reads. The completed assembled-backend review at
`54087068203f2c3f0db3f44fa8765ee11fff31c6` retains the populated CSV/GeoJSON joins,
51,840-record import and applicable package evidence; this discovery correction
reuses that unchanged-code qualification. WayfarerApp #34 recovery/#16 owns mobile
create-settlement, SQLDelight A/B/C preservation/release proof, native transport/
file-provider/background and phone-original retention acceptance. Deployment/store
qualification remains separate; backend tests provide no native or deployed evidence.


### Private calendar (#953 W1/W2)

`TimelineCalendarTests` covers civil navigation, DST/boundaries and numerical/barrier
reduction. `TimelineCalendarPostgresTests` uses the reusable guarded PostgreSQL
fixture and real Identity/MVC cookie routes for private consumer agreement, source
barriers/ties, owner/readiness boundaries, concurrent edits/deletes, cancellation,
shared admission and the real deadline. Its 20,100-row fixture records natural
source plans, routed/service/serialization costs and geometry overflow independently
of marker sampling. Run these with affected history/statistics/Timeline and security
inventories. W2 extends that fixture for filtered barriers/ties, activity redirects,
unknown area, known/unmapped paging, whole-month presence and actual selective-query
plans. tests/client/timelineCalendar.test.mjs exercises the production page/preference/
restoration owners; timelineDetailedStatistics covers actual endpoint clocks.
The managed shared-layout selection private Timeline W2 owns one browser core journey
with keyboard focus, Custom/filter/area, protected edit return and camera/reflow.
See [calendar contract](timeline-calendar.md) for observation and acceptance limits.


## Existing-Trip copy and cross-client contract

`TripCompositionPostgresTests.Copy` covers populated existing destinations,
selected fields/planning, nested/shared route dependencies, holes, exact saved
measurements, fresh identities, atomic stale refusal and real lock waits.
`TripCompositionHttpPostgresTests.Copy` exercises actual cookie/CSRF and bearer
copy/native routes, redaction and freshness. Run the exhaustive
`AntiforgeryDescriptorTests` and `StableIdentityCryptographyTests` alongside changes
to these endpoints; copy originals are unsigned content hashes and add no protection
purpose. The component/model cases in `tests/client/composition*.test.mjs` mount the
actual lightweight owner across newer typing, selection, destination changes and
refusals, including pair replacement during confirmation/preview and nested child
copy/reuse/own-planning controls with one submitted identity. Native duplicate tests
wait on the actual account fence before deactivation/credential revocation. The
routed post-commit case independently observes a committed import and deletes it
through ordinary lifecycle deletion before the adapter replies; saved remains saved.
Private-marker regressions cover inspection, unexpected/expected cancellation and
independent thumbnail/warmup failures, checking captured exceptions, formatted text
and structured fields. Lost commit acknowledgement remains unconfirmed without replay.
The real-effect regression uses the actual thumbnail generator and warmup scheduler:
removing its owned thumbnail directory and failing Quartz through `IScheduler` proves
that both internal warnings retain only the operation, Trip ID and failure type,
while warmup is attempted and exactly one new Trip remains confirmed saved.
Mounted scope/reselection, effective-placement resolution and shared Place/Area block
cases assert actual submitted intent, retained independent drafts and truthful refusal
of conflicting authored choices; own planning, foreign privacy and Notes owners remain covered.
These changed interactions have mounted component/relational proof. The managed
`--grep 'Batch 5 copy'` selection is one concise rendered
copy-to-existing journey; it does not repeat Layout B/native zoom qualification.
