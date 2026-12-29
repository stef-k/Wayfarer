---
title: Operate a Wayfarer instance
---

# Operate a Wayfarer instance

This guide covers ordinary administration after a supported Compose installation.
It gives the shortest safe workflow for common tasks. For exact options and refusal
semantics, use the [wayfarerctl reference](wayfarerctl.md).

Run management commands as root. If you keep a fixed bootstrap, prefer
`wayfarerctl dispatch COMMAND` so the bootstrap selects the operator retained for
the active installation.

## Check the instance

Start with read-only checks:

```sh
wayfarerctl status
wayfarerctl doctor
```

`status` reports deployment identity, service/health state, image/version and
database/setup facts.

`doctor` performs bounded cross-service diagnostics and returns nonzero when the
installation is unhealthy. It does not repair or start services.

A setup-complete marker records history, not present health. A deliberately stopped
instance is expected to appear unhealthy until started again.

## Start, stop or restart

```sh
wayfarerctl start
wayfarerctl stop
wayfarerctl restart
```

- `start` starts the configured services and waits for health. It never pulls,
  updates or migrates.
- `stop` performs a graceful stop and preserves every volume.
- `restart` stops, starts and verifies the existing configuration.

Stopping keeps the runtime available for a later start. To remove runtime machinery
or erase installation data, use the planned removal workflow below.

## Uninstall, reactivate or purge

Choose the boundary deliberately:

| Action | Runtime | Volumes and protected installation state |
| --- | --- | --- |
| `stop` | Containers remain, gracefully stopped | Everything retained |
| Normal `uninstall` | Exact owned containers and networks removed | Every volume, secrets, backup policy and lifecycle authority retained |
| `uninstall --purge` | Exact owned runtime removed | Provably owned local volumes and installation configuration erased |

For normal uninstall, plan with a final backup whenever a usable enabled backup
policy exists:

```sh
wayfarerctl uninstall --plan --backup
wayfarerctl uninstall --accept-plan <printed-sha256>
```

Review the structured plan, exact resource inventory and printed SHA-256 before
acceptance. The operator creates a fresh quiesced recovery set and explicitly
verifies that exact committed archive before authorizing removal. Planning does
not configure backups. To deliberately waive a new recovery set, use
`uninstall --plan --without-backup` and accept its newly printed hash.

Normal uninstall reaches **Preserved**. `status` and `doctor` recognize intentional
runtime removal; all volumes, installation authority, retained releases, backup
configuration and recoverable user data remain. Reactivate with:

```sh
wayfarerctl start
```

`start` proves the retained volumes before recreating services, reuses the retained
release without pulling or migrating, and restores an enabled backup scheduler.
Missing or replaced retained storage causes refusal. `restart` does not reactivate
a Preserved installation, and `setup` refuses to overwrite it.

To erase a Preserved installation without starting it again:

```sh
wayfarerctl uninstall --purge --plan --without-backup
wayfarerctl uninstall --accept-plan <new-printed-sha256>
```

Purge destroys the database, Uploads, Data Protection keys, cache/log/proxy volumes
and valid retained storage generations, plus secrets and installation/lifecycle
configuration. An active installation may instead select a final backup with
`uninstall --purge --plan --backup`. A Preserved installation must first `start`
if a final backup is wanted.

Administrator-owned backup storage, its marker and committed archives survive
purge. Shared Docker images and the immutable `releases/` cache also remain. Purge
does not delete Docker Engine or an administrator's external proxy.

After purge, `status` and `doctor` recognize **Purged**. The deployment root retains
only `releases/`, `operation.lock` and a minimal `uninstall-purged.json` tombstone.
Run ordinary fresh `setup` on the same root; the product consumes that tombstone.
Setup generates fresh secrets and does not inherit the old backup policy or adopt
or relabel the old destination. Configure new backups separately when wanted.

