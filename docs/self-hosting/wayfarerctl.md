---
title: wayfarerctl reference
---

# wayfarerctl reference

`wayfarerctl` is the supported Linux AMD64/ARM64 operator for Wayfarer's Compose
deployment. This page is the exact operator reference. For routine workflows, start
with [Operations](operations.md).

## Global contract

Run management as root against the local Docker daemon.

The default deployment root is `/etc/wayfarer`. To select another installation,
place the global option before the command:

```sh
wayfarerctl --deployment-root /absolute/path status
```

Exit codes are:

- **0** — success;
- **1** — operation failure, cancellation or unhealthy diagnosis;
- **2** — invalid usage/configuration.

Passwords are never command-line arguments. Use hidden terminal input or protected
stdin where a command explicitly supports it.

Contextual help is available through:

```sh
wayfarerctl help
wayfarerctl help setup
wayfarerctl setup --help
```

Bare interactive invocation opens the operator menu. Redirected invocation prints
help instead of waiting for menu input.

## version

```sh
wayfarerctl version
```

Reports the compiled CLI version. The deployed Wayfarer release identity is reported
separately by `status`.

## Dispatch and retained operators

Keep a stable verified bootstrap at a fixed root-owned path. After setup and
updates, use:

```sh
wayfarerctl dispatch COMMAND
```

`dispatch` selects the retained operator that owns the active installation.
Restore/update resume and abort select the exact retained operator recorded by
their operation receipt.
Uninstall replay selects its receipt owner, or the retained owner in the terminal
purge tombstone after installation configuration has been erased.

The bootstrap is not replaced in place by lifecycle commands.
An older bootstrap may reject uninstall grammar before dispatch. Use the explicit
bootstrap replacement or retained-operator remedy in
[the bundle instructions](../../tools/release/INSTALL.md).

If an update completes between dispatch and command startup, an old child operator
can refuse execution. Retry through the fixed bootstrap so it selects the newly
active retained operator.

## setup

Supported forms:

```sh
wayfarerctl setup
wayfarerctl setup --version X.Y.Z
wayfarerctl setup --bundle /absolute/trusted/bundle
```

Optional setup choices include:

- `--hostname DNS`;
- `--mode managed|external`;
- `--project NAME`;
- `--edge-prefix 172.30.64`;
- `--loopback-port 8080`;
- `--password-stdin`.

Bare setup acquires the latest supported stable release. `--version` selects one
exact supported stable release. `--bundle` uses a canonical trusted local bundle.
`--version` and `--bundle` are mutually exclusive.

Stable setup derives image identities from validated release metadata; image digest
override is not an ordinary operator option. Target database maintenance also
prepares current history time/text data before setup can complete. Progress shows
prepared/pending counts; a failure leaves setup incomplete and resumable. This may
lengthen the maintenance window; allow database/WAL headroom. Compatible repeat
maintenance verifies readiness without rewriting current derived data.

### Setup interruption

If setup reports **“Setup has not started”**, correct the cause and rerun the same
plain setup command.

If setup reports **“Setup has started”**, preserve state and use:

```sh
wayfarerctl setup --resume
```

Preserve the original `--deployment-root` option. If admin bootstrap has not
started, provide its password through the terminal or protected stdin.

`setup --resume --retry-admin` is an explicit recovery for an uncertain protected
admin bootstrap; use it only when the operator's state calls for that action.

If protected setup state cannot safely resume, do not delete it. Preserve the
deployment root and volumes for reconciliation.

## Read-only diagnosis

### status

```sh
wayfarerctl status
```

Reports deployment/config identity, service health, application image/version,
database facts and setup/recovery assessment. It does not mutate the installation.

### doctor

```sh
wayfarerctl doctor
```

Performs bounded PASS/WARN/FAIL diagnostics across configured services, images,
mounts, volumes, networks, database/extensions, Data Protection authority and the
selected ingress path. Unhealthy diagnosis returns exit 1.

Neither command starts services or repairs protected state.

## Service lifecycle

```sh
wayfarerctl start
wayfarerctl stop
wayfarerctl restart
```

- `start` starts the configured services and waits for health;
- `stop` performs a graceful stop with a 70-second budget;
- `restart` performs stop, start and health verification.

These commands preserve volumes. They do not pull images, run migrations or
change release authority.

## uninstall

Planning and acceptance are separate commands:

