---
title: Advanced native and manual deployment
---

# Advanced native and manual deployment

This page is for administrators who deliberately run Wayfarer directly on the host
instead of using the supported Compose/`wayfarerctl` production path.

Native deployment gives you full control over systemd, PostgreSQL, Nginx and
browser/runtime provisioning, but you also own their compatibility and recovery.
For a new production installation, prefer [guided self-hosting](index.md).

**Automated migration from an existing native/systemd installation to Compose is
not currently supported.** Do not treat `wayfarerctl update` as a native migration
tool.

## Native deployment responsibilities

You own:

- the .NET runtime/published application;
- Node/npm on the **build host** for the Trip Editor;
- PostgreSQL with PostGIS;
- schema migration and reference seeding;
- the initial protected administrator bootstrap;
- systemd service identity and environment;
- reverse proxy and TLS;
- trusted forwarded-header configuration;
- writable data/cache/log/temp roots;
- version-matched Playwright Chromium and its OS libraries;
- backups of database, Uploads and the complete active Data Protection key ring.

Production web startup intentionally does **not** migrate, seed or create/reset the
administrator.

## Platform and dependencies

The current project baseline is .NET 10 and Node 24. Native/manual deployment uses
PostgreSQL 18 with PostGIS.

Ubuntu 24.04 is the primary maintained Linux baseline, but a native operator must
verify package names and runtime dependencies for the chosen distribution.

A practical native host needs:

- a dedicated service account;
- ASP.NET Core Runtime 10.0.16 or later supported stable 10.0 patch (SDK on the build host);
- PostgreSQL + PostGIS;
- Node 24.22.1+ within Node 24/npm on the build host and browser-provisioning host;
- Rust 1.90.0, C/C++, CMake and NASM on the native build host for the image helper;
- `util-linux` providing `/usr/bin/prlimit` on the runtime host;
- a reverse proxy such as Nginx;
- enough disk for application data, caches, imports, logs and backups.

Before HTTPS acquisition, update the host's CA package through the distribution's
signed package manager, including existing hosts. Noble requires at least
`20260816ubuntu0.24.04.1`; Bookworm requires at least `20250419~deb12u2`.
Other distributions require their incident-corrected package. Native .NET and
self-contained operator/recovery executables use host trust on Linux; replacing
the executable does not replace that store. Run `bash deployment/check-trust.sh`
on runtime hosts and `bash deployment/check-trust.sh --node` on build/provisioning
hosts before NuGet, Cargo, npm or browser downloads. The check rejects G3 and
requires ISRG Root X1 as a positive control; custom trust policies require their
own qualification. Existing Node/npm installations are checked too; repair an old
installation rather than accepting it merely because it is on PATH.