Use the same accepted hash to reconcile interrupted removal or replay a terminal
result. Preserve receipts and retained state; see
[removal troubleshooting](troubleshooting.md#uninstall-or-purge-was-interrupted).

## Read logs

**Before upgrading to 2.0.0**, move any searches, exports or alerts that read
technical messages from PostgreSQL to daily files or console output. Test the
new workflow first. Rotating text files cannot reproduce a structured SQL history.

- **Admin → Logs** lists, searches and downloads daily diagnostic files named
  `wayfarer-YYYYMMDD.log` under `Storage:LogRoot` (normally `/var/log/wayfarer`
  on production Linux, mounted from `app-logs` in Compose).
- **Admin → Audit Logs** searches explicit application actions in PostgreSQL,
  such as account edits. A request or error message alone creates no audit entry.
  Both screens require the Admin role.

For a native service use `sudo journalctl -u wayfarer -n 100`. For standalone
Compose use `docker compose logs --tail 100 wayfarer` with the same project,
files and environment as the running installation. For managed installations use

```sh
wayfarerctl logs
wayfarerctl logs wayfarer --follow
wayfarerctl logs db --tail 80
wayfarerctl logs caddy --tail 100
```

The default service is `wayfarer`. `caddy` exists only in managed ingress mode.
Tail counts must be between 1 and 10000.

The operator withholds known credential/key-material lines, but logs are still
administrator data. Do not paste secrets, tokens, private locations or connection
strings into support reports.

### Retention and recovery

Wayfarer rolls files daily by local date and retains up to 31 files by default.
At the 1 GiB file limit, further events can be lost until the next day. There
is no size-based rollover. Daily cleanup also targets matching daily files at
the log root with local creation times older than one calendar month. Copies
can have new creation times. Neither rule guarantees a full month of messages.
Journal, container and collector retention depend on the host.

A separate daily job removes application audit rows strictly older than two
years measured in UTC. This also applies to expired rows after a restore.
Neither job cleans up old SQL diagnostics.

Through v1.9.19 the logger could create a separate lowercase `auditlogs` table.
From v1.9.20 it could still write to a compatible table without creating one.
Version 2.0.0 leaves these records in place and stops all new diagnostic writes.
The separate application table `"AuditLogs"` continues to receive explicit actions.

Old diagnostics can persist indefinitely in the database and full dumps.
Restoring a database under 2.0.0 does not restart the SQL feed. An older binary
could resume writes or create the table depending on version, visible schema
and permissions. This does not establish downgrade support.

Archive needed files separately before replacing storage. Restrict host,
journal, volume, database and backup access independently. Logs can reveal
identities, locations, paths and exception details. Share only redacted excerpts.
See [missing messages](troubleshooting.md#missing-log-messages) for delivery limits.

## Recover a user account

Find the exact username first:

```sh
wayfarerctl user find admin
```

Reset its password:

```sh
wayfarerctl user reset-password admin
```

The password is entered hidden and confirmed. For protected automation:

```sh
wayfarerctl user reset-password admin --password-stdin \
  < /root/wayfarer-recovery-password
```

Use a root-owned protected input file and remove it when no longer needed. The
operator does not guess by email, partial username or database identity.

## Protect the instance with backups

Managed backups capture the three durable recovery owners together:

- PostgreSQL;
- the complete active Data Protection key ring;
- durable Uploads.

### Configure a local destination

Create and mount the destination yourself, then configure it:

```sh
wayfarerctl backup configure \
  --destination /srv/wayfarer-backups \
  --payload /etc/wayfarer/releases/recovery-v1/wayfarer-recovery
```

The destination must already exist and be dedicated to this installation. For an
administrator-mounted filesystem, use the documented `--kind mounted` layout in
the [reference](wayfarerctl.md#backup-configuration).

Default scheduling is daily at 03:00 UTC with stable 0–15 minute jitter and seven
complete retained sets. Change the schedule/retention deliberately when required.

### Capture, list and verify

```sh
wayfarerctl backup
wayfarerctl backups
wayfarerctl verify-backup
```

`backups` is a bounded listing, not full verification. Use `verify-backup` to
check a selected/default pair before relying on it.

For the strongest migration/recovery boundary, take a quiesced capture:

```sh
wayfarerctl backup --quiesced
```

A quiesced backup leaves the application stopped. Start it again only after the
capture completes and the protected transition is resolved:

```sh
wayfarerctl start
```

Online backups are coherent per component but are **not an atomic snapshot across
PostgreSQL and the filesystem**. Plan accordingly when exact cross-component
consistency matters.

### Disable or recover backup configuration

```sh
wayfarerctl backup configure --disable
wayfarerctl backup configure --recover
```

Use `--recover` only for the protected transition it owns. If it refuses because
worker/restore/update evidence is unresolved, inspect that owning operation first.
Never delete the recovery lock or transition receipt to force progress.

## Trip replacement cutover

Deploy the migration, enforcement, Web assets and ingress rules **together**
in the first Planning and lifecycle cutover. Use the existing update and
recovery procedure below. The same requirements apply to manual hosts and
all nodes sharing the database.

1. Before maintenance, tell travellers to [preserve unsent work](../user/trips.md#review-changes-after-importing-a-trip).
   Keep old tabs available until authored text is safe and the same account
   can verify recovery. The published v1.9.22 browser has no current draft
   database. An old open page may lose its only copy on reload.
2. Check the trusted images, executable, source fingerprint and ordered
   migration prefix. Allow space for the complete upgrade, WAL, verified
   backup including key ring, and fresh restore volumes. Drain long readers
   before the exclusive Trips table lock. The new migration uses a constant
   for existing rows and changes the default for future inserts in the same
   transaction. Budget for prior migrations and the postflight scan too.
3. Close every ingress and direct route. Stop all writable instances, jobs,
   schedulers and standby writers. Disable automatic restart. Finish or
   conclusively abort admitted requests, uploads, provider work and background
   continuations. Verify process identities, drained database transactions and
   exclusive writable storage. A stopped proxy or elapsed permit is insufficient.
   Use the operator's existing stop and exclusivity checks. No rolling overlap.
4. Migrate privately. Verify exact history including
   `20261227092853_TripReplacement`, non-null UUID `Trips.ReplacementId` with
   default `gen_random_uuid()`, no missing or all-zero markers and a nonempty
   singleton proof authority. Preserve the ring, authority, retirement cutoff,
   claims, receipts and effect pages on an ordinary upgrade. Check the private
   application identity and health before exposure.
5. Verify the retained operator and [matching policy](wayfarerctl.md#first-planning-receipt-upgrade)
   outside the restored data. On managed hosts verify exact files, mounted
   policy and proxy image. On external hosts serve the generated policy over
   trusted HTTPS before exposing the app. Overwrite the verification header
   at the trusted peer and exclude alternate listeners. Test the final routed
   paths after rewrites, including case, escapes and repeated separators.
   Keep the service private on any mismatch.
6. Reopen only when every possible writer enforces the comparison or is
   fenced. Record the node set, drain, artifact hashes, migration, policy,
   public probes, activation time and restart settings. Keep the same checks
   on start, restart and resume. A successful health check alone is insufficient.

### Interrupted activation and degraded recovery

Use the recorded operation and retained executable. Before migration and
activation an authorized abort may leave the original installation unprotected.
After migration may have begun, use the supported recovery path. Once writes
are possible preserve any acknowledged data and reconcile uncertain outcomes.
Never edit the floor, swap images or reverse migrations to bypass recovery.

Both `segment-only` and `planning-closed` restrict an incapable restored
writer. They refuse affected Web and bearer requests and permit issuance with
private, no-store HTTP 409 `trip-write-upgrade-required`. This includes Notes,
Planning, combined saves, Apply, Copy and native import. Shared routes may also
lose name-only edits or new imports temporarily. Independent paths, authorized
reads and supported historical lookups remain available. v1.9.22 cannot supply
later receipt families. Recover forward for normal editing.

[Database restoration](#restore-a-backup) rotates proof authority once per
activated copy, using the recorded restore UUID on resume. Inspection alone
does nothing. Even identical restored Trip markers now give a different
comparison. Keep prior-authority attempts unresolved and avoid automatic
resubmission. A pre-receipt archive may lack both the singleton and its
migration. Keep affected paths fenced until forward migration establishes
authority and markers. A personal file update changes only the destination
comparison and keeps supported history available.

## Plan and apply an update

Supported Compose update history begins at v1.9.21. Update is forward-only and
requires an exact accepted plan.

Plan the latest supported stable release:

```sh
wayfarerctl update --plan
```

Or choose an exact version:

```sh
wayfarerctl update X.Y.Z --plan
```

For a trusted local target:

```sh
wayfarerctl update --bundle /absolute/trusted/bundle --plan
```

Review the plan, then execute only that exact plan hash:

```sh
wayfarerctl update --accept-plan <printed-sha256>
```

The update owner requires a fresh verified quiesced recovery set before migration.
A recent ordinary backup is not silently substituted.

If update is interrupted, use the operation UUID reported by the operator:

```sh
wayfarerctl update --resume <operation-uuid>
```

Abort is allowed only before migration may have started:

```sh
wayfarerctl update --abort <operation-uuid>
```

After migration may have started, old images are **not** database rollback. Follow
the operator's managed restore path instead:

```sh
wayfarerctl update --restore <operation-uuid>
```

Preserve retained releases, images, receipts and held recovery evidence until the
operation reaches a terminal state.

## Restore a backup

Restore is destructive by design, so it is split into planning and explicit
authorization.

Plan the newest owned complete recovery pair:

```sh
wayfarerctl restore --restore-payload /trusted/wayfarer-recovery --plan
```

Or select an owned archive basename:

```sh
wayfarerctl restore <owned-archive-basename> \
  --restore-payload /trusted/wayfarer-recovery --plan
```

After reviewing the plan and confirming controlled custody:

```sh
wayfarerctl restore \
  --accept-plan <printed-sha256> \
  --trust-controlled-backup
```

Restore stages the database, Data Protection ring and Uploads into **fresh
candidate volumes**, validates them offline and only then activates them. It does
not merge key rings, seed replacement data or silently migrate an archive.
When the candidate schema supports Trip receipts, activation writes a fresh
Trip proof authority before the application writer starts. Resuming uses the
same restore operation ID. Keep the restored Data Protection ring for login,
provider credentials and other protected data. Pre-restore Trip attempts
require manual review because they cannot settle against the new database.

For a native or manual restore, keep every application writer stopped and apply
the current migrations through the supported deployment procedure. Then run
the following transaction in `psql` against the **candidate** database before
opening writes. Generate a random UUID once and record it with the restore
operation before running the transaction. Supply that same recorded UUID as
the `trip_restore_authority` psql variable on this run and on any retry.

```sql
\set ON_ERROR_STOP on
BEGIN;
UPDATE public.trip_metadata_proof_authority
SET retired_through = CASE WHEN authority_id = :'trip_restore_authority'::uuid
                           THEN retired_through ELSE clock_timestamp() END,
    authority_id = :'trip_restore_authority'::uuid
WHERE singleton
RETURNING authority_id AS initialized_trip_authority
\gset
COMMIT;
```

Preserve non-revoked Data Protection key files through ordinary rotation for
each continuous database. Expired keys still verify historical Trip permits,
including permits whose receipt history has already been cleaned up.

If restore is interrupted:

```sh
wayfarerctl restore --resume <operation-uuid>
```

`restore --abort <operation-uuid>` is permitted only before a candidate
application writer could have run. After writes may have occurred, recovery is
forward-only. Preserve the candidate and receipts; do not manually repoint volumes.

For complete-host loss, use the clean-host/new-install procedure in the
[reference](wayfarerctl.md#clean-host-disaster-recovery).

## Region, Place and Area receipt upgrade

Quiesce and drain Region, Place and Area writes, including metered Place
resolution, and dependent Editor Planning and Segment writes before deploying.
Apply the current application migrations and resume writes after every
writable node serves `trip-region-place-area-receipt-1` and enforces Editor
dispatch version 3. Preserve unsent input before reloading after cutover.

Keep the existing Data Protection ring and database authority. Clients
recover pending work using the version and route frozen before dispatch.
The claim migration adds an expiring executor record for protected Place
geocoding. Account deletion removes its records through the account cascade.
A lost browser or provider reply can leave a held operation. Use the Editor
or My Trips to check history and current owner state before repeating an edit.

## When a protected operation is unresolved

Update, restore, setup and backup configuration record durable ownership before
irreversible steps. While one of those operations is unresolved, other mutating
commands may refuse to run.

That refusal is a safety feature.

Use this order:

1. run `status` and `doctor`;
2. read the operation UUID and recommended action;
3. preserve deployment files, volumes and recovery evidence;
4. resume/abort through the **same owning command** when permitted;
5. do not edit receipts, lock files, generated deployment files or volume pointers.

If the state is contradictory or marked unsafe to resume, stop and preserve it for
administrator investigation.

For uncertain [update authorization](wayfarerctl.md#reading-acceptance-diagnostics),
consult the exact retained executable. Compare active and historical operations,
their owners, phase, writes possible, restore links, markers and reservation.
A phase 8 update resolved by RestoreAccepted can coexist with a different
unresolved update. A missing or unreadable copy cannot establish safe retry.
If the evidence lookup fails, treat fencing and writes as uncertain. Keep
the affected generation, receipts and held archive intact. Reconcile any
acknowledged writes before considering recovery. Never force progress by
deleting a lock, moving a pointer, reverting the image or repeating acceptance.

## Routine security checks

- keep the public host patched and Docker access restricted to administrators;
- use HTTPS and correct trusted-proxy settings;
- keep registration closed unless intentionally enabled;
- enable 2FA on privileged accounts;
- revoke exposed API/provider credentials;
- verify backups, not just their existence;
- keep the deployment root and backup destination non-world-readable;
- monitor disk capacity before updates/restores.

For user-facing provider privacy and billing controls, see
[Personal location providers](../user/location-providers.md).

[Self-hosting guide](index.md) · [wayfarerctl reference](wayfarerctl.md) ·
[Troubleshooting](troubleshooting.md)
## Segment receipt and Planning dispatch v4 upgrade

This section describes the historical v1.9.23 transition. The irreversible
Planning receipt cutover has its own
[target-operator procedure](wayfarerctl.md#first-planning-receipt-upgrade).

Stop new legacy Web Segment, Planning, and overlapping Region and Place writes
at every public ingress before upgrading. Let admitted requests finish,
including Place address and coordinate resolution. Wait for old writers to
stop before enabling the new paths. Keep the existing proof authority and key
ring on forward upgrade.

The managed Caddy activation writes and verifies the installation-owned
`trip-dispatch-minimum`, `trip-dispatch-v4.Caddyfile`, and
`trip-dispatch-closed.Caddyfile` in the installation root before exposure.
These files belong to the served origin. Keep them across failed activations,
restarts, application rollback, and database restores. A restored release
without Segment receipt support uses the closed policy for Web Segment and
Planning writes. Receipt lookups and other authorized reads remain routable.
For a protected receipt restore, keep the usual proof-authority rotation.

For an external-mode Compose installation, generate the administrator-operated
Caddy site with `wayfarerctl ingress-policy capable` or
`wayfarerctl ingress-policy closed`. Set Caddy's `PUBLIC_HOST` to the installation
hostname and `WAYFARER_UPSTREAM` to its loopback app address and port. Serve the
site with valid TLS and route every client through it. Keep its configuration
outside application storage and remove other public routes to the app. The
operator checks the actual HTTPS origin for the configured mode and live
refusal of obsolete requests before publishing the loopback service.

Use `capable` before fresh v4 setup. During a v3 upgrade, quiesce external
access first. Leave the gate closed while a v3 writer can receive traffic.
Switch to `capable` once the operator has fenced the old writer and completed
private v4 postflight. If activation reports the mode mismatch, install the
matching policy and run `update --resume` with the same target operator.
Set `closed` before recovering to v3. Start and restart verify the retained
floor and the appropriate proxy mode. Local purge retains the origin's floor.

For manual ingress, persist the equivalent floor and closed route policy
outside the application and its restored storage. Keep alternate app ports
private. On every path to an incapable writer, refuse POST, PATCH, PUT and
DELETE under `/api/trips/{tripId}/editor/segments` and
`/api/trips/{tripId}/editor/planning`, including nested paths. Return HTTP 409
with `trip-write-upgrade-required` for these refused requests. Use the closed
policy until the drain, the provider-duration migration, and capability of all
writable nodes have been verified. If ingress policy cannot be verified, keep
affected write paths closed.

Remove any incoming `X-Wayfarer-Verified-Trip-Ingress` header at the proxy.
When the above conditions are verified, set it to `4` on proxy-to-application
requests from the explicitly configured `TrustedProxy:Addresses` peer.
The application advertises dispatch 4 only on the qualified owner graph.
It requires dispatch 4 on the retained Planning PATCH and refuses the
superseded Segment writers. Never add an unverified hop to the trusted proxy
address list. Verify the owner response and send one suspended legacy Segment
and Planning request through the restored ingress before allowing traffic.
