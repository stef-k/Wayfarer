---
title: Release qualification evidence
---

# Release qualification evidence

Use this procedure before [application publication](publication.md). It grants
no authority to merge, tag, promote the database, publish or migrate a host.
Only an explicitly selected, previously approved `qualification.yml` dispatch
on official main can supply release evidence. PR journeys remain mandatory
when selected by CI and supply regression evidence only. A dispatch cannot
satisfy the PR gate.

After independent review and explicit owner approval, trust that exact
official source to run the operator and observe its behavior on each
disposable native runner. The candidate receives contents read access only.
Keep production credentials and publication privileges off these runners.
Separate clean jobs inspect immutable uploads for omissions, contradictions
and substitution. This procedure assumes the approved code reports honestly.

Controlled tests exercise admission with simulated Actions responses.
Genuine hosted execution and permissions still require #1063 R7. Replacement
also requires independent external and acknowledged-write recovery under
#1064. Neither qualification nor recovery review grants loss consent or
permission to publish. Return to the [application release procedure](publication.md#application-release-procedure)
for preflight and the separate human publication decision.

## Decide what is missing

Use a clean checkout of the intended source with Python 3.12, Git and an
authenticated GitHub CLI. Check the prepared changelog and version. Inspect
the portable predecessor before requesting approval.

~~~sh
python3 -B tools/release/version.py check
git rev-parse HEAD HEAD^{tree}
PYTHONPATH=tools/release python3 -B -c 'import caddy,public_bundle,version; v=version.read_version_state().version; d,m=public_bundle.resolve("v"+v); print(d,caddy.requirements(v,d,m)); public_bundle.recheck("v"+v,d)'
~~~

The structural check uses the production ordered migrations, immutable database,
templates and proxy policy. An ordinary update uses installed-owner protocol 1.
The exact public v1.9.22 replacement uses target-owned update and restore
protocol 2. First Segment and the historical same-proxy v1.9.23 to v1.9.24
Planning promotion use protocol 3. Planning capability still requires retained
schema 3 on a replacement. A same-proxy promotion from v1.9.23 to v2.0.0 is
unsupported. Keep the #758 repair limited to the public v1.9.21 baseline.

| Claim | What establishes it |
|---|---|
| Preliminary compatibility | P1 discovery and structural checks. No executable has run. |
| Normal compiled candidate | Both native builds, image and application identity, original manifest, measured files, inspect and protocol before constructing Sources. |
| Disposable execution | Separate UPDATE_QUALIFICATION operator, measured substitution and exact boundary, observed ingress and recovery. |
| Stable publication | Published digests, anonymous pulls, verified index, newly measured stable bundles and immutable assets. |
| Genuine public acceptance | Clean public bootstrap and applicable installed lifecycle witnesses. |

The native consumer compares the actual selected executable to the target
minimum and both receipt inventories. It reconstructs the release fingerprint,
database profile, resource hashes and retained Planning owner. The normal
candidate remains separate from the disposable operator and modified manifest.
Ordinary inspection includes the installed executable's protocol. It cannot
stand in for a selected replacement or historical promotion.

A numbering change or identical-tree merge needs a new exact qualification.
Retain older results only for the revision and behavior they actually tested.
The approved Git tree covers the full tracked inventory. The normal candidate
also records native runtime and payload input hashes for the stable rebuild.

## Managed diagnostic evidence

Retrieve the attempt-specific native artifacts and diagnostics on both
architectures. Verify identity and digests before comparison. Keep each attempt
separate. Inspect `summary.json` in the matching fresh, bridge, regression or
Planning operations directory. The independent replacement run uses
`controlled.json`. These restricted projections supplement the full successful
fixture records used by the verifier. Keep those records private.

- Command and authentication times are relative milliseconds. Adapter start
  and wait results describe Docker client commands. Check helper exit separately.
  Project and invocation event windows can omit earlier starts, exits, OOM or
  health events. Host socket counts include family, transport, state and
  wildcard scope at setup entry and failure. Publication, capability and
  threshold observations cannot determine the original ARM64 causes.
- Compare initial, joined and forward roles with active update and restore,
  history agreement, owner, protocol, both link directions, archive and target.
  Check phase, writes possible and terminal resolution independently. Valid
  describes the observed fields only. Missing, unreadable, invalid, contradictory
  and unobserved evidence must remain distinct. Markers and reservations cannot
  prove durability or lock ownership.
- Check the original Trip count and exact upload comparison after restore
  and forward acceptance. Keep the ordinary journey independent. In the
  controlled journey verify the probe held byte zero, the scheduler tick probe
  and explicit acceptance both encountered contention, services and generation
  stayed unchanged, then the holder exited before explicit phase 9 acceptance
  with scheduling enabled. This does not identify a historical holder.
- Require the selected plans and protocol throughout. The restored update
  and accepted restore must both be at phase 8. Check `hashMatch` against
  each printed update digest and the independently recomputed typed
  restore digest (`joinedPlanVerified`). Require `recoveryMatch` for
  both update histories, including the originally observed held archive,
  name, content digest and activated backup generation. The forward update must be
  accepted at phase 9. Check for absent active receipts, markers and host
  reservation. The controlled snapshot requires absent forward history
  before acceptance. A partial acknowledgement, EOF or uncertain holder
  exit cannot authorize the next step. Check release request, client exit
  and scoped Docker state separately.
- Check `journeyFailed`, `terminalVerified` and cleanup together. A failed
  summary write emits a restricted console observation and attempts a
  private `unavailable-` fallback. A null exit leaves completion
  unknown. Truncated command output cannot qualify the operator.
- Inspect cleanup outcomes even on failure. Preserve failed attempts. Missing
  required evidence cannot pass. A green PR still requires separately approved
  official-main rehearsal of prepared 2.0.0 from published v1.9.22, with
  independent external and acknowledged-write recovery evidence.

## Approval and regeneration

The official repository owner reviews the full source, tree, workflow and
qualification implementation, including local actions and build prerequisites.
For reviewed main or an approved unmerged official candidate, record a new
unedited owner comment on #1070 containing only the following JSON with the
actual values substituted. Approval covers this qualification alone.

~~~json
{"purpose":"qualification","source":"FULL_SHA","tree":"TREE_SHA","workflow":"WORKFLOW_SHA","event":"workflow_dispatch","target":"v2.0.0","predecessor":"v1.9.22","transition":"replacement"}
~~~

Use the reviewed official main workflow SHA for dispatch. Record the comment
before starting the run. A new source or workflow needs its own review.

Only a maintainer authorized to dispatch Actions should run the next command,
after setting the full approved SHA and numeric comment ID. The workflow reads
contents, issues and Actions. It runs trusted main admission before candidate
checkout and checks the approved tree before candidate setup. The producer
resolves the actual predecessor and compares the requested transition. It
has no package or release write permissions.

Each clean `Inspect ARCH` job verifies the workflow checkout, reads the unique
attempt artifact with Actions read access and runs the native .NET 10 inspector
over JSON only. The operator owns deployment, environment, backup policy,
capacity, original plan hashes and effective staging retry validation. Keep
the controller compatible with the selected product contracts. Ordinary
servicing requires fresh evidence without updating Python policy constants.
An incompatible contract requires review before rerunning. The controller
checks Region UUIDs, fresh and upgraded write intervals, service restart
intent, activation times and certificate validity at the observed handshake.
Retain UTC `tls.observedAt`, `create.startedAt` and `create.acknowledgedAt`
with the associated observations. Keep the queried Trip ID and the issued
permit’s public correlation fields alongside each recovered receipt. Never
retain the attempt proof. Regenerate incomplete observations on both runners.

~~~sh
gh workflow run qualification.yml -R stef-k/Wayfarer --ref main \
  -f source="$SOURCE" -f target=v2.0.0 -f predecessor=v1.9.22 \
  -f transition=replacement -f approval="$QUALIFICATION_APPROVAL"
gh run list -R stef-k/Wayfarer --workflow qualification.yml --limit 10
gh run view -R stef-k/Wayfarer "$RUN" --attempt "$ATTEMPT"
export QUALIFICATION_APPROVAL QUALIFICATION_RUN="$RUN/$ATTEMPT"
~~~

Keep these locators for independent recovery and the
[publication preflight](publication.md#application-release-procedure).
Set repository Actions variables to the same values through repository
settings or `gh variable set NAME --body "$VALUE" -R stef-k/Wayfarer`.
Include `RECOVERY_APPROVAL` for replacement after the owner reviews both
claims. No run or retry is selected automatically.

Each native job uploads one `native.json` in
`qualification-ATTEMPT-amd64` or `qualification-ATTEMPT-arm64`. Keep both
and the owner records through publication and reconciliation. Retention follows
repository Actions settings. Check expiry before scheduling. Downloads are by
immutable ID with size, SHA-256 and exact ZIP inventory checks. Each JSON archive
and member is limited to 4 MiB. The binary handoff below has a separate bound. Job and artifact listings must fit 100 entries.
Both native executions must start and finish inside that attempt. Artifact
creation must fall inside the successful upload step. Diagnostics cannot
replace either success artifact.

| Observation | Recovery |
|---|---|
| Skipped, missing, expired, old schema or mixed retry | Start one authorized full pair. Rerunning a skipping selector cannot help. |
| Access denied, service outage or incomplete listing | Restore read access or service availability. Retry verification. Start a fresh run for an oversized run inventory. |
| Wrong source, digest, manifest, owner, transition or receipts | Stop and reconcile the producer or compatibility decision. Review changed inputs before regenerating. |
| Lost evidence after preparation | Stop. Preserve pending receipts, intended bytes and occupied identities. Reconcile manually before any further operation. |

## Transfer the exercised replacement

Use the approved full manual run above for a replacement requiring external
or post-write evidence. PR jobs omit the binary transfer and cannot
authorize recovery material acquisition.
A rebuilt image or executable at the same commit can have different bytes.

Each manual replacement job saves the single local
`ghcr.io/stef-k/wayfarer:candidate-caddy-SOURCE` image and the exact
`caddy-bridge` release.json and ten deployment payloads after qualification.
This includes the substituted operator and both recovery binaries. Keep
the normal candidate observation separate. No registry push, Release asset,
Docker data root, archive of live state, credential, TLS key or volume belongs
in this transfer. Use only disposable fixtures and treat Actions artifacts as
readable by repository readers.

The job uploads `recovery-materials-ATTEMPT-ARCH` with seven days requested
retention. Check actual availability and expiry for both platforms. Allow up
to 4 GiB per native transfer, including ZIP overhead, and space for both the
ZIP and extracted bytes plus Docker storage on the consuming runner.
The producer records the image tar SHA-256 in native.json. Actions supplies
the immutable ZIP ID, size, digest and creation time inside that job's upload
step. Keep both transfers available through publication.

On a new native Ubuntu 24.04 runner with a disposable Docker 29 engine and
containerd image store, use the same clean approved source. Grant read access
to Actions, issues and contents. Supply GitHub CLI authentication, Python 3.12,
Git and util-linux `prlimit`. Set the approved comment ID and full run/attempt
from above. Leave `RECOVERY_APPROVAL` unset while collecting the first evidence.

~~~sh
export QUALIFICATION_APPROVAL QUALIFICATION_RUN="$RUN/$ATTEMPT"
handoff="$RUNNER_TEMP/wayfarer-recovery-input"
python3 -B tools/release/qualification.py acquire --path "$handoff"
"$handoff/candidate/wayfarerctl" release inspect "$handoff/candidate"
cat "$handoff/materials.json"
~~~

The path must be new. Acquisition checks the pair and predecessor even when
the separate recovery claims are still pending. It downloads the native
platform ZIP by ID, checks its digest, exact inventory, modes reconstructed
from the release contract, every payload hash and the image archive hash.
It loads the image and verifies the local digest, labels, architecture and
compiled version. It runs the transferred operator's inspect and protocol
commands before exposing the output directory. Success here only establishes
inputs for recovery.

For each independent installation obtain the public source bundle from the
verified predecessor decision. Pull the accepted DB and applicable proxy by
their recorded digests. Use the loaded application by its exact platform digest,
`$handoff/candidate` as the target bundle and its operator for the replacement,
joined restore and forward retry. Copy the complete contents of materials.json
into the recovery record's `materials` object. Use the same qualification run
for both claims. Keep the fixture and Docker engine isolated and discard them
after preserving the required observations.

On download or load failure stop and reconcile access, bytes and local Docker
support. If material is missing or expired, obtain authorization for a new
complete manual pair and repeat affected independent observations with that
pair. Renew the reviewed references. An older recovery record cannot move to
a different artifact. After any partial publication follow the occupied-identity
procedure in [Publication](publication.md) before resuming.

## Independent recovery inputs

For replacement, #1064 supplies two separately retained artifacts. The owner
reviews the producing code, actual runs and observations before recording the
following JSON on #1070 as one unedited comment. Replace example IDs, byte
sizes, hashes and paths. Use the comment ID as `RECOVERY_APPROVAL`.

~~~json
{
  "purpose":"recovery", "source":"FULL_SHA", "target":"v2.0.0",
  "external":{
    "workflow":".github/workflows/recovery.yml", "run":51, "attempt":1, "job":71,
    "id":101, "digest":"sha256:HEX", "size":12345, "administrator":"OPERATOR",
    "policies":{"planning":"HEX", "closed":"HEX"}
  },
  "b1":{
    "workflow":".github/workflows/recovery.yml", "run":52, "attempt":1, "job":72,
    "id":102, "digest":"sha256:HEX", "size":12345
  }
}
~~~

### Producer and retained records

These are interface examples for #1064, not a workflow included here.
Use an explicitly authorized official `workflow_dispatch` at the prepared
commit. The owner must review that exact workflow and its exercised inputs.
For each `KIND` of `external` or `b1`, use one native job named `Recovery KIND`,
with the matching Ubuntu 24.04 runner label and successful step
`Upload KIND recovery`. Retain `recovery-ATTEMPT-KIND` with only `KIND.json`.
After upload run a separate clean native job named `Inspect recovery KIND`
on the same architecture. In `Verify controller checkout` verify clean HEAD
against the reviewed workflow SHA. In `Inspect immutable receipts`, use
Actions read access and the .NET 10 SDK to run
`python3 -B tools/release/qualification.py inspect-recovery --kind "$KIND"`.
This reads back the attempt ZIP and validates the typed receipts before
review. Keep all candidate executables off this host.
Record the numerical recovery producer job ID from the attempt's jobs listing. The same
listing, size, digest, interval and retrieval limits apply as for native
qualification. A new job ID on a retry cannot move old observations into it.

Acquire the exercised bytes as described above before capture. Retain the
held and preserved archives with the custodian, outside the public JSON.
Exclude credentials, keys, proof tokens and personal data. Use disposable
fixture identities and UTC timestamps ending in `Z` for the event log.

Each record carries `claim`, representative `platform`, full `context` from
verification, `normalFingerprint`, `ingress`, `result` equal to `passed` and
`execution` with run, attempt, workflow path, source and numeric job.
Retain `targetOwner`, `recoveredOwner`, `retainedOwner`, `interruptedOperation`,
`acceptedOperation`, `interruptedReceipt`, `restoredReceipt`, `joinedRestoreReceipt`
and `acceptedReceipt` from the independent installation. Preserve original
configuration strings. The controller verifies plan hashes. Admission checks
installation and archive UUIDs, both payload hashes, the restored generation
and retry configuration. Preserve the exact seven fractional UTC digits of
each recovery filename and the product's DateTimeOffset serialization in
`Captured`. The two copies of the interrupted operation differ only in restore
resolution. The joined capture precedes restoration and the retry archive
precedes forward exposure and restart inside the verified execution interval.

The offline checks join ReleaseBundle.Target to the manifest and active
backup source, including worker, status and schema-3 Quartz authority.
UpdateReceipt intent and UpdatePreparation inspection must agree with the
migration and history observations. The live managed producer compares the
persisted PEM leaf to the served DER certificate, then verifies unchanged
account, stores and certificates at interruption, recovery and acceptance.
The consumer checks the inventories and service mounts against installation
and operation identities. It never needs private key bytes.

Record `restart` with `at`, `operator`, the reloaded
`configuration` object and `health` equal to `healthy`.

### Retained plan and maintenance evidence

Keep each update's own root, current configuration and complete
`OldEnvironment`, including the platform line when configured and final LF.
Retain enabled backup policy, literal paths, schedule and storage identities.
A schema-four installation can start with no storage generation. Record the
effective restored generation on retry. Retain measured capacity from the operator plan. Retain the joined restore's explicit
archive acknowledgment and emergency waiver with no emergency archive.

Keep both application inspections in each receipt. Initial migration needs
exit zero. For an interrupted or unsuccessful migration or any preparation
helper, also supply `resumes` keyed by update UUID in the producer record.
Capture the actual `command` array `["update","--resume","UUID"]`, retained
`planHash` and starting `phase` 3, then the reconciled `migrationId` and
`migrationExit` (including null for missing observations). Do not relaunch
migration. Each observed container ID must identify just one operation and
role across interruption and forward retry. Repeat that identity in its
resume observation and any resolved copy. With a preparation helper, include `history` with its inspected
`id` and Docker `status`. A stopped `created` helper can have zero exit and
even a recorded start attempt without ever executing. Resume the same bound
helper and require final `exited` status, a positive attempt count and exit zero. Without a helper
retain the product's null fields and zero attempts.

Keep both time and text rows of `HistoryReconciliation` with profile,
versions, qualification, counts, pending work and indexes. Unresolved time
rows can be current. Capture `activeHistory` after forward activation with
`dotnet Wayfarer.dll database history-status` inside the active application
container. Require readiness and match its active versions and environment
to both inspections. Authenticated application inspection establishes stored
writer version, stored target and preparation flags, actual rows and indexes.
Product and producer inspections remain responsible for live space, device,
inode, path ownership, service state, helper configuration and physical bytes.

### Writer fencing

For each `fence`, supply installation and operation UUIDs, `at` and
`containers` keyed by `wayfarer` and `backup-scheduler`. Retain only the
inspect fields `State.Running` and `HostConfig.RestartPolicy.Name`.
Require stopped writers with restart disabled.

### External ingress

Use `ingress` equal to `external`. Retain three `cutovers`, one for each
interrupted update, joined restore and forward retry, in that order.
Bind the administrator and distinct rendered policy SHA-256 values in the
review comment. For each cutover record the following sequence.

1. Capture the writer fence for that installation and operation.
2. Record `policy` with installation, operation, administrator, mode, sha256
   and at. Apply planning, closed and planning respectively.
3. Before starting writers, record `https` with at, exact hostname and marker
   URL in `url`, TLS verification result `tlsVerifyResult` zero, status 200 and
   the actual `wayfarer-trip-dispatch-5-MODE` body. Keep `refusedPaths` in
   `native_evidence.refusal_routes` order, with actual path, status and JSON
   body for each POST. Require 409 and `trip-write-upgrade-required`.
   In closed mode also record `protected` for the same refusal on
   `/api/trip-lifecycle/web/trip-create/operations`. Include `fallbackWrites`
   in `native_evidence.fallback_routes()` order with method, path, status, JSON
   body and `cache` equal to `private, no-store`.
4. Record `writerStarted` only after verifying the marker and refusals.
   The restored closed writer must precede the forward archive and the
   accepted forward writer must follow it.

### Acknowledged post-write recovery

Use a distinct protected Web Trip create. Keep `mutation` with installation,
interrupted operation, `request` (tripId, subjectId, operationId, name and
requestDigest), status 200 in `writeStatus` and the actual applied `receipt`.
Use the same form fields as the managed create. The consumer recomputes
the framed request digest and the six persisted field digests for the supplied
Id and Name with optional fields omitted. Retain the complete applied Web
envelope, including the applied historical outcome, fallback region and
private shell defaults. Database completion must fall in the 15-minute permit
window, strictly before expiry. Retention runs 30 days from expiry. Both
the persisted Trip timestamp and completion must fall between possible writes
and acknowledgment. Their relative order can vary across clocks.

1. Record `migrationStarted` separately from `writesPossible`, then receipt
   completion, `acknowledgedAt` and `fence`. In `archive` record tripId, zero
   rows, receipt, held UUID in `archive` and sha256. Use `receipt: null` for a
   verified missing receipt and `receipt: "schema-unavailable"` only on a
   source without the ledger. v1.9.22 supports Trip queries but lacks that
   ledger. A failed query never establishes absence. In `affected` record
   tripId, one row, full receipt and `generation` from PreviousGeneration.
2. Keep writers fenced. Independently preserve the complete affected
   generation under controlled custody at `preservedAt`. Do not invoke
   ordinary backup under unresolved ownership. Use distinct canonical UUIDs
   and measured nonzero SHA-256 values for held, preserved and forward bytes.
   Outside `mutation`, record `custody.custodian` and `custody.capture` with
   installation, interrupted operation, generation, at, archive and sha256.
   Reopen the held preservation copy in isolation, remeasure and query it.
   Record `custody.verification` with archive, sha256, later at and readback
   matching affected. Put archive, sha256 and readback in `mutation.preserved`.
3. Explain uncertainty and possible loss. After verification the owner records
   the informed choice in an unedited #1070 comment with purpose
   `administrator-loss`, installation, operation, full archive and preserved
   objects, disposition and literal risk
   `later writes including unobserved changes may be lost`. Record the comment
   ID in `decision`. Verify before `restoreStarted`. Keep writers fenced if
   unresolved. A copied declaration cannot replace producer verification.
4. After joined restoration and strictly before forward capture, record
   `activeAt` and query `active`. After successful forward activation and
   healthy restart, independently query `final` at `finalAt` before upload.
   Both readbacks contain tripId, rows, receipt and the same scope fields
   `installation`, `restore` and `forward` operation UUIDs, `mutation` request
   operation UUID and `generation` matching active storage. Keep the original
   plan hash. The typed inspector verifies the retry
   generation against the original plan and attempt. Compare both readbacks
   and the restarted configuration with the restored storage generation.
5. For `accepted-loss`, verify zero Trip rows at both stages and a missing
   receipt wherever supported, including the final target. For `reconciled`,
   record the authorized manual `intervention` with the same scope fields,
   decision ID, preserved sha256, at and result (tripId, one row and full
   receipt). On a capable source reconcile before the first readback or
   retain intermediate absence. For v1.9.22 retain intermediate absence and
   the unavailable ledger observation. Perform deferred reconciliation after
   forward restart and before final readback. Verify the exact Trip and
   receipt again. No automatic merge or inference from restart is authorized.

Use direct observations without obsolete mutation, restart or cutover summary flags.
Preflight uses the separate recovery results.
Publication calls `require` and `revalidate` against the bound references.
Missing evidence stops dependent work. #1063 R7 owns actual hosted access
and propagation, #1064 the demonstrations and #1067 final reconciliation.

## Trip replacement evidence

On each supported architecture bind observations to exact images, retained
operator, migration inventory and proxy files. Rehearse the [single writer
cutover](../self-hosting/operations.md#trip-replacement-cutover) on disposable
installations. Measure lock wait, storage and full migration time. Verify owner
opt-in, permit echo, marked Notes and persisted readback after fresh setup
and forward recovery. Capture managed `replacement` and `fallbackWrites`
observations. The pinned earlier Planning rehearsal proves only its historical
transition. Verify both incapable modes, admission after interruption and the
external HTTPS sequence. Include alternate routes and direct listener exclusion.

Check a safe independent edit, a native replacement, delayed old first delivery,
unmarked refusal, stale review, exact historical lookup and restore with the
same content but changed authority. Confirm the same restore UUID on resume.
Keep any acknowledged intervening work. Record separate public installation
results after publication. Candidate evidence cannot establish public acceptance.

[Paired qualification #1060](https://github.com/stef-k/Wayfarer/issues/1060)
owns final Android and iOS pairs with [#1085](https://github.com/stef-k/Wayfarer/issues/1085).
Verify retained public tabs with unsaved input before recommending reload.
For released WayfarerMobile 1.3.1 and v1.9.22 exercise direct and queued
Trip, Region, Place, Area and Segment PUTs against known text, including
clears. A null clear can retain text despite success. The newer backend
already refuses those unconditional writes with `mutation-originals-required`.
Inspect rejected and retained queues, interruption, cold restart, readback
and recoverability before refresh or storage transition. Record unsupported
pairs. Never assume rejected edits retry or transfer to WayfarerApp.
