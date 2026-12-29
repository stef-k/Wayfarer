---
title: Troubleshoot a Wayfarer instance
---

# Troubleshoot a Wayfarer instance

Start with the symptom, make the smallest safe observation, then follow the owning
recovery command. This page intentionally does not duplicate the full
[wayfarerctl reference](wayfarerctl.md).

## First safe checks

For an existing installation:

```sh
wayfarerctl status
wayfarerctl doctor
```

Then inspect only the relevant logs, for example:

```sh
wayfarerctl logs wayfarer --tail 100
wayfarerctl logs db --tail 100
```

Do not begin by deleting containers, volumes, lock files, lifecycle receipts or
generated deployment files.

## Missing log messages

From 2.0.0, a SQL diagnostic table stops updating even if it worked before.
Check [Admin Logs or service output](operations.md#read-logs). For a specific
account change, search Admin Audit Logs by actor or action instead.

1. Match the time and search for the same `RequestId` across request messages.
   For a background import check Admin Jobs and search for the import number
   (for example `ImportId 42` or `import 42`). Background and startup events
   may lack a request ID. Log levels can exclude informational messages.
2. Check the configured log directory, volume mount, free space and service
   account permissions. Failure to create the directory or open today's file
   for append stops startup. PostgreSQL outages can still block readiness,
   jobs, Admin access and data operations even when logging works.
3. Compare the daily file with service output. Runtime disk or permission
   failures can be silent. A file at 1 GiB can miss the rest of the day.
   Preserve surviving copies promptly. There is no replay of missed events.

## Setup failed

### “Setup has not started”

The attempt failed before canonical installation state was committed.

Correct the reported cause and rerun the **same plain setup command**, including
the same options:

```sh
sudo ./wayfarerctl setup
```

Typical causes are:

- GitHub/GHCR/Caddy registry connectivity;
- missing release asset;
- image pull failure;
- host/Compose prerequisite failure;
- port/network conflict;
- integrity/ownership refusal.

Verified downloads or private preparation may remain and can be reused. Do not run
`setup --resume` merely because a private staging directory exists.

### Listener checks

Exit 2 with a listener message means setup stopped at an IPv4 prerequisite.
Earlier acquisition and verification may already have run. Managed setup probes
wildcard TCP 80, TCP 443 and UDP 443 in order. External setup checks loopback
TCP on the configured port. Each probe closes immediately. Docker still
arbitrates publication at startup.

- Only a bind conflict confirms an address-in-use result. Investigate overlapping
  bindings before changing services. Include wildcard and non-listening sockets.
  Only external installations can choose another loopback port.
- For denial, inspect effective bind privileges, low-port threshold and host
  policy. For resource errors, inspect descriptor limits and socket memory.
- For unsupported sockets check host IPv4 and transport support. For unknown
  errors retain the operation, transport, endpoint scope, port and numeric code
  for investigation. Construction can fail before any bind.

A later empty socket snapshot cannot exclude a transient conflict. Do not
terminate a listener to clear this check.

### “Setup has started”

Preserve the installation root, secrets and volumes. Correct the reported cause and
resume:

```sh
sudo wayfarerctl --deployment-root /etc/wayfarer setup --resume
```

If admin bootstrap still needs protected input, enter it at the prompt or use a
protected `--password-stdin` file.

If setup reports that protected state **cannot safely resume**, stop. Do not delete
the state and start over on top of the same volumes. Preserve it for investigation.

## Managed HTTPS does not become healthy

Check:

1. the hostname resolves publicly to this host;
2. ports 80/TCP, 443/TCP and 443/UDP reach Caddy;
3. no other listener owns those ports;
4. outbound HTTPS/DNS works;
5. `wayfarerctl logs caddy --tail 100`;
6. `wayfarerctl doctor`.

Setup requires normal certificate validation. A DNS or ACME problem is not a
successful managed installation.

## External proxy returns 502 or wrong scheme/client

Confirm the application itself is healthy:

```sh
wayfarerctl status
wayfarerctl doctor
```

Then verify your proxy forwards to the configured loopback port and replaces
untrusted forwarding headers with authoritative values. It must preserve the
public Host and support SSE without buffering/timeouts that cut long-lived
connections.

If loopback is healthy, check the [external reverse proxy](index.md#external-reverse-proxy)
at the public HTTPS address. Verify the hostname, port and required Trip policy
even when the first page loads.

## Wayfarer is stopped or unhealthy

Use:

```sh
wayfarerctl status
wayfarerctl doctor
wayfarerctl logs wayfarer --tail 200
wayfarerctl logs db --tail 100
```

If the installation is intentionally stopped and no protected operation is
unresolved:

```sh
wayfarerctl start
```

Do not use `restart` to bypass an unresolved setup/update/restore receipt.

## Database is unhealthy

Check the DB service through `status`, `doctor` and DB logs. Do not attach an
ad-hoc host PostgreSQL client to mutate schema while a managed lifecycle operation
is unresolved.

A restore/update refusal related to schema, image or release identity is not fixed
by manually running migrations. Follow the owning restore/update operation.

## Administrator cannot sign in

First confirm the installation is healthy. Then use exact username recovery:

```sh
wayfarerctl user find admin
wayfarerctl user reset-password admin
```

A not-found result is not permission to guess by email or edit Identity tables
directly.

## Backup command is busy or recovery is refused

Run `status` and `doctor` and identify the active owner.

Common safe actions:

- let a running backup finish;
- resume the interrupted restore/update that owns the exclusion;
- use `backup configure --recover` only when the operator identifies a recoverable
  backup-policy transition.

Never delete `recovery.lock`, transition files or worker reservations to make a
busy result disappear.

## Backup exists but restore refuses it

`backups` is only a bounded listing. Verify the pair:

```sh
wayfarerctl verify-backup
```

Restore can still refuse a structurally valid archive if source/target compatibility,
custody, platform, release or recovery authority does not match. Do not edit the
archive manifest or sidecar to force acceptance.

## Restore or update was interrupted

Use the exact operation UUID printed by the owning command:

```sh
wayfarerctl restore --resume <operation-uuid>
wayfarerctl update --resume <operation-uuid>
```

Abort is allowed only before the operation's writer/migration cutoff. If the
operator refuses abort, preserve the state and follow forward recovery.

For update after migration begins, use the managed restore route rather than trying
to run the old image against the changed database.

## Uninstall final backup failed or was interrupted

A selected final backup must publish and explicitly verify its exact committed
archive before uninstall destructive intent. If either fails, no uninstall
removal starts. The ordinary quiesced-backup path may have stopped the application.

Preserve the destination, host recovery reservation and worker evidence. Follow
ordinary backup recovery or the identified `backup configure --recover` transition;
do not delete locks or reservations. Once that owner is resolved, use `start` if
appropriate and retry the accepted uninstall hash while its plan remains valid.
If authority changed, plan again. A retry before destructive intent may safely
create another fresh set; after intent, the recorded verified set is reused.

## Uninstall or purge was interrupted

Preserve the printed accepted hash and run:

```sh
wayfarerctl uninstall --accept-plan <same-accepted-sha256>
```

The protected receipt records the last durable phase. Replay reconciles exact
absence and continues forward; it never rolls back deletion, repeats the final
backup after authorization, or accepts a replacement resource. A new plan cannot
override an unresolved uninstall.

Normal uninstall's terminal **Preserved** result retains every volume and protected
installation file. Same-hash replay is a no-op success. Use `start` deliberately
to reactivate; use a fresh `uninstall --purge --plan --without-backup` only when
erasure is intended.

### Reactivation reports missing or replaced storage

`start` proves retained volume ownership/identity before Compose can create
services. Keep the Preserved receipt, protected root and remaining volumes. Do not
create an empty same-name DB/application volume or edit its inventory. Investigate
the original volume loss/replacement and recover from the matching backup through
the supported recovery path on a suitable target.

If reactivation started some services but failed health or receipt retirement,
correct that cause and retry `start`; its original retained storage remains the
authority. `restart` and fresh setup cannot bypass the Preserved owner.

### Purge stopped during volume or root cleanup

Deleted volumes cannot be rolled back. Keep the full uninstall receipt and use the
same accepted hash. Partial root cleanup continues from durable volume-removal
authority without requiring already-deleted configuration or secrets. Links,
hard links, unexpected types/ownership, nested mounts and unknown root entries
refuse cleanup; identify the concrete conflict before retrying.

If a full receipt and `uninstall-purged.json` coexist, replay reconciles them only
when their operation/hash/operator authority agrees and the allowed terminal root
shape is proven. The tombstone is committed last; its presence alone is not
permission to discard a conflicting receipt. Do not edit or remove either file.

### Purge refuses foreign or unreceipted Docker resources

A project label or familiar name is insufficient deletion authority. Preserve the
receipt and resources, inspect exact IDs/mounts/labels against protected lifecycle
history, and resolve the actual ownership conflict. Do not relabel resources,
manufacture history or run broad Docker cleanup to bypass refusal.

### Fresh setup refuses terminal state

Successful purge leaves only `releases/`, `operation.lock` and a valid minimal
tombstone. `status` and `doctor` recognize **Purged** and validate that retained
authority without recreating runtime. Same-hash replay requires no Docker access.

Fresh setup consumes the tombstone itself. If it refuses an unresolved receipt,
invalid/conflicting tombstone or contradictory root/Docker residue, preserve that
state and reconcile uninstall first. Never manually delete the tombstone to force
setup. New setup uses fresh secrets and no inherited backup policy; the old
destination remains associated with the old installation and must not be relabelled.

## Protected provider credentials became unreadable

Personal provider credentials depend on both database records and the **complete
active Data Protection key ring**.

If the database was restored without its matching key ring:

1. stop writers;
2. restore the matching complete ring with correct ownership and restricted
   permissions;
3. verify the configured/resolved key-ring path;
4. start Wayfarer and re-check provider settings.

Do not merge arbitrary key rings or choose keys by modification date.

For user-level key replacement or provider limits, use the
[provider guide](../user/location-providers.md). For native key-ring selection,
see [native/manual deployment](native-manual.md#data-protection-key-ring).

## Disk space is low

Check host/Docker/backup destination capacity before update or restore. These
operations intentionally retain old/candidate generations and recovery evidence
rather than deleting them to make space.

Do not remove a failed candidate volume or held emergency backup while its operation
is unresolved.

Rebuildable application caches may be cleared through supported application/admin
controls when appropriate; durable database, Uploads, key-ring and recovery data
must not be treated as cache.

## Maps or tiles fail to load

Check general connectivity and the active tile provider first. If upstream tile
requests return **403 “Referrer is required”**, verify the public host identity
used by Wayfarer.

`AllowedHosts` must contain semicolon-separated **exact public DNS hostnames**, for
example:

```text
AllowedHosts=wayfarer.example.com
AllowedHosts=wayfarer.example.com;www.wayfarer.example.com
```

Do not use wildcards, URL schemes, ports, IP literals, localhost or private-only
names for this public origin identity. Wayfarer derives the origin-only provider
Referer only after the effective public hostname is authorized by `AllowedHosts`.

Also configure `Application:ContactEmail` (environment form
`Application__ContactEmail`) to a monitored address for the tile-provider
User-Agent contact identity. That setting does **not** configure the Referer.

For an external reverse proxy, correct Host/forwarded-header handling as well; a
valid `AllowedHosts` entry cannot repair a proxy that supplies the wrong effective
public host.

## Mobile does not synchronize

For a single user:

- confirm the public HTTPS URL works;
- confirm the API token has not been revoked;
- confirm the user account is active;
- inspect Mobile queue state;
- confirm the server is healthy.

Do not clear the phone queue merely because an export exists. The
[user import/export guide](../user/import-export.md#recover-mobile-queue-and-local-history-safely)
owns recovery/reconciliation.

## Native/manual installation problems

Do not apply Compose recovery commands to a native/systemd installation. Use the
[native/manual guide](native-manual.md), systemd journal, native PostgreSQL and
reverse-proxy diagnostics for that deployment family.

Automated migration from native/systemd to Compose is not currently supported.

[Self-hosting guide](index.md) · [Operations](operations.md) ·
[wayfarerctl reference](wayfarerctl.md)