```sh
wayfarerctl uninstall --plan --backup
wayfarerctl uninstall --plan --without-backup
wayfarerctl uninstall --purge --plan --backup
wayfarerctl uninstall --purge --plan --without-backup
wayfarerctl uninstall --accept-plan SHA256
```

The protected plan and exact printed lowercase SHA-256 are the sole execution
authority. Review the normal/purge mode, backup/waiver decision, installation,
storage and retained operator identity, and every exact resource action. Images
and any configured backup destination appear as exclusions. No password or secret
content is printed. Changed protected authority or replaced resources invalidates
acceptance before destructive intent.

Acceptance carries only `--accept-plan SHA256`; do not repeat `--purge`, `--backup`
or `--without-backup`. There is no `--yes`, `--force` or implicit purge.

### Interactive and redirected planning

On an interactive terminal, `uninstall --plan` and `uninstall --purge --plan` may
omit the backup choice. An enabled usable policy prompts for a fresh verified
quiesced backup, defaulting to yes; answering no selects an explicit waiver. With
no usable enabled policy, type `WITHOUT BACKUP` to plan the waiver, or cancel.
Planning never creates or enables backup configuration.

Redirected/non-interactive planning must supply exactly one of `--backup` and
`--without-backup`. They are mutually exclusive.

### Final backup and waiver

`--backup` requires the existing enabled policy. Acceptance invokes ordinary
quiesced capture, obtains the exact new committed archive, and explicitly verifies
its integrity and compatibility before saving destructive uninstall intent. The
receipt binds the archive UUID, basename, SHA-256 and successful verification.
An older-set retention failure does not invalidate a successfully published and
verified final set; ordinary backup retains its own retention-failure exit status.

Capture or verification failure starts no uninstall deletion. Quiesced capture may
leave the application stopped; resolve ordinary backup recovery before `start`.
After destructive intent exists, replay uses the recorded final set without
recapturing. `--without-backup` is a hash-bound waiver of a **new** recovery set;
it does not remove old backups.

### Normal uninstall and Preserved reactivation

Normal uninstall removes only exact owned runtime containers/networks and proven
terminal helpers. It deletes **zero Docker volumes**, including cache/log/Caddy
and retained old/candidate generations. The entire protected installation root,
secrets, release authority, lifecycle metadata and backup policy remain.

`status` reports intentional **Preserved** state. `doctor` validates protected
authority and exact retained volumes without requiring running services.

`start` is the deliberate reactivation command. It proves retained storage before
Compose creation, uses the exact retained release with `--pull never`, restores an
enabled backup scheduler and requires ordinary health/doctor before archiving the
resolved receipt. It does not update or migrate. A missing or replaced volume
refuses reactivation; partial reactivation keeps its receipt for a later `start`.

While Preserved, runtime/data mutations refuse. `stop` succeeds as a no-op;
`restart` directs you to `start`. Fresh setup refuses overwrite and directs you to
reactivation or an explicit purge. A new normal plan requires successful
reactivation first.

### Purge and Purged diagnosis

Purge may start from a completed active installation or from Preserved. Planning
from Preserved requires `--without-backup`; `--backup` requires `start` first.
Acceptance archives the exact terminal normal receipt before transferring current
ownership to the accepted purge receipt.

Purge deletes only provably owned local volumes: active DB/application data,
cache/log/Caddy state, and old/candidate storage generations corroborated by valid
protected history. It then safely erases installation configuration, secrets,
backup policy/control, generations, plans and histories under the deployment root.
Foreign or ambiguous resources, unsafe filesystem entries, links and mount
crossings refuse cleanup and retain forward-recovery authority.

The configured administrator-owned backup destination, marker and archives remain
unchanged. Shared Docker images are never removed or pruned. Immutable release
cache remains independently validated.

Terminal **Purged** state retains only `releases/`, `operation.lock` and the minimal
non-secret `uninstall-purged.json` tombstone (including any valid internal release
staging evidence). `status` recognizes Purged; `doctor` checks the tombstone,
retained release/operator bytes and terminal root shape without Docker access or
service creation.

### Replay and setup after purge

Replay `uninstall --accept-plan SHA256` with the same accepted hash after an
interruption. There is no rollback after destructive intent. Exact absence is
reconciled forward; replacement or foreign ownership causes refusal. A different
plan cannot supersede unresolved uninstall authority.

Same-hash terminal replay succeeds without a new backup or Docker mutation.
Purged replay uses only its tombstone and retained operator, without deleted
installation/secrets/plan files. A different hash is refused.