Supported offline `database migrate` prepares and verifies current history before
activation. Use the **same executable, runtime and globalization configuration** as
the service. `history-data status` remains available for read-only diagnosis.
History qualification admits loaded stable .NET major 10 releases at or above
10.0.13, including later minor/patch releases, with the reviewed artifacts and ICU
profile, independent of host paths or machine identity. Older versions and other
majors remain unsupported. A package
version or SDK label does not identify the runtime actually executing the service.
Other globalization profiles need qualification; failure stays local to
affected history operations and cannot be repaired by rebuilding. This admission
does not waive #915 security-release requirements. Stop old processes and follow
[history maintenance](../maintainer/history-preparation.md#servicing-dependency-changes):
R1's real timezone and parser changes select both old generations for preparation,
whereas qualified compatible servicing preserves rows/checkpoints. The target
application makes these decisions during maintenance; ordinary startup does no
automatic backfill.

## Create a service identity

Use a dedicated unprivileged account, for example:

```sh
sudo useradd -r -s /usr/sbin/nologin wayfarer
```

If you intentionally need a home directory for service-owned state, create it
explicitly and restrict it to that account.

Do not run the web process as root.

## Prepare PostgreSQL

Create a dedicated database and application role, then enable the required
extensions.

Representative SQL:

```sql
CREATE DATABASE wayfarer;
CREATE USER wayfareruser WITH PASSWORD 'replace-with-a-protected-secret';
GRANT ALL PRIVILEGES ON DATABASE wayfarer TO wayfareruser;

\c wayfarer
CREATE EXTENSION IF NOT EXISTS postgis;
CREATE EXTENSION IF NOT EXISTS citext;
GRANT ALL ON SCHEMA public TO wayfareruser;
```

Store the connection string through protected host configuration, not in committed
`appsettings*.json`.

For systemd, ASP.NET Core environment variables use double underscores:

```ini
Environment="ConnectionStrings__DefaultConnection=Host=localhost;Database=wayfarer;Username=wayfareruser;Password=..."
```

## Build and publish

From a trusted source checkout on the build host:

```sh
dotnet restore
dotnet tool restore
dotnet frontend build
npm ci
npm run build
dotnet publish Wayfarer.csproj -c Release -o /absolute/publish
```

The native Linux AMD64/ARM64 build also bundles `image-helper/wayfarer-image` and
its complete third-party notices. Build on the target architecture and retain the
helper executable mode; do not grant the service write access to its payload.
See the [image helper contract](../../tools/image-helper/README.md) for prerequisites,
containment, dependency versions and rollback. Native Windows image processing
is unsupported; use WSL2 for the complete development path.

Validate the **published** output, not only a source-tree Production run. Published
static-web assets and the Trip Editor manifest must be present.

Deploy the published tree to a root-controlled location such as
`/var/www/wayfarer`, readable by the service identity.

## Prepare runtime storage

The Linux Production defaults use:

```text
/var/lib/wayfarer
/var/cache/wayfarer
/var/log/wayfarer
/tmp/wayfarer
```

The service user needs appropriate access to the runtime-owned portions. In
particular, prepare the Uploads/import path beneath the selected DataRoot before
startup.

Prefer explicit ASP.NET Core environment variables or a protected production
configuration source when changing these roots.

### Legacy native storage

Older native installations can still contain same-host compatibility references
beneath historical `Uploads`, `TileCache` or `ImageCache` trees.

Do **not** delete those directories merely because newer writes use externalized
storage roots. Old database rows can still reference legacy upload paths and cache
state can still be retired/replaced through normal application behavior.

Cross-host/native-to-Compose conversion of those references requires deliberate
migration; startup does not rewrite them for you.

## Data Protection key ring

Personal provider credentials and other durable protected payloads require the
complete active ASP.NET Core Data Protection key ring.

Native resolution follows this order:

1. nonblank `DataProtection:KeyRingPath` / `DataProtection__KeyRingPath`;
2. otherwise `Storage:DataRoot/data-protection`;
3. if only the previous platform default contains ordinary `key-*.xml` files,
   keep using that ring in place;
4. if both distinct defaults contain keys, fail closed.

Do not merge key rings or choose one by file age.

The stable Data Protection application name is `Wayfarer`. Existing explicit
native overrides such as:

```text
/home/wayfarer/.aspnet/DataProtection-Keys
```

remain authoritative until you intentionally migrate them.

Back up PostgreSQL and the **complete resolved active key ring together**. Restore
the ring with the service user's expected ownership and restrictive permissions
before starting the application. Database-only recovery can leave stored provider
credentials permanently unreadable.


### Activate Trip receipt v2 with all writers stopped

Before updating to the first v2-capable release, quiesce incoming writes and
stop every Wayfarer application process and catalogue cleanup scheduler sharing
the database. For the supplied native service, use `sudo systemctl stop wayfarer`
on each host and verify that the old processes have exited and their database
transactions have drained. Keep ingress closed until every writable instance
runs the v2-capable build. A rolling activation across old and new writers would
allow an old cleanup or cookie write to bypass the new locking and write fence.

Keep the active key ring, database proof authority, retirement cutoff and
receipts through this ordinary update. Apply the [Trip replacement cutover](operations.md#trip-replacement-cutover)
on every host in this same outage, including the private database checks.
Preserve unsent work in older tabs before any reload. On [database restore](operations.md#restore-a-backup)
run the recorded authority rotation before permitting writers. Retained v1 operation proofs still recover
through their original routes. A fresh owner read gives the current state of an
earlier unprotected write.

### Prepare legacy protected credentials before stable-identity activation

Older native installations can contain provider credentials protected under the
previous content-root-derived application identity. The current stable runtime
reads only the stable companion identity.

Before activating a release that expects the stable identity:

1. stop/quiesce the old service while it is still running from its original
   readable content root and key-ring configuration;
2. back up PostgreSQL and the complete resolved active key ring together;
3. apply the additive credential-companion schema migration if it is still absent;
4. from that same service account, working/content root and ring configuration, run:

```sh
dotnet Wayfarer.dll data-protection prepare-stable-identity
dotnet Wayfarer.dll data-protection status
```

Require exit 0 from `status` and **Activation-ready: True** before starting the
stable-identity web runtime. Then take another paired database + complete-ring
recovery set.

If the database was already prepared, do **not** rerun preparation blindly. With the
service stopped, run only:

```sh
dotnet Wayfarer.dll data-protection status
```

and require the intended ring plus activation-ready state.

These offline commands disable automatic key generation and do not contact
providers. Preparation is transactional and fills only missing stable companions;
it fails closed on unreadable, mismatched or inconsistent credential state.

If the old content-root identity is already lost, moving the key files to a new
root does not recreate it. Restore the readable source identity or re-enter the
affected credentials deliberately.

After stable-identity credential replacement or revocation, rollback to an older
legacy reader may no longer be able to read those credentials. Recovery then needs
the matching pre-change database + complete-ring set or credential re-entry.

## Run maintenance before Production startup

From the published directory, under the same service identity/configuration used
by the web process:

```sh
dotnet Wayfarer.dll database migrate
dotnet Wayfarer.dll database seed
dotnet Wayfarer.dll admin bootstrap <username> --stdin < /protected/password-file
```

For an existing administrator whose password must be recovered:

```sh
dotnet Wayfarer.dll admin reset <username> --stdin < /protected/password-file
```

Use protected stdin, not a password in argv or shell history.

The Production password policy requires at least 15 characters with uppercase,
lowercase, a digit and a non-alphanumeric character.

`database migrate` completes EF/Quartz maintenance and automatically ensures both
history generations before returning success. It shows bounded preparation counts;
large histories extend the offline window. Keep writers stopped and allow disk/WAL
headroom. Run the web service only after maintenance/seeding/bootstrap succeed.

## Provision Playwright Chromium

**Before upgrading native Linux ARM64**, qualify the [sandbox prerequisite](#native-linux-arm64-sandbox)
as the service identity on the staged release. Use separate, administrator-controlled
release and browser directories. Substitute those paths throughout the examples
below, including the unit. Do not reuse the previous browser cache for staging.

PDF exports and public map thumbnails use the Chromium version matched to
Wayfarer's Microsoft.Playwright package.

The #939 source update selects Playwright 1.64.1 and Chrome for Testing/headless
shell 156.0.8078.4 (revision 1248), replacing 1.63.0 / revision 1243. When adopting
a release containing it, rerun that release's installer below; an older browser
cache or a development npm installation does not provision the service. Required
OS libraries and the Linux x64/ARM64 support boundary are unchanged.

The application does **not** download or install Chromium during startup or a PDF
request.

After publishing the current source, use the explicit maintenance command in that
published application. It calls the
[supported Playwright .NET installation API](https://playwright.dev/dotnet/docs/browsers#install-browsers-via-api)
from the release's own package and returns the tool's exit status before any web,
database or logging startup. No SDK or PowerShell is needed on the runtime host.
Older published applications without this command must be updated to a release
that includes it before using these instructions.

Install Linux OS libraries with root privileges, then download the matched bundle:

```sh
bash deployment/check-trust.sh --node
# Use an absolute patched Node path available to root; keep the release's own CLI.
provisioning_node="$(command -v node)"
sudo env PLAYWRIGHT_NODEJS_PATH="$provisioning_node" \
  dotnet /var/www/wayfarer/Wayfarer.dll playwright install-deps chromium
sudo env PLAYWRIGHT_BROWSERS_PATH=/opt/wayfarer-browsers \
  PLAYWRIGHT_NODEJS_PATH="$provisioning_node" \
  dotnet /var/www/wayfarer/Wayfarer.dll playwright install chromium
```

Append `--dry-run` to the install command to preview downloads. Use
`playwright install --with-deps chromium` to combine dependency and browser
installation with the required privileges. `install-deps chromium` uses the
distribution package manager on supported Linux hosts, including the ALSA library
that supplies `libasound.so.2`. Generated vendor installer scripts may be present
in the publish tree; Wayfarer's provisioning workflow does not execute them.

Give the service read/execute access to the browser bundle and configure:

```ini
Environment=PLAYWRIGHT_BROWSERS_PATH=/opt/wayfarer-browsers
```

Do not substitute an arbitrary system Chromium when the release expects a
version-matched Playwright bundle.

Keep temporary browser profiles outside the publish tree.

### Native Linux ARM64 sandbox

Check `uname -sm` for `Linux aarch64` on a native host. Wayfarer explicitly
enables the Chromium renderer sandbox there. It omits `--no-sandbox` and keeps
`--disable-dev-shm-usage` (temporary files, also supplied by Playwright) and
`--disable-gpu` (the existing graphics path). Leave `DOTNET_RUNNING_IN_CONTAINER`
unset in native units and environment files. Only the exact value `true` inherited
by the shipped .NET image selects the ARM64 container behavior. Native AMD64
and other platforms are unchanged. Neither Docker architecture nor wayfarerctl
needs this profile or any new configuration. See [container isolation](../maintainer/application-container.md#chromium-and-isolation).

#### Prepare and verify the installation

1. Use root-owned, version-specific paths on a trusted filesystem. Before installation
   check every ancestor including the provisioning Node and CLI paths with
   `namei -l` and inspect ACLs. Reject writable ancestors, aliases, bind aliases,
   symlinks in the executable path, hard-linked executables and mutable payloads.
   Even `/opt` can be writable on some hosts. Stop if another user can replace
   any component. Keep the profile and all its ancestors under the same controls.
2. Use a private service group. Check `getent group wayfarer` and primary group
   membership with `getent passwd`. Only the dedicated service may belong.
   Create the new bundle directory with `sudo install -d -o root -g wayfarer -m 0750`
   followed by its absolute path. Install as above, then check the resulting
   tree as root. The following example assumes a root shell with `app` and
   `bundle` set to the absolute staged directories. Use the actual revision
   and architecture from the release. Stop on any mismatch.

```bash
set -eu
metadata="$app/.playwright/package/browsers.json"
jq '.browsers[] | select(.name=="chromium-headless-shell")' "$metadata"
rev=$(jq -er '.browsers[] | select(.name=="chromium-headless-shell") | .revision' "$metadata")
driver="$app/.playwright/node/linux-arm64/node"
shell="$bundle/chromium_headless_shell-$rev/chrome-headless-shell-linux-arm64/chrome-headless-shell"
test "$(realpath -e "$shell")" = "$shell"
test "$(stat -c %h "$shell")" = 1
namei -l "$driver" "$shell"
test -z "$(find "$bundle" ! -type l \( ! -user root -o -perm /022 \) -print -quit)"
chown root:wayfarer "$bundle" "$shell"
chmod 0750 "$bundle" "$shell"
file "$driver" "$shell"
sha256sum "$driver" "$shell"
sudo -u wayfarer "$driver" --version
sudo -u wayfarer "$shell" --version
sudo -u wayfarer ldd "$shell"
sudo -u wayfarer test ! -w "$shell"
sudo -u nobody test ! -x "$shell"
```

Record the canonical shell path, versions, ARM64 architecture and hashes.
Check all library targets and links. If the bundled Node lacks execute permission,
correct its mode as administrator before making the publish tree read-only.
Give the service a private, writable external `TMPDIR` with adequate space.
Keep the bundle and driver read-only to the service.

#### Decide whether a scoped Ubuntu permission is necessary

Exercise both captures on a staged instance with isolated data and the intended
unit restrictions. If the sandbox works, no new profile is needed. On Ubuntu
24.04 inspect `aa-status`, `sysctl kernel.apparmor_restrict_unprivileged_userns`
and `journalctl -k -b` for a user namespace transition followed by an AppArmor
denial. Keep the global restriction enabled. For an otherwise unconfined
service requiring this exception, an administrator can use the following
[qualified model](https://github.com/stef-k/Wayfarer/issues/681).
Replace the name with a unique revision-specific name and the whole path with
the verified literal absolute shell path. Use plain path components without
spaces, variables or pattern characters.

```text
abi <abi/4.0>,
include <tunables/global>
profile wayfarer-shell-REV /REPLACE/WITH/VERIFIED/chrome-headless-shell flags=(unconfined) {
  userns,
}
```

This permission follows the path, without UID or digest binding. Every permitted
caller, including a compromised service, can invoke the executable. Account for
inherited execution by children. The profile itself provides no Chromium
confinement. Never authorize a directory, Node or dotnet, grant capabilities,
install privileged helpers, weaken existing confinement or relax global policy.
Stop and escalate any conflict or need for broader permission.

Inspect loaded names and existing policy sources, including attachments and
patterns, for conflicts. Stage a new root-owned mode 0600 file outside the
autoload directory. Check syntax with `sudo apparmor_parser -Q -K "$profile"`.
After review install it under a new name in `/etc/apparmor.d/` for persistence,
set `profile` to that file and use `sudo apparmor_parser -K -a "$profile"`
to add it without replacing an existing profile. Verify the AppArmor service
loads it at boot. Wayfarer never manages policy.

#### Verify, recover and retire

Restart the staged unit. As an anonymous visitor request a cold public
`/Public/Trips/{id}/MapSnapshot` and decode the new 800×450 JPEG. As the
owner export a private trip via `/Trip/ExportPdf/{id}` and check its text and
map. During capture confirm the service UID, browser executable and, where used,
profile name via `/proc/PID/attr/current`. Check the live renderer against its
browser for separate user, PID and network namespaces, additional seccomp
filtering, NoNewPrivs and zero effective capabilities. Confirm the global
restriction remains unchanged. Repeat service and capture checks after reboot.

If a launch fails, new thumbnails can be unavailable and PDF returns 503 with
a ten-second retry hint. Existing valid cache entries survive. Other functions
remain available. There is no unsandboxed retry. Check the release metadata,
bundle and `ldd` output for missing binaries or libraries, then service access,
mount execute flags, temporary space and permissions. Review namespace limits,
AppArmor denials and systemd restrictions such as `RestrictNamespaces`.
Correct the prerequisite, restart for changed unit settings and request a new
capture. Keep raw browser logs and private trip data out of support reports.

For each upgrade recheck paths, ownership, digests and release metadata. Stage
and verify any new exact permission before switching. Keep the previous verified
release, bundle and matching permission together for a bounded rollback window.
Limit overlap to those two installations. To roll back, stop the new unit,
restore compatible data as required below, restore the previous release and
bundle settings, then restart and verify. After the window, stop obsolete users
of the old shell, unload only its dedicated profile with
`sudo apparmor_parser -K -R "$old_profile"`, verify removal and unchanged global
restrictions, then retire its persistent file and obsolete bundle. Recheck
the active captures.

## Configure systemd

Representative service:

```ini
[Unit]
Description=Wayfarer
After=network.target postgresql.service

[Service]
User=wayfarer
WorkingDirectory=/var/www/wayfarer
ExecStart=/usr/bin/dotnet /var/www/wayfarer/Wayfarer.dll --urls http://127.0.0.1:5000
Restart=always
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=PLAYWRIGHT_BROWSERS_PATH=/opt/wayfarer-browsers
Environment="ConnectionStrings__DefaultConnection=Host=localhost;Database=wayfarer;Username=wayfareruser;Password=..."
Environment="TrustedProxy__Addresses__0=127.0.0.1"
Environment="AllowedHosts=wayfarer.example.com"
Environment="Application__ContactEmail=admin@example.com"

[Install]
WantedBy=multi-user.target
```

If the reverse proxy also connects over `::1`, add the corresponding trusted
proxy entry.

`AllowedHosts` should contain semicolon-separated exact public DNS hostnames.
Do not use URL schemes, ports, wildcard hosts, localhost/private names or IP
literals as public origin identities.

After editing the unit:

```sh
sudo systemctl daemon-reload
sudo systemctl enable wayfarer
sudo systemctl start wayfarer
```

## Configure Nginx or another reverse proxy

Terminate HTTPS at the [public site root](index.md#choose-a-public-address)
and forward to the private Kestrel endpoint. The minimal Nginx example assumes
a single public proxy on port 443. It uses `$host`, which drops an explicit
non-default port. If you already use custom ingress, verify that Wayfarer
receives the full public host and port [before upgrading](index.md#public-and-private-ports).

At this public edge, overwrite client-supplied forwarding headers with the
public hostname, HTTPS scheme and actual client address.

```nginx
server {
    listen 443 ssl http2;
    server_name wayfarer.example.com;

    client_max_body_size 100M;

    location / {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        # Discard any client-supplied attestation on this generic proxy.
        proxy_set_header X-Wayfarer-Verified-Trip-Ingress "";
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto $scheme;

        proxy_buffering off;
        proxy_cache off;
        proxy_read_timeout 3600s;
    }
}
```

This transport example alone cannot open protected Web writes. Before
exposure install the equivalent of the [generated policies](wayfarerctl.md#first-planning-receipt-upgrade)
outside restored storage, including permanent legacy refusals. Restrict the
backend to the configured trusted proxy. Only after verifying every writer
and closure may that proxy replace the stripped value with `6` in capable
mode. Use `4` for segment-only and strip it in closed mode, with the full
fallback refusals in both. If the final routed paths cannot be verified,
leave the origin private.

Use your normal certificate automation.

Wayfarer owns application browser security headers. Do not add a blanket frame
policy at the proxy that breaks intentional public Timeline/Trip embeds.

If you expose direct thumbnail routes through Nginx, keep the existing
`/thumbs/` proxy ordering ahead of generic image rules so Kestrel remains the
authority for those responses.

## First Production start

After maintenance commands and proxy configuration:

```sh
sudo systemctl start wayfarer
sudo systemctl status wayfarer
sudo journalctl -u wayfarer -n 100
```

Open the public HTTPS URL, sign in with the protected administrator created during
bootstrap and enable 2FA.

Keep registration closed unless you intentionally operate an open instance.

## Updating a native installation

Native updates are administrator-owned. For #1054, upgrade the ASP.NET Core
runtime through your distribution or Microsoft package source and publish the
corrected release into a fresh directory. Both steps are required. The host
supplies Identity Core and Stores, while the publish supplies Identity EF and UI.

Under the service environment, check `dotnet --list-runtimes` for both
`Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` at 10.0.16 or a later
supported 10.0 patch. From the target directory run
`DOTNET_HOST_TRACE=1 dotnet Wayfarer.dll version` and verify the release,
selected framework paths and local Identity EF and UI assembly versions.
After switching and restarting, verify the running release and account login.

Before an update, complete the [native Linux ARM64 checks](#native-linux-arm64-sandbox)
where applicable. Then:

1. stop Wayfarer writers;
2. take a database backup;
3. preserve Uploads;
4. preserve the complete resolved active Data Protection key ring;
5. retain the previous release/browser bundle until rollback compatibility is
   understood.

Build/publish the target release separately. Apply its pending migrations while the
old web process and all import/enrichment writers are stopped. The same target
command then prepares current history automatically. Start the target only after
all maintenance succeeds; schema success with incomplete history is a failed upgrade.

A safe outline is:

```sh
sudo systemctl stop wayfarer

# Build/publish target into a staging directory first.
# Run the target's maintenance command with Production configuration.
sudo -u wayfarer dotnet /absolute/staged/Wayfarer.dll database migrate

# Deploy the already-built output while preserving external durable storage and
# any retained legacy compatibility directories still referenced by this install.
sudo rsync -a --delete \
  --exclude 'Uploads' --exclude 'TileCache' --exclude 'ImageCache' \
  /absolute/staged/ /var/www/wayfarer/

# Apply the ownership/read permissions required by your native service layout.
# Keep any retained legacy Uploads/TileCache/ImageCache trees writable by the
# service account while they remain referenced.

sudo systemctl start wayfarer
sudo systemctl status wayfarer
```

Allow a longer offline window for history scanning/preparation and ANALYZE; retain
backups, capacity reserve and writer exclusion. On interruption, confirm the target
maintenance process has stopped and independently verify exact EF/Quartz schema.
If schema is complete, run `database prepare-history` with the same staged target
and protected configuration to resume committed batches without replaying schema.
Do not start the service after a failed/incomplete command. Inspect failures for
missing history indexes/extension privileges, qualified runtime and disk/WAL space.
Manual `history-data` commands remain available for targeted repair; see the
[runbook](../maintainer/history-preparation.md#automatic-maintenance-and-forward-resume).
Restoring a recovery set does not run preparation; repair stale history only as a
separate authorized forward maintenance action.

Adjust ownership/read permissions so the service can execute/read the published
tree but cannot rewrite deployment binaries.

Do not run an old application against a database after an incompatible migration
merely because the old files still exist. Database rollback requires a compatible
verified backup, not just a previous binary.

## Native backup boundary

At minimum, keep a recovery set containing:

- PostgreSQL dump/backup;
- complete active Data Protection ring;
- durable Uploads and import files, including `uploads/profile-photos` below the
  configured DataRoot. Profile photos use the existing writable service-owned
  Uploads tree (0700 directory/0600 files), with no new volume or setting. Back
  up/restore this directory together with the database while writers are stopped
  for a coherent photo recovery point. Online dump plus capture is not atomic.
  Historical backups keep their existing retention; live account deletion does
  not rewrite them. Startup/five-minute cleanup removes restored orphans; a
  missing referenced file gives fallback/404 without silently clearing its pointer;
- enough protected deployment configuration to reconstruct the service.

Capture these with writers stopped when you need a strong cross-component recovery
point.

Caches, thumbnails, logs, browser temp and TLS certificates are not replacements
for durable application data.

## Native troubleshooting

Before moving to 2.0.0, replace any SQL diagnostic queries with journal or
daily file access. See [log retrieval, retention and restore effects](operations.md#read-logs).

Application:

```sh
sudo systemctl status wayfarer
sudo journalctl -u wayfarer -n 100
```

Database:

```sh
sudo systemctl status postgresql
psql -h localhost -U wayfareruser -d wayfarer
```

Proxy:

```sh
sudo nginx -t
sudo tail -n 100 /var/log/nginx/error.log
```

Browser/PDF:

- verify `PLAYWRIGHT_BROWSERS_PATH`;
- verify the release-matched Chromium exists;
- run `ldd` on the executable Playwright reports when diagnosing missing shared
  libraries;
- use `sudo dotnet /var/www/wayfarer/Wayfarer.dll playwright install-deps chromium` to correct
  OS dependencies.

Do not delete a shared browser bundle or Data Protection ring as a generic
troubleshooting step.

## Native-to-Compose boundary

The supported Compose operator does not import a native installation in place and
`wayfarerctl update` does not convert native state.

A future migration must deliberately account for:

- PostgreSQL data/version compatibility;
- Uploads and any legacy absolute upload references;
- complete Data Protection authority;
- application configuration and public ingress;
- service downtime and writer fencing;
- backup/rollback evidence.

Until such a migration path is explicitly supported, keep native and Compose
procedures separate.

[Self-hosting guide](index.md) · [Operations](operations.md) ·
[wayfarerctl reference](wayfarerctl.md)
