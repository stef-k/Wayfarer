---
title: Publication
---

# Publication

This page owns application image/index publication, anonymous distribution
qualification, stable bundle/bootstrap publication, public installation acceptance
and the post-publication lifecycle witness for Linux AMD64 and ARM64.

Start with [Versioning](versioning.md). Database image publication and promotion are
owned by [Production Compose](production-compose.md). Stable bundle publication consumes
that accepted PostgreSQL 18.6 + PostGIS 3.6.4 authority rather than a generic database
tag or development-server identity.

## Authorization and release identity

`.github/workflows/application-release.yml` is the stable application publication
authority. It runs only for a published, non-draft, non-prerelease GitHub Release in
the Wayfarer repository.

Before a registry write, release tooling requires the stable `vX.Y.Z` tag, checked
out source, `Version.props`, compiled application version and published GitHub
Release identity to agree. Application publication also validates the committed
accepted database evidence before building or pushing.

The workflow checks out the exact release source. It does not create or retarget Git
tags or GitHub Releases.

Publication permissions are narrow: image/index writers receive package write access;
the release-asset step receives contents write access; qualification jobs remain
read-only where possible.

## Acquisition prerequisites

Every application publication/qualification job and database publication host job
corrects signed-APT CA packages and runs the existing host trust guard before its
first workflow-controlled setup, API or registry-authentication operation. Public
lifecycle/operator jobs establish the same prerequisite on their fresh runners.
The maintainer accepts GitHub provisioning, runner/action transport, source
resolution and artifact services as platform trust roots; this does not certify
pre-step TLS stores or earlier downloads. See the
[security boundary](../development/security.md#hosted-platform-and-workflow-acquisition).

The public Compose job intentionally has no source checkout. Signed APT correction
and an inline copy of the existing host-only guard establish trust before downloading
the public bootstrap. Its expected SHA256 still comes from the publishing job's
retained artifact receipt and must pass before extraction/execution. Subsequent
public bundle and manifest integrity checks remain required.

These prerequisites do not authorize publication. #915's Caddy replacement has a
separate compatibility and native-qualification preflight below. Release identity,
accepted database authority and create-only publication retain their existing gates.

## Stable image identity and create-only publication

The stable application image is a multi-platform GHCR release with native AMD64 and
ARM64 manifests. Native publication first builds and qualifies each architecture,
then a separate index step binds the exact qualified native digests.

The registry digest is distribution identity. OCI source/revision/version labels aid
inspection but do not replace the digest.

Stable publication is create-only:

- a stable tag must be absent before publication;
- the workflow rechecks absence before the write;
- an existing or ambiguous identity fails closed;
- a dependency/base refresh requires a new application version;
- an interrupted publication is reconciled from retained evidence rather than by
  overwriting or rebuilding the existing stable identity.

Wayfarer does not publish a mutable application `latest` image tag.

### Compatibility before the first write

Create the Release against the full source commit SHA. The release
`target_commitish`, peeled remote tag and source must agree. The read-only
`prepare` job runs `image.py prepare` and `caddy.preflight` once before the
native matrix. Using the hosted Docker client with GHCR `packages: read`,
preparation must confirm that the common application tag and its `-amd64`
and `-arm64` tags are all absent before emitting a decision. Direct
preparation requires the same Docker access. An occupied tag or inconclusive
lookup stops both writers. Each writer still checks the common tag and its
own tag immediately before pushing. Its sibling may already have completed
under the same decision.

The workflow serializes executions for each tag. The initial matrix and any
full rerun consume the fresh preparation from that run ID **and** attempt.
A selective rerun of native jobs with earlier successful preparation output
fails before build, even if the public predecessor has reverted. If no write
completed, reconcile any pending evidence and confirm all three tags are
absent before rerunning the whole workflow. If a sibling completed or the
registry response is uncertain, stop for reconciliation.

The v1.9.21 Compose baseline needs no predecessor. For every later target,
`public_bundle.previous` scans at most ten 100-release pages. It ignores
drafts, prereleases, unrelated tags and earlier unsupported history, including
v1.9.20. Before filtering by version, discovery checks release names and
versioned deployment assets against the tag. Neither bare nor prefixed history
can hide another application version. A transitional release can have its
own deployment archives and unversioned bootstrap assets. Discovery chooses the highest numeric stable
application version below the target **before** checking assets. An empty
or partial higher release blocks both architectures, even if an older release
is complete. Discovery exhaustion,
unavailable evidence, contradictory metadata or incompatible history stop
publication. Never skip to another source.

`public_bundle.resolve(target_tag)` supplies the decision and inspected manifests
to compatibility and qualification callers. It compares listed and exact
release identities and verifies both native deployments, their bootstrap
archives and all four checksum files. Unique uploaded assets must match the
observed sizes and SHA-256 digests. Each bootstrap must contain the operator
from its own deployment. Both deployments must agree on release source and
application index. Preflight checks database, proxy, templates and ordered
migration prefix for each native fingerprint.

For the v1.9.22 Caddy bridge, the shared `caddy-replacement.json` policy permits only
the reviewed old/new Compose hashes; other templates remain exact. Preflight also
requires `caddy-replacement-amd64` and `caddy-replacement-arm64` artifacts from one
successful `tests.yml` run, with matching source workflow identity, complete
compatibility-input hash, exact public source fingerprints, target/recovery owner
and old/new TLS readability. The managed journey checks protected Web Create and
receipt recovery on fresh setup and on the accepted bridge. It also sends a
delayed v1.9.22 Delete through the restored proxy and verifies that the Trip
survives. A generic green job is insufficient. Discovery is
bounded to the latest 30 successful source runs; missing, expired, incompatible or
unavailable evidence fails closed before publication. There is no publication bypass.

Qualification hashes product/tooling inputs separately from release numbering and
prose, allowing a version-only release preparation or merge commit to reuse exact
unchanged compatibility evidence. Native job logs and receipts identify the actual
source/candidate heads and fixture authority. This candidate proof is not stable
public acquisition or production installation acceptance. New stable releases still
need normal version, independent-review, publication and public-acceptance gates.

### Publication continuity and reconciliation

The retained `application-preparation/preparation.json` binds the target
`releaseId`, exact tag and source revision to `predecessor` (release ID, tag, source revision, asset IDs, sizes,
digests and fingerprints keyed by platform). The workflow passes the same JSON
as `APPLICATION_PREPARATION`. Its `nativeAttempt` identifies the preparing
run and attempt. Direct `image.py publish` requires the official workflow's
`publish` job in that same attempt. Standalone `prepare` can inspect compatibility
and registry availability but emits no native write authority. Never copy
runner variables or hand-author a decision. A selective read-only `qualify`
retry may reuse preparation and the matching pushed digest record. Index
and stable bundle commands still require the trusted decision, matching
upstream records and current authority. For read-only predecessor inspection
before preparing a version, run from the repository root

~~~sh
PYTHONPATH=tools/release python3 -B -c 'import json, public_bundle, sys; print(json.dumps(public_bundle.resolve(sys.argv[1])[0], indent=2))' v2.0.0
~~~

This inspects public history only. An unpublished target is valid for this
command. P2 consumes the portable predecessor decision and the two verified
manifests returned by `resolve`. It can recheck that decision without a release
event, target ID or native write authority. Qualification callers should retain the
decision with their own evidence and call `public_bundle.recheck(target_tag,
decision)` before reuse. Rechecking compares the current selection, release,
tag and immutable asset metadata. A matching digest binds the previously
verified bytes. Counters and download times carry no compatibility authority.

Native publication evidence carries that decision through anonymous qualification
(`qualify --inputs image-publication.json`). The index requires both qualified
records to agree. Stable assembly requires `--index image-index.json` and checks
the actual application digest. The new operator acquires the exact predecessor
again and must observe the prepared platform fingerprint before the final
manifest can authorize its singleton source. Public operator selection and
historical repair and promotion rules remain unchanged.

Preparation compares the published event with the exact Release. Each target
observation must retain the numeric ID, canonical API and tag URLs, exact
tag and title, source commit and published stable status. This includes
target entries in every predecessor scan during publication, even drafts
and prereleases. A scan must find exactly one unambiguous target before
it can authorize dependent work. Missing, duplicate or contradictory
observations stop publication even when the predecessor is unchanged.
The baseline needs no history scan and still checks the exact target.

Before each native push, index creation and asset upload, tooling checks
the exact target Release and rechecks the predecessor. The index requires
successful anonymous qualification of distinct native manifests and
configs. Before assembly and again before upload, validate all versioned
application asset names against the target tag before checking the four
native names for occupancy. Sibling assets and supplementary notes can
coexist with the new files. A lone native checksum or bootstrap blocks
publication. The final listing must still show all four names vacant.
The uploader compares local files to the pending hashes before upload,
then verifies the same Release ID, canonical download URLs and all four
uploaded sizes and hashes. Only the completed receipt adds `uploadedAssets`
with the actual unique asset IDs, sizes and digests.
Public setup checks the completed native receipt against the release event
and source before using its bootstrap digest. Do not reuse older publication
records missing the target ID or preparing attempt.

GitHub and GHCR cannot commit atomically. If a check fails or an
operation is interrupted, stop and compare the preparation record, native
publication and qualification records, index evidence and deployment
`publication.json` with the live tags, registry descriptors and public assets.
Keep intended archives and sidecars. Account for sibling writes even when a
job failed. A fresh preparation cannot resume a partial native publication.
Do not rerun with a new decision to fill the missing platform.
Resolve unavailable evidence before deciding compatibility. For
changed authority or occupied identities, reconcile the original bytes and
obtain a reviewed disposition before proceeding. Never rebuild or overwrite
an occupied identity.

## Anonymous qualification

After each native image is published, a fresh runner without package-write permission
uses an empty Docker client configuration to pull exactly the recorded digest.

It verifies native platform, OCI identity, compiled version and the immutable
application/browser runtime checks. The image is never rebuilt in the anonymous job.

A successful push is therefore not yet a public-distribution claim. Anonymous
exact-digest pull and qualification must also succeed. If package visibility prevents
anonymous access, correct the package visibility and rerun only the failed read-only
qualification path; do not rerun a successful create-only publisher.

## Stable bundle and bootstrap publication

Only after application-image qualification does stable bundle publication proceed.

Stable assembly:

- consumes the accepted production database authority from
  `tools/release/database-release.json`;
- selects the exact application native manifest from the published index;
- validates the bundled operator/recovery payload;
- emits a versioned deployment archive and checksum for each native platform;
- emits the small platform bootstrap archive containing the exact bundled
  `wayfarerctl` executable and its checksum;
- records publication evidence for the intended bytes.

Release assets are create-only. Existing versioned archives, checksums or bootstrap
asset names block republishing instead of being replaced. No mutable bundle alias is
introduced.

The public bootstrap is an acquisition entry point; it is not a second application
build.

## Non-mutating validation

PR/source validation uses the same release tooling without stable publication:

~~~sh
PYTHONDONTWRITEBYTECODE=1 uv run --with pytest==8.3.5 python -m pytest tools/release/tests
python3 tools/release/image.py dry-run --output /absolute/evidence/image-dry-run.json
~~~

The dry run builds/qualifies locally and emits candidate evidence. It does not log in,
push an image, create a release, publish assets or establish public availability.

Candidate bundle qualification similarly proves candidate integrity/compatibility
only. Keep candidate and stable claims distinct.

## Public operator acceptance

After stable assets exist, public acceptance runs from fresh native AMD64 and ARM64
runners using the public bootstrap and public acquisition path. It verifies the actual
published bytes rather than injecting an internal bundle, image or executable.

The acceptance boundary includes fresh guided setup and operator diagnosis against
the stable distribution. Failure is release evidence to investigate; it is not
permission to mutate an already-published identity.

Public DNS/certificate reachability and a particular production host remain
installation-specific. Fixture certificate authorities and internal test ingress do
not establish those external facts.

## Post-publication continuous lifecycle

The continuous lifecycle witness is separate from create-only publication and is
read-only with respect to release identities. It exercises a genuine supported stable
predecessor at or above the v1.9.21 floor to a later supported stable target using
released operators, bundles and images, including the required recovery/restore
boundary.

This witness proves the public lifecycle seam it actually exercises. It does not turn
candidate/PR qualification, an unsupported predecessor, or local fixture TLS into
equivalent evidence.

## Evidence boundaries

Retain publication and qualification records for the release beyond transient CI
retention when they are needed to support durable release claims. Evidence should
identify source, version, platform and immutable digests while excluding credentials
and private runtime data.

A green source/PR pipeline proves the checked source and harnesses. Stable release
claims additionally depend on the publication and public-acceptance gates above.
