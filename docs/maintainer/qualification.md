---
title: Release qualification evidence
---

# Release qualification evidence

Use this procedure before [application publication](publication.md). It grants
no authority to merge, tag, promote the database, publish or migrate a host.
A successful manual run cannot satisfy the PR gate.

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
| Reusable behavior | Reviewed original run, unchanged material inputs, applicable transition and corroborated operations. Keep its actual SHA. |
| Normal compiled candidate | Both native builds, image and application identity, original manifest, measured files, inspect and protocol before constructing Sources. |
| Disposable execution | Separate UPDATE_QUALIFICATION operator, measured substitution and exact boundary, observed ingress and recovery. |
| Stable publication | Published digests, anonymous pulls, verified index, newly measured stable bundles and immutable assets. |
| Genuine public acceptance | Clean public bootstrap and applicable installed lifecycle witnesses. |

A numbering change forces exact verification. Even an identical-tree merge has
a new revision in its manifests. To inspect the narrower behavior of an earlier
reviewed replacement at the same version, fetch its commit and use
`python3 -B tools/release/qualification.py behavior` with its approval and run
variables below. This leaves exact candidate and independent recovery pending.
The P1 merge and reviewed head shared tree
`e925ddf3bf430a3a6e7c635f160b16c0b58377b3` but lack P2 observations.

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
before starting the run. A new source or workflow needs its own review. For a
PR use `pull_request`, the exercised head and the actual workflow merge SHA
from the observation. The owner must independently verify that workflow and
its source parent against the PR and run. PR review may follow execution.
The API must still corroborate both commits. If the merge commit disappears
or the PR skipped the producer, regenerate.

Only a maintainer authorized to dispatch Actions should run the next command,
after setting the full approved SHA and numeric comment ID. The workflow reads
contents, issues and Actions. It runs trusted main admission before candidate
checkout and checks the approved tree before candidate setup. The producer
resolves the actual predecessor and compares the requested transition. It
has no package or release write permissions.

~~~sh
gh workflow run qualification.yml -R stef-k/Wayfarer --ref main \
  -f source="$SOURCE" -f target=v2.0.0 -f predecessor=v1.9.22 \
  -f transition=replacement -f approval="$QUALIFICATION_APPROVAL"
gh run list -R stef-k/Wayfarer --workflow qualification.yml --limit 10
gh run view -R stef-k/Wayfarer "$RUN" --attempt "$ATTEMPT"
export QUALIFICATION_APPROVAL QUALIFICATION_RUN="$RUN/$ATTEMPT"
python3 -B tools/release/qualification.py verify
~~~

For publication, configure repository Actions variables `QUALIFICATION_APPROVAL`,
`QUALIFICATION_RUN` and, on replacement, `RECOVERY_APPROVAL`. These are locators.
The consumer rereads owner decisions and official run, job and artifact facts
with read access to contents, issues and Actions. Without an explicit run,
discovery considers at most 30 successful runs for the approved event and
revision. Use an explicit run on exhaustion. The same checks apply.

Each native job uploads one `native.json` in
`qualification-ATTEMPT-amd64` or `qualification-ATTEMPT-arm64`. Keep both
and the owner records through publication and reconciliation. Retention follows
repository Actions settings. Check expiry before scheduling. Downloads are by
immutable ID with size, SHA-256 and exact ZIP inventory checks. Each archive
and member is limited to 4 MiB. Job and artifact listings must fit 100 entries.
Diagnostics cannot replace either success artifact.

| Observation | Recovery |
|---|---|
| Skipped, missing, expired, old schema or mixed retry | Start one authorized full pair. Rerunning a skipping selector cannot help. |
| Access denied, service outage or incomplete listing | Restore read access or service availability. Retry verification. Start a fresh run for an oversized run inventory. |
| Wrong source, digest, manifest, owner, transition or receipts | Stop and reconcile the producer or compatibility decision. Review changed inputs before regenerating. |
| Lost evidence after preparation | Stop. Preserve pending receipts, intended bytes and occupied identities. Reconcile manually before any further operation. |

Tests run 49099736643 retained AMD64 16671380339, ARM64 diagnostics 16669919142
and retried ARM64 16682068881. P1 acceptance stands. The pair spans attempts.
Run 49095777104 shows a complete historical structure at its own revision only.

## Independent recovery inputs

For replacement, the #1064 evidence custodian retains two separate reviewed
Actions artifacts in the official repository at the exact source. Each contains
only its corresponding JSON file. The owner reviews the producing workflow,
commands, observations and artifact digests independently and records a separate
unedited #1070 comment. Use positive numeric IDs, exact workflow paths and
full SHA-256 digests.

~~~json
{"purpose":"recovery","source":"FULL_SHA","target":"v2.0.0","external":{"id":101,"digest":"sha256:HEX","run":51,"workflow":".github/workflows/recovery.yml"},"b1":{"id":102,"digest":"sha256:HEX","run":52,"workflow":".github/workflows/recovery.yml"}}
~~~

The IDs and workflow names are examples. Set `RECOVERY_APPROVAL` to the actual
comment ID. Each proof identifies its representative `platform`, `claim`
(`external` or `b1`), `context` from verification, `normalFingerprint`,
`ingress`, `retainedOwner`, `restartVerified` and `result` equal to `passed`.
Use the reviewed native target and its actual qualification operator.
Supply the observed `targetOwner`, `recoveredOwner`, `interruptedOperation`,
`acceptedOperation`, `interruptedReceipt`, `restoredReceipt`, `joinedRestoreReceipt`
and `acceptedReceipt` from that journey. Retain the installation, update and
restore plans, owner, schema, phases and held archive relationships used by
`native_evidence.operations` and `installations`. Keep credentials out of evidence.

- `external.json` supplies independent external operations, `writersStopped`
  and `httpsBeforeExposure` true, `policies` in planning, closed, planning order
  and `legacyWriteStatus` 409.
- `b1.json` supplies `mutation` with the interrupted `operation`, held
  `archiveSha256`, acknowledged `receipt`, `preservedGeneration`, and true
  `acknowledged`, `writersFenced` and `riskShownBeforeRestore`. Compare SHA-256
  values of the same representative record in `archive`, `affected` and
  `active`. Migration commencement alone says nothing about target writes.
  A reconciled outcome requires active to match affected. For `accepted-loss`
  require active to match archive and a separate `decision` comment ID.
  The owner must record the informed administrator's decision separately,
  with purpose `administrator-loss` and exact operation, affected, archive and
  receipt values. A successful restore alone cannot decide later writes.

Run verification again. P4 consumes `qualification.evaluate` and its separate
recovery outcomes. Publication uses `require` and `revalidate` to enforce them.
Technical evidence confers no release authorization. #1063 R7 owns real hosted
access and propagation, #1064 the genuine demonstrations and #1067 final review.