Ordinary fresh `setup` on the same root consumes a valid terminal tombstone under
the host lock. It creates new secrets and setup authority, initially using the
supported no-backup `Installation == Guid.Empty` identity. It inherits no backup
policy or destination and never relabels the old installation's marker/archives.
Unresolved purge or contradictory terminal residue prevents setup; preserve the
evidence and reconcile the accepted uninstall first.

## logs

```sh
wayfarerctl logs [wayfarer|db|caddy] [--follow] [--tail N]
```

Defaults:

- service: `wayfarer`;
- tail: 100 lines;
- allowed `N`: 1..10000.

`caddy` is valid only for managed ingress.

## User recovery

```sh
wayfarerctl user find <identity>
wayfarerctl user reset-password <identity>
wayfarerctl user reset-password <identity> --password-stdin
```

Identity lookup uses Wayfarer's exact normalized username semantics. It does not
guess by email, ID or partial match.

Password reset uses the application's Production Identity policy: at least 15
characters including uppercase, lowercase, a digit and a non-alphanumeric
character. Rejection leaves the existing credential unchanged.

## Backup configuration

Backups are opt-in and require a completed installation.

Configure:

```sh
wayfarerctl backup configure \
  --destination /srv/wayfarer-backups \
  --payload /absolute/immutable/wayfarer-recovery
```

Optional settings:

- `--kind local|mounted`;
- `--retention 1..100`;
- `--time HH:mm`.

Disable or recover an interrupted configuration transition:

```sh
wayfarerctl backup configure --disable
wayfarerctl backup configure --recover
```

The destination must already exist and be dedicated to Wayfarer. First
configuration refuses a non-empty or unsafe destination.

For `--kind mounted`, the administrator owns the mount. Wayfarer does not mount
NAS storage or manage NAS credentials. Use a dedicated root-owned mode-0755 parent
with shared mount propagation and exactly one child named `slot`, for example:

```text
/srv/wayfarer-remote/
  slot/
```

Wayfarer binds only that `slot` through the validated one-way propagation boundary.
If the mount disappears or is substituted, capture fails instead of writing into the
local underlay.

Default policy is daily at 03:00 UTC, stable 0–15 minute installation jitter and
seven retained complete sets.

## backup

```sh
wayfarerctl backup
wayfarerctl backup --quiesced
```

A recovery set captures:

- PostgreSQL dump;
- complete active Data Protection key ring;
- durable Uploads.

The normal capture is online and is not an atomic snapshot across database and
filesystem.

`--quiesced` fences/stops application writers before capture and leaves the
application stopped afterward.

Archive contents are bounded and include manifest, database dump, Data Protection
archive, Uploads archive and checksums. Complete archive/sidecar publication is the
owned recovery-pair boundary.

## backups and verify-backup

```sh
wayfarerctl backups
wayfarerctl verify-backup
wayfarerctl verify-backup <owned-archive-basename>
```

`backups` lists at most the newest 20 owned complete pairs. Listing is not full
verification.

`verify-backup` performs non-destructive integrity and compatibility checks. A
successful integrity check still does not authenticate an archive obtained from an
untrusted custody chain.

## restore

### Plan

```sh
wayfarerctl restore --restore-payload /trusted/wayfarer-recovery --plan

wayfarerctl restore <owned-archive-basename> \
  --restore-payload /trusted/wayfarer-recovery --plan
```

Without a basename, the newest structurally complete owned pair is selected. If
that selected pair fails verification, restore does not silently fall back to an
older one.

### Authorize

```sh
wayfarerctl restore \
  --accept-plan <printed-sha256> \
  --trust-controlled-backup
```

There is no generic `--yes`. The accepted hash binds the exact planned archive
and target state.

By default, restore on an existing installation requires a fresh verified quiesced
emergency recovery set before activation. If the source is genuinely broken or the
recovery destination/capacity is unavailable, `--without-emergency-backup` may be
included **when planning**. This is a destructive waiver bound into that plan hash;
it cannot be added during execution of a different plan.

Restore stages database, key ring and Uploads into fresh candidate storage, validates
them offline, then activates the candidate. It never merges key rings, silently
runs an arbitrary archive migration, or trusts archive metadata as target authority.

### Resume and abort

```sh
wayfarerctl restore --resume <operation-uuid>
wayfarerctl restore --abort <operation-uuid>
```

