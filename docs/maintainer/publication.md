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

## Application release procedure

Use one clean checkout of the prepared source, Git, Python 3.12, authenticated
`gh` and Docker with GHCR read access. Retain the output outside the checkout.
The published event is already public. Complete steps 1–4 before creating it.

1. **Review the candidate.** Follow [Versioning](versioning.md), run
   `python3 -B tools/release/version.py check` and verify the compiled version.
   Require selected PR evidence, ci-gate, independent technical review and
   maintainer acceptance. Reconcile diagnostics. Confirm the prepared commit,
   tree, release notes, accepted database evidence and resolved predecessor
   using [the inspection commands](qualification.md#decide-what-is-missing).
   For compatible servicing update the owning pins and locks, review the
   actual diff and regenerate evidence. No release script or format edit is
   needed for a routine patch.
2. **Authorize qualification.** The owner records the exact source, tree,
   reviewed main workflow revision, target, predecessor and transition on
   #1070. Follow [approval and dispatch](qualification.md#approval-and-regeneration).
   Select one successful full attempt with both native jobs and both clean
   inspections. PR and historical observations cannot substitute.
3. **Check recovery.** For the v1.9.22 replacement use the
   [exercised materials](qualification.md#transfer-the-exercised-replacement)
   and [separate reviewed records](qualification.md#independent-recovery-inputs)
   for external cutover and acknowledged writes. #1064 owns those genuine
   demonstrations. Loss consent requires its own informed decision. Export
   `RECOVERY_APPROVAL` only for replacement.
4. **Review the read-only preflight.** Export the selected comment ID
   `QUALIFICATION_APPROVAL` and `QUALIFICATION_RUN=ID/ATTEMPT`. Use the same
   values for the corresponding repository Actions variables. The following
   check needs contents, issues, Actions and package read access. It refuses
   missing evidence or unproved tag vacancy. Inspect the complete output for
   #1067, including the resolved predecessor, route, run, approvals, immutable
   artifacts and measured native inputs. Require exit zero and one final
   `Wayfarer-Preflight: sha256:…` line. Save it with the decision.

   ~~~sh
   python3 -B tools/release/qualification.py verify
   ~~~

5. **Authorize publication.** With explicit publication authority, put that
   exact line by itself in the reviewed Release notes. Publish once using
   the full approved SHA, stable tag and identical title. For example, with
   `TAG`, `SOURCE` and the external notes file `NOTES` set, use
   `gh release create "$TAG" -R stef-k/Wayfarer --target "$SOURCE" --title "$TAG" --notes-file "$NOTES"`.
   This human action requires contents write. The workflow never creates
   or retargets a tag or Release. Preparation compares the original event
   and live notes with the recomputed decision. Repository variables only
   locate the initial records. Each dependent operation reads the bound
   records again and checks the live authorization. A changed selection
   requires new preflight and human publication authorization. Editing
   notes cannot repair an earlier event.
6. **Verify distribution.** Inspect the matching `application-release.yml`
   run with `gh run view "$PUBLICATION_RUN" -R stef-k/Wayfarer --attempt "$ATTEMPT"`.
   Require both anonymous pulls, index, both asset sets, pre-acquisition
   verification, fresh public setup, fingerprint, doctor and stop on both
   architectures. Check `python3 -B tools/release/version.py check --require-tag --require-github-release`.
   Keep the [applicable lifecycle witness](#post-publication-continuous-lifecycle)
   separate. Preserve evidence before expiry.
7. **Stop on uncertainty.** Before publication, restore read access or
   regenerate an authorized full pair and affected recovery evidence.
   After the public event use [reconciliation](#publication-continuity-and-reconciliation).
   Missing pending evidence or ambiguous remote state never permits a retry.

## Authorization and release identity

The only application publisher is `application-release.yml` on a published
stable Release in the official repository. Configuring Actions variables
requires repository variable management access. Dispatch requires Actions
write. The approved candidate receives contents read. Clean inspection and
release admission use read access to contents, issues and Actions as needed.
Preparation and native build add package read. Only `publish` and
`publish-index` have package write. Only `upload` has contents write.
The checkout-free installer has no GitHub token permissions.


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
ARM64 manifests. The read-only native matrix builds and smoke tests each architecture.
It compares the resolved runtime packages and application dependency graph
with the normal candidate. The same-attempt writer verifies the saved archive
hash and loaded config against the tested record. It never runs the image.
The index step binds the exact anonymously qualified native digests.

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

### Publication continuity and reconciliation

The retained `application-preparation-ATTEMPT/preparation.json` binds the target
`releaseId`, exact tag and source revision to `predecessor` (release ID, tag, source revision, asset IDs, sizes,
digests and fingerprints keyed by platform). The workflow passes the same JSON
as `APPLICATION_PREPARATION`. Its `nativeAttempt` identifies the preparing
run and attempt. Direct `image.py publish` requires the official workflow's
`publish` job in that same attempt. Standalone `prepare` can inspect compatibility
and registry availability but emits no native write authority. Never copy
runner variables or hand-author a decision. A selective read-only `qualify`
retry may reuse preparation and the matching pushed digest record. Index
and stable bundle commands still require the trusted decision, matching
upstream records and current authority. Keep the event, reviewed preflight, decision,
tested images, native publications and anonymous checks, index, intended
archives, completed receipts and public installation results together.
Recovery transfers and tested image artifacts request seven days. Other
artifacts follow repository retention. Check actual expiry. Archived copies
support investigation only. Admission still needs the live immutable uploads.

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
The verification job matches both completed receipts to live asset IDs,
sizes and digests before public acquisition. If public setup alone fails,
repeat verification with its dependent setup jobs in the same attempt.
Setup checks the event, source and bootstrap digest before execution,
then checks the acquired and installed fingerprints. Do not reuse older publication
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

The read-only assembly job checks the normal candidate's SDK, resolved
payload packages, compiled application contract and operator protocol.
It measures actual stable bytes separately. Changed inputs require fresh
qualification. A separate stable build cannot establish byte equality with
the disposable candidate. The writer consumes only the retained pending
record and its four files. It never builds or runs a transferred executable.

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

The existing AMD64 witness starts specifically at v1.9.21. For an authorized
compatible target use `gh workflow run public-lifecycle-acceptance.yml -R stef-k/Wayfarer --ref main -f target="$TAG"`.
Check the actual source boundary first. This cannot prove a different
predecessor such as the v1.9.22 replacement.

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
