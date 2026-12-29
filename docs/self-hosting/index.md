---
title: Self-host Wayfarer
---

# Self-host Wayfarer

This guide is for the person who installs and operates a Wayfarer instance. The
supported production path is Linux with Docker Engine and Compose, managed by the
self-contained `wayfarerctl` operator.

If you only use an existing instance, start with the [user guide](../user/).
If you intentionally run Wayfarer directly under systemd/Nginx instead of Compose,
use the [advanced native/manual guide](native-manual.md).

## Supported production path

Wayfarer supports **Linux AMD64 and ARM64** through the same Compose lifecycle. The
normal installation consists of:

- the Wayfarer application;
- PostgreSQL with PostGIS;
- either managed Caddy HTTPS or an administrator-owned external reverse proxy;
- durable database and application-data volumes;
- retained release/operator state under the deployment root.

The supported Compose lifecycle starts at **v1.9.21**. Current operators reject
public setup/update selectors below that floor. Existing native/systemd
installations are a separate deployment family: automated native-to-Compose
migration is not currently supported.

You do **not** need a source checkout or host installations of .NET, Node,
PostgreSQL, Nginx or Certbot for the supported Compose path.

## Choose a public address

Serve Wayfarer over HTTPS at the root of a domain or subdomain, such as
`https://example.com/` or `https://wayfarer.example.com/`. Give travellers this
public address for [mobile pairing](../user/mobile.md#connect-to-your-instance).
Keep it stable through upgrades and restores so paired phones reach the same site.

If your website already uses `https://example.com/`, give Wayfarer its own
hostname, such as `wayfarer.example.com`. Your website and a blog at
`https://example.com/blog/` can stay where they are. This requirement applies
only to Wayfarer. You can share a server, public IP address and reverse proxy.
Route by hostname and keep all required Wayfarer routes and access controls
in place at the root of its site.

A hostname identifies the site. The part after it, such as `/Wayfarer/`, is a
path. Hosting Wayfarer under a path prefix such as `https://example.com/Wayfarer/`
or `https://example.com/travel/wayfarer/` is unsupported. Even if the proxy
serves the first page, application requests, scripts, pairing and API calls
can go to the hostname root and reach a different application.

## Before you begin

Prepare a host with:

- 64-bit Linux on AMD64 or ARM64;
- Docker Engine using the local `/var/run/docker.sock`;
- Docker Compose v2 **2.24.4 or newer**;
- root or sudo access;
- a filesystem that preserves normal Unix ownership and modes;
- enough disk space for container images, retained releases, backups and your data;
- outbound HTTPS access to GitHub/GHCR and the pinned Caddy image registry.

Remote Docker contexts, Docker Desktop and rootless Docker are outside the accepted
production topology.

For host sizing, measured history latency, protective limits and index-upgrade
requirements, read [Hardware and history performance](performance.md). Its local
workstation measurements do not establish minimum hardware or production capacity.

For **managed HTTPS**, also prepare a public DNS hostname that resolves to the host
and make 80/TCP, 443/TCP and 443/UDP available. If you already operate a reverse
proxy, use external mode instead.

## Download and verify the bootstrap

From the official [Wayfarer Releases](https://github.com/stef-k/Wayfarer/releases),
download the platform archive:

- `wayfarerctl-linux-amd64.tar.gz`, or
- `wayfarerctl-linux-arm64.tar.gz`.

The archive contains the standalone `wayfarerctl` executable, not the full
deployment bundle.

Verify the archive SHA-256 against the **REST asset digest for that exact GitHub
Release** before running it. The adjacent `.sha256` file is useful as an integrity
check, but it is not a substitute for authenticating the Release asset itself.

AMD64 example:

```sh
sha256sum wayfarerctl-linux-amd64.tar.gz
sha256sum --check wayfarerctl-linux-amd64.tar.gz.sha256
tar -xzf wayfarerctl-linux-amd64.tar.gz
chmod +x wayfarerctl
```

Keep the verified bootstrap at a stable root-owned location for later management,
for example `/usr/local/lib/wayfarer-bootstrap/`.

## Run guided setup

From an interactive root terminal:

```sh
sudo ./wayfarerctl setup
```

Bare setup resolves the latest supported stable release for your platform,
downloads and verifies its deployment bundle, pulls the exact immutable container
images named by that bundle, then guides you through:

- public hostname;
- managed or external proxy mode;
- network/loopback choices when needed;
- the initial administrator password.

The administrator password is entered hidden and confirmed. Production requires at
least 15 characters with uppercase, lowercase, a digit and a non-alphanumeric
character.

Setup then performs the protected database/application initialization and does not
report success until the selected ingress path is healthy.

### Install one exact stable version

```sh
sudo ./wayfarerctl setup --version X.Y.Z
```

Use this when you intentionally need an exact supported release. It follows the
same acquisition and verification path as bare setup.

### Use a trusted local bundle

For controlled offline/staging work:

```sh
sudo ./wayfarerctl setup --bundle /absolute/trusted/bundle
```

The bundle must be complete, canonical and trusted, and its exact images must
already be present locally. `--version` and `--bundle` are mutually exclusive.

## Choose an ingress mode

For either mode, enter only the public DNS hostname in `wayfarerctl`, for
example `wayfarer.example.com`. Omit the scheme, port and path.

### Managed Caddy

Managed mode is the simplest public deployment. Caddy owns the public listener and
automatic HTTPS. PostgreSQL remains private.

Setup verifies public HTTPS health before completion. DNS, firewall, port conflicts
and public CA reachability are administrator responsibilities; the operator does
not modify them for you.

### External reverse proxy

External mode runs no Caddy service and exposes Wayfarer only on
`127.0.0.1:PORT` (default 8080). Your proxy must:

- terminate public HTTPS and forward the site from `/` to that private endpoint;
- preserve the public Host;
- replace untrusted forwarded headers with authoritative scheme, host and client
  identity;
- support long-lived SSE responses.

Keep `AllowedHosts` set to the public hostname and trust only the actual proxy
hop seen by Wayfarer. You own public TLS and routing. A successful loopback
check proves only that the app responds privately. Route every client through
the required [Trip ingress policy](wayfarerctl.md#first-planning-receipt-upgrade).
Where required by the target release, the operator also verifies the policy
and rejection of obsolete writes over public HTTPS before exposure.

### Public and private ports

Use standard HTTPS on port 443. The loopback port connects the proxy to the
app and never belongs in the address you give travellers.

Pairing preserves an explicit public port such as `https://travel.example.org:8443/`.
Managed HTTPS and the external Compose Trip policy checks for Wayfarer 2.0.0
use port 443. A site reachable only on 8443 cannot satisfy those checks.
Before upgrading a custom setup, verify the target release's public checks on
443 and test the address travellers actually use. Success on one port does
not verify another.

## Understand installation state

The default deployment root is:

```text
/etc/wayfarer
```

It contains retained releases, generated deployment inputs, secrets, lifecycle
receipts and recovery state. Treat the **whole deployment root** as protected
operator state. Do not edit generated files independently or move retained release
directories to make a command succeed.

After setup, run normal commands through the stable bootstrap so it can select the
correct retained operator:

```sh
/usr/local/lib/wayfarer-bootstrap/wayfarerctl \
  --deployment-root /etc/wayfarer dispatch status
```

See [wayfarerctl reference](wayfarerctl.md#dispatch-and-retained-operators).

## First checks after installation

Run:

```sh
wayfarerctl status
wayfarerctl doctor
```

Then:

1. open the public HTTPS address;
2. sign in as `admin`;
3. enable two-factor authentication;
4. review **Admin > Settings**;
5. leave registration closed unless you deliberately want public account creation;
6. configure and verify backups before treating the instance as durable.

For daily work, continue with [Operations](operations.md).

## What must be backed up

A recoverable Wayfarer instance is more than its PostgreSQL database.

Keep together:

- PostgreSQL data;
- the complete active application-data volume, including Uploads;
- the complete active ASP.NET Core Data Protection key ring.

The key ring is required to decrypt durable protected data such as personal
provider credentials. Database-only backup is therefore incomplete once protected
credentials exist.

Caches and thumbnails can be rebuilt. Recreating log storage lets Wayfarer write
new files but cannot recover past messages. Preserve needed diagnostic files
separately. Before upgrading to 2.0.0, [switch SQL log readers to files or service output](operations.md#read-logs).

Use the managed backup/restore path in [Operations](operations.md#protect-the-instance-with-backups)
rather than assembling ad-hoc copies while writers are active.

## Supported boundaries

The Compose operator intentionally fails closed instead of guessing around
contradictory state.

Important limits:

- uninstall and explicit purge require exact accepted plans; normal uninstall
  preserves every volume for `start`, while purge erases owned local data/configuration;
- automated native/systemd-to-Compose migration is not implemented;
- `start` and `restart` never pull images or run migrations;
- update and restore require explicit plans/authorization;
- restore never treats an old image as database rollback;
- changing secret files manually is not password rotation;
- setup does not manage your public DNS or firewall;
- external-proxy correctness remains administrator-owned.

If a command reports unresolved protected state, preserve that state and follow the
reported resume/recovery action. Do not delete receipts, locks, volumes or generated
files merely to get past a refusal.

## Next steps

- [Operations](operations.md) — routine status, logs, lifecycle, account recovery,
  backup, update, restore and [uninstall/reactivation/purge](operations.md#uninstall-reactivate-or-purge).
- [Troubleshooting](troubleshooting.md) — start from a symptom and the safest first
  check.
- [wayfarerctl reference](wayfarerctl.md) — complete command surface and exact
  safety/refusal semantics.
- [Advanced native/manual deployment](native-manual.md) — source/systemd/Nginx
  installations.

[Documentation home](../README.md)