Abort is allowed only before a candidate application writer could have run. After
the writer cutoff, recovery is forward-only. Preserve candidate storage and the
operation receipt.

Ordinary mutations refuse unresolved restore intent.

### External archive

External recovery pairs require an absolute archive path, the adjacent exact-name
sidecar and explicit source-installation identity. This acknowledges provenance; it
does not authenticate untrusted bytes.

### Clean-host disaster recovery

A new host must begin from a clean deployment root. Do not partially run setup
first.

For a current target, use the trusted executable and its canonical bundle
including `release.json`. The operator retains that bundle and verifies its
identity against the archive evidence. Raw templates alone cannot initialize
the current floor. Keep all other routes to the recovered writer closed.

The new-install restore form requires explicit trusted release/bundle, target
identity, hostname/proxy/network choices, capture/restore payloads and target
evidence before plan authorization. Use:

```sh
wayfarerctl --deployment-root /etc/wayfarer restore --new-install \
  --archive /protected/wayfarer-recovery-v1_<source>_<time>_<archive>.tar \
  --source-installation <source-uuid> \
  --bundle /trusted/bundle \
  --hostname maps.example.org \
  --project wayfarer \
  --mode external \
  --edge-prefix 172.30.64 \
  --loopback-port 8080 \
  --app-digest sha256:<trusted-app-digest> \
  --db-digest sha256:<trusted-db-digest> \
  --capture-payload /trusted/capture/wayfarer-recovery \
  --restore-payload /trusted/restore/wayfarer-recovery \
  --target-evidence /protected/source.json \
  --plan
```

Then authorize the printed plan hash through the ordinary restore acceptance
command.

New-host restore generates local installation secrets. Restored application users,
password hashes, settings, Quartz data, provider profiles, Data Protection ring and
Uploads come from the archive. Public certificates, proxy configuration, caches,
logs and NAS credentials do not.

## update

For Identity servicing (#1054), select a supported replacement release that
includes the rebuilt application and ASP.NET Core 10.0.16 or later serviced
10.0 runtime. A source merge leaves existing deployments unchanged. Follow the
normal plan and execution steps below, then check `wayfarerctl status` against
the target release and its platform-specific application image. Confirm health
and account access. The verified image supplies the runtime. No host .NET
installation, database image change or new CLI flag is needed for this fix.

Public stable planning:

```sh
wayfarerctl update --plan
wayfarerctl update X.Y.Z --plan
```

Trusted local planning:

```sh
wayfarerctl update --bundle /trusted/extracted/bundle --plan
```

Execution:

```sh
wayfarerctl update --accept-plan <printed-sha256>
```

The target must be strictly later and explicitly support the exact installed
release authority. Same-version repair, downgrade, unknown migration boundaries
and unsupported source fingerprints are refused.

Execution fences writers and requires a fresh verified quiesced recovery set before
migration. The application/database/storage transition is recorded durably before
irreversible boundaries. After EF/Quartz, the target automatically prepares missing
or changed history generations and resumes committed batches. Independent target
history inspection must pass before target activation; schema success alone cannot
complete the upgrade. Progress and prerequisite failures are shown during the longer
offline window. Existing backups, capacity checks and writer exclusion remain
required. No extra history command is needed for a normal supported update.

The Trip receipt v2 transition uses this existing offline activation boundary.
Every old application writer and catalogue cleanup scheduler must be stopped and
drained before any target process serves permits or writes. The managed update
stops and verifies its owned resources. Stop any separately managed replica or
worker sharing this database before executing the plan, and return it to service
only on the same v2-capable release. Preserve the active key ring, database proof
authority, retirement cutoff and stored receipts during an ordinary update.

Recovery:

```sh
wayfarerctl update --resume <operation-uuid>
wayfarerctl update --abort <operation-uuid>
wayfarerctl update --restore <operation-uuid>
```

Abort is permitted only before migration may have started. Once migration may have
started, an old image is not database rollback; use the managed restore path.
`MigrationStarted` never permits blind schema-helper relaunch. Resume reconciles
all exact helpers as stopped before independent target inspection. If schema is
complete but history is incomplete, a separately receipted preparation-only helper
may run once per explicit resume, using the same target and committed checkpoints.
Running/foreign/ambiguous helpers block resume and restore. See the
[history recovery contract](../maintainer/history-preparation.md#automatic-maintenance-and-forward-resume).
Restoring a recovery set does not automatically prepare or rewrite its history;
stale restored rows require a separate authorized forward maintenance operation.

If writers could have run, stop and fence them before destructive recovery.
Preserve the affected database, key ring and durable files separately from
the held pre-update archive. Verify that copy and obtain an informed
administrator decision on reconciliation or possible loss before restoring.
Keep the state available while the decision is unresolved. Check the restored
data before retry and again after forward activation. An older schema may
lack a receipt ledger. Verify the Trip separately and check the receipt on
the capable target. See the [post-write recovery procedure](../maintainer/qualification.md#acknowledged-post-write-recovery).

### First Trip dispatch v4 upgrade

Acquire the exact trusted target operator before planning. Use it directly for
planning, acceptance and recovery. For releases with the same Caddy image:

```sh
sudo /root/target-bootstrap/wayfarerctl release acquire X.Y.Z
sudo /etc/wayfarer/releases/vX.Y.Z/wayfarerctl update --bundle /etc/wayfarer/releases/vX.Y.Z --plan
sudo /etc/wayfarer/releases/vX.Y.Z/wayfarerctl update --accept-plan <printed-sha256>
```

The first same-proxy v4 upgrade uses update receipt schema **3**. A joined
restore uses restore receipt schema **3** under that same target operator.

For the published v1.9.22 predecessor with Caddy 2.11.4, follow the explicit
Caddy replacement procedure below. Both paths require the target's declared
exact source fingerprint. Keep the target operator available for
`update --resume`, `update --restore` and `restore --resume`.
After a v3 restore with the floor in place, use the target bootstrap for
`dispatch start`, `dispatch restart` and other lifecycle commands. The
restored installation selects that capable executable and keeps the v3 writer
behind the closed gate.

### Reading acceptance diagnostics

For explicit acceptance, read the owner line alongside the dispatch parent's
exit. The parent records selection, launch, wait or child result. A lost wait
can leave a running child. Only the owner can attest to persistence.

| Authorization | Meaning for this attempt |
| --- | --- |
| `before-save` | This process failed before initial persistence. Earlier operations may still exist. |
| `unconfirmed` | Save began. Even readable Authorized bytes and a marker cannot prove durable completion. |
| `completed` | The initial save returned after directory flush. Later execution can still fail. |
| `unknown` | Child progress is uncertain to the parent. Consult the exact owner. |

The stage identifies the prerequisite or execution step. Helper start, wait,
actual exit, comparison and cleanup are distinct. `secondaryCleanup=True`
records cleanup trouble after an earlier failure. `cleanupOnly=True` records
cleanup failure or uncertainty after successful helper execution. It can
remain set even when the update succeeds. Inspect the resource with its owner
before further action. Neither flag permits removal of a running helper.
The setup lock serializes host commands. Recovery exclusion protects a separate
byte range. Only `contention` reports a conflicting kernel lock result.
Open denial, unsafe identity, other syscall failures and a host reservation
require separate investigation. An acquired result describes a past call,
without identifying the current holder.

Preserve evidence and [reconcile the operation](operations.md#when-a-protected-operation-is-unresolved)
even if the active receipt appears absent. Never infer permission to accept again.

### Explicit managed Caddy replacement

The replacement-capable **target release bootstrap/operator** is required for this
transition and its recovery. Obtain that trusted root-owned bootstrap separately;
keep the installed executable and retained bundles intact. The source implementation
does not select a corrected release version or establish its public availability.
In these examples, `X.Y.Z` means the future qualified stable target, not a version
that is currently promised to exist.

The only admitted proxy bridge is the genuine native **v1.9.22** release with Caddy
2.11.4 (`sha256:6aeddd44c3078b0f9a35206472a11420648a79c184603ef95957d0a20044cb2b`)
to a later release explicitly authorizing its exact source fingerprint, using Caddy
2.11.7 (`sha256:eb4d35b7452d1ab6171fbdbe8d9275b2301dad6dad92115d91e19fb9b24d510f`).
The database and all templates except the reviewed Compose image/comment pair must
remain exact. v1.9.21 first takes its supported v1.9.22 step; no direct skip or reverse
forward-update is authorized.

```sh
sudo /root/corrected-bootstrap/wayfarerctl --deployment-root /etc/wayfarer release acquire X.Y.Z
sudo /etc/wayfarer/releases/vX.Y.Z/wayfarerctl --deployment-root /etc/wayfarer \
  update --replace-release --bundle /etc/wayfarer/releases/vX.Y.Z --plan
sudo /root/corrected-bootstrap/wayfarerctl --deployment-root /etc/wayfarer \
  dispatch update --accept-plan <printed-sha256>
```

Alternatively, invoke that target's retained operator directly for acceptance.
Invoke the exact target operator directly to plan a replacement or a first
same-proxy v4 upgrade. Outside these transitions, the installed operator owns
ordinary planning.

Update protocol/receipt schema **2** binds source, target and the target's exact
executable before fencing. A joined replacement restore uses restore receipt
schema **2**. Outside these two transitions, updates and restores keep schema **1**.
Pending schema-2 intent occupies the normal active receipt location so
historical operators refuse it. Terminal schema-2 receipts are durably archived
under `recovery-control/update-history/` and `restore-history/` before clearing
their active pointer. For pre-v4 targets,
this allows the genuine old operator to work again after recovery. Retained receipt
UUIDs remain selectable by the new bootstrap. Never delete these files or manually
change the release pointer.

With a v4 target, a joined Caddy-replacement restore still uses schema **2** and
retains the target's v4-capable operator even when it restores a v3 writer. Use
the target bootstrap for subsequent lifecycle commands, including
`dispatch start` and `dispatch restart`. A qualified floor-five target also retains its
Planning and Web lifecycle policy through this bridge. The restored v1.9.22
writer stays behind the closed policy. A delayed legacy Web Delete receives
HTTP 409 at the proxy, and the same policy closes legacy Create, Clone, Import,
sharing and composition POSTs. The bridge continues to use schema **2**.

After interruption, keep the same corrected bootstrap and deployment root:

```sh
sudo /root/corrected-bootstrap/wayfarerctl dispatch update --resume <update-uuid>
sudo /root/corrected-bootstrap/wayfarerctl dispatch update --abort <update-uuid>
sudo /root/corrected-bootstrap/wayfarerctl dispatch update --restore <update-uuid>
sudo /root/corrected-bootstrap/wayfarerctl dispatch restore --resume <restore-uuid>
```

Use abort only before `MigrationStarted`. At or after that boundary, reconcile
forward or explicitly restore the exact held archive under the original target
operator. A transferred restore must resume; it cannot abort into potentially
mutated old storage. Recovery may restore the receipted old proxy and release; that
is recovery authority, not a general downgrade or security remediation.

Replacement retains the named `/data` and `/config` stores, TLS account/certificates,
installation secrets and original service restart policies. Target ingress starts
only after private application checks. Interrupted recreation recognizes either
receipted proxy and checks its actual image, service, configuration and mounts.
External-ingress installations use the same exact release bridge but do not create,
start or modify a managed proxy. Service interruption is expected; there is no
zero-downtime or automatic rollback guarantee.

Caddy's intervening defaults include a **16 KiB request-header limit** (`431` for
larger headers), **one-minute idle reads/writes**, and dropping request-header fields
containing dots. Idle pauses between SSE writes should not count as stalled writes;
2.11.7 fixes the intervening HTTP/2/body and quiet-stream regressions. No blanket
limit/timeout override is added. See the upstream
[2.11.6](https://github.com/caddyserver/caddy/releases/tag/v2.11.6) and
[2.11.7](https://github.com/caddyserver/caddy/releases/tag/v2.11.7) notes.

## Public release acquisition

```sh
wayfarerctl release acquire X.Y.Z
wayfarerctl release acquire latest
```

Acquisition downloads and verifies one public stable release and its exact images
into retained release authority. It does **not** activate it, migrate the database
or switch the current installation.

Current public acquisition rejects exact releases below the v1.9.21 Compose floor.

## Local release inspection and retention

Advanced/offline commands include:

```sh
wayfarerctl release inspect /absolute/bundle
wayfarerctl release verify-images /absolute/bundle
wayfarerctl release import /absolute/bundle
wayfarerctl release adopt /absolute/bundle
wayfarerctl release target /absolute/bundle project [current|legacy]
wayfarerctl release corroborate /absolute/bundle /absolute/source.json
wayfarerctl release reconcile .stage-ID
wayfarerctl release unpack ARCHIVE /absolute/empty-private-stage
```

These are release-authority operations, not substitutes for normal setup/update.
Root-only image/import/adoption operations require protected trusted input ancestry.
Interrupted retained-release placement is reconciled through its owned stage/receipt;
partial stages are evidence and are not selected automatically.

## Exact v1.9.21 backup-source repair

Later repair-capable operators include one narrowly bounded command for the exact
public v1.9.21 backup-source metadata defect:

```sh
sudo /absolute/root-owned/repair-capable/wayfarerctl \
  --deployment-root /etc/wayfarer \
  release repair-backup-source-v1.9.21
```

This command is **not** a general repair or metadata override. It accepts no release,
payload or policy selector and fails unless the installation matches the exact
public v1.9.21 repair authority encoded in the operator.

Invoke the accepted repair-capable executable directly; v1.9.21's immutable retained
operator does not contain the command.

If interrupted publication leaves an owned backup transition, recover that
transition with the original retained operator before rerunning the repair.

## Safety and refusal rules

The following are durable operator boundaries:

- native/systemd migration is not implemented;
- arbitrary Docker contexts/rootless Docker are unsupported;
- `start`/`restart` never update, pull or migrate;
- do not manually delete volumes or lifecycle receipts to make a command succeed;
- setup/update/restore fail closed on contradictory ownership/identity;
- restore requires a controlled-custody acknowledgement and exact plan hash;
- update and uninstall require an exact plan hash;
- unresolved restore/update/uninstall intent blocks ordinary mutations;
- restore abort stops being available once candidate writes may have occurred;
- update abort stops being available once migration may have started;
- old images are not database rollback after migration;
- backup checksums detect corruption but do not authenticate a compromised
  destination;
- changing generated secret files manually is not credential rotation.

When the operator refuses because protected evidence is inconsistent, preserve that
evidence. Manual deletion or permission changes can destroy the information needed
for safe recovery.

## Managed and external ingress

Managed mode owns Caddy and public HTTPS. Setup requires valid public HTTPS health.

External mode owns only loopback application exposure; your existing reverse proxy
owns TLS and trusted forwarding headers. Check the
[public address and ports](index.md#public-and-private-ports) before upgrading.
Applicable [Trip policy checks](#first-planning-receipt-upgrade) also reach
the public site.

Neither mode makes PostgreSQL public.

## Data and recovery boundary

The durable recovery set is:

1. PostgreSQL;
2. complete active Data Protection key ring;
3. durable Uploads.

Treat all three as one recovery boundary.

Caches, logs, thumbnails, Caddy certificate state and host proxy configuration are
not substitutes for that set.

[Self-hosting guide](index.md) · [Operations](operations.md) ·
[Troubleshooting](troubleshooting.md)

### First Planning receipt upgrade

Use the [coordinated cutover](operations.md#trip-replacement-cutover).
From public v1.9.22 use the target's `update --replace-release --bundle PATH --plan`
and protocol 2 for both update and joined restore. Keep the exact platform,
source, Caddy 2.11.4 to 2.11.7 pair and database pins. From v1.9.21 take its
supported v1.9.22 step first. Never combine promotion flags.

Fresh setup initializes floor 5 and verifies the owner and policy. Later
compatible ordinary updates retain the admitted operator under protocol 1.
The version, floor and verified header alone cannot prove replacement support.
A previous development build without the migration or strengthened policies
must stay private. Do not overwrite retained files or infer an upgrade path.

The historical protocol 3 same-proxy path pairs an exact v1.9.23 source with its
authorized v1.9.24 target. Invoke the hash-verified executable from the
target bundle directly.

~~~sh
/path/to/target/wayfarerctl update --promote-planning --bundle /path/to/target --plan
~~~

Use the target executable for acceptance and update recovery. The plan binds
the installed source fingerprint, target release and target executable. The
operator stops the source proxy and writers, disables restart and checks
exclusive DB and application storage before private target activation. The
floor and exact proxy policies live in protected installation storage.
Restore retains the same target operator while selecting the appropriate
policy for the restored writer.

For administrator-operated ingress, generate the `planning`, `segment-only`
or `planning-closed` Caddy policy with `wayfarerctl ingress-policy`. Close and
drain old writers before serving the corresponding floor-five attestation.
Keep the origin private until the operator verifies the public HTTPS
attestation and real refusals for the selected mode. Preserve the floor when release or
database bytes are restored.

After the old writers drain, the capable policy overwrites the verification
header with `6` and allows protected Web lifecycle writes. The retained
fallback policies refuse these write and permit requests and continue to
refuse legacy Web lifecycle POSTs after restore. The same-proxy path still
requires the exact admitted v1.9.23 predecessor.
