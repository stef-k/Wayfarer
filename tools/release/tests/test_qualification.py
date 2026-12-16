"""Release-grade provenance and write-boundary regressions for #1070."""
import hashlib
import io
import json
from pathlib import Path
import sys
import zipfile

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import hosted
import image
import public_bundle
import qualification
import recovery_evidence
import version

SOURCE = 'a' * 40
WORKFLOW = 'b' * 40
TREE = 'c' * 40


@pytest.mark.parametrize('event', hosted.EVENTS)
def test_independent_approval(monkeypatch, event):
    """A later review can admit PR behavior. Manual review must precede dispatch."""
    authority = dict(purpose='qualification', source=SOURCE, tree=TREE, workflow=WORKFLOW, event=event,
                     target='v2.0.0', predecessor='v1.9.22', transition='replacement')
    comment = dict(id=45, author_association='OWNER', user=dict(login='stef-k'),
                   issue_url=f'https://api.github.com/repos/{hosted.REPOSITORY}/issues/1070',
                   created_at='2026-01-02', updated_at='2026-01-02', body=json.dumps(authority))
    records = {'issues/comments/45': comment, 'commits/' + SOURCE: dict(sha=SOURCE, commit=dict(tree=dict(sha=TREE))),
               'compare/' + WORKFLOW + '...main?per_page=1': dict(status='identical')}
    monkeypatch.setattr(hosted, 'api', records.__getitem__)
    args = (45, SOURCE, WORKFLOW, event, 'v2.0.0', 'v1.9.22', 'replacement')
    assert hosted.source_approval(*args, '2026-01-03') == TREE
    if event == 'workflow_dispatch':
        with pytest.raises(version.ValidationError, match='too late'):
            hosted.source_approval(*args, '2026-01-01')
    else:
        assert hosted.source_approval(*args, '2026-01-01') == TREE
    for change in (dict(source=WORKFLOW), dict(workflow=SOURCE), dict(tree=SOURCE), dict(transition='ordinary')):
        comment['body'] = json.dumps(dict(authority, **change))
        with pytest.raises(version.ValidationError, match='approval scope'):
            hosted.source_approval(*args)
    comment.update(body=json.dumps(authority), author_association='CONTRIBUTOR')
    with pytest.raises(version.ValidationError, match='maintainer'):
        hosted.source_approval(*args)


def test_native_attempt_and_regeneration(monkeypatch):
    """Model the inherited AMD64 job and ARM retry of 49099736643, then regenerate both."""
    run = dict(id=49099736643, run_attempt=2, run_started_at='2026-12-13T15:12:27Z',
               updated_at='2026-12-13T15:38:11Z', head_sha=SOURCE, event='pull_request', path='.github/workflows/tests.yml')
    prefix = 'actions/runs/49099736643'
    jobs, artifacts, responses = [], [], {}
    for i, arch in enumerate(('amd64', 'arm64')):
        jobs.append(dict(id=10+i, name='Native / Managed ' + arch, run_id=run['id'], run_attempt=2, runner_id=501+i,
                         started_at='2026-12-13T15:13:00Z', completed_at='2026-12-13T15:38:00Z',
                         runner_name=arch, labels=[('ubuntu-24.04', 'ubuntu-24.04-arm')[i]], conclusion='success',
                         steps=[dict(name=name, conclusion='success', started_at='2026-12-13T15:37:00Z',
                                     completed_at='2026-12-13T15:37:59Z') for name in
                                ('Require actual native observations', 'Upload native qualification',
                                 'Qualify fresh Web lifecycle writes and the published Caddy bridge')]))
        execution = dict(GITHUB_REPOSITORY=hosted.REPOSITORY, GITHUB_RUN_ID=str(run['id']), GITHUB_RUN_ATTEMPT='2',
                         GITHUB_JOB='caddy-replacement', GITHUB_EVENT_NAME='pull_request', GITHUB_WORKFLOW_SHA=WORKFLOW,
                         GITHUB_WORKFLOW_REF=hosted.REPOSITORY + '/' + run['path'] + '@refs/pull/42/merge',
                         RUNNER_ARCH=('X64', 'ARM64')[i], source=SOURCE, tree=TREE)
        content = io.BytesIO()
        with zipfile.ZipFile(content, 'w') as archive:
            installation = '12345678-1234-1234-1234-123456789012'
            plan = dict(SourceInstallation=installation, Captured='2026-12-13T15:15:00.0000001+00:00')
            name = f'wayfarer-recovery-v1_{installation}_20261213T1515000000001Z_{installation}.tar'
            held = dict(RecoveryArchive=installation, RecoveryName=name)
            retry = dict(held, RecoveryName=name.replace('151500', '153000'))
            archive.writestr('native.json', json.dumps(dict(platform='linux/' + arch, execution=execution,
                transition='replacement', joinedRestoreReceipt=dict(Plan=plan), interruptedReceipt=held, acceptedReceipt=retry)))
        data = content.getvalue()
        responses[f'actions/artifacts/{100+i}/zip'] = data
        artifacts.append(dict(id=100+i, created_at='2026-12-13T15:37:56Z', workflow_run=dict(id=run['id'], head_sha=SOURCE), name='qualification-2-' + arch,
                              digest='sha256:' + hashlib.sha256(data).hexdigest(), expired=False, size_in_bytes=len(data)))
    previous = [dict(id=10)]
    responses[prefix + '/attempts/1/jobs?per_page=100'] = dict(total_count=1, jobs=previous)
    responses[prefix + '/attempts/2/jobs?per_page=100'] = dict(total_count=2, jobs=jobs)
    listing = dict(total_count=2, artifacts=artifacts)
    responses[prefix + '/artifacts?per_page=100'] = listing
    monkeypatch.setattr(hosted, 'api', lambda path, **kwargs: responses[path])

    def read():
        """Exercise actual retrieval and ZIP verification, substituting only GitHub transport."""
        return list(hosted.pair(run, SOURCE, TREE, WORKFLOW, 45))

    with pytest.raises(version.ValidationError, match='inherited'):
        read()
    previous[0]['id'] = 1
    jobs[0]['started_at'] = '2026-12-13T10:43:30Z'
    with pytest.raises(version.ValidationError, match='inherited'):
        read()
    jobs[0]['started_at'] = '2026-12-13T15:13:00Z'
    for change, reason in [(dict(created_at='2026-12-13T11:05:03Z'), 'outside'),
                           (dict(expired=True), 'expired'), (dict(name='qualification-1-arm64'), 'missing'),
                           (dict(digest='sha256:' + '0'*64), 'digest')]:
        listing['artifacts'] = [artifacts[0], dict(artifacts[1], **change)]
        with pytest.raises(version.ValidationError, match=reason):
            read()
    listing.update(total_count=3, artifacts=artifacts + [artifacts[0]])
    with pytest.raises(version.ValidationError, match='duplicate'):
        read()
    listing.update(total_count=2, artifacts=artifacts)
    assert [row['platform'] for row, _ in read()] == list(image.PLATFORMS)


@pytest.mark.parametrize('command', ['native', 'index', 'deployment', 'anonymous'])
def test_lost_recovery_stops_production_commands(monkeypatch, tmp_path, command):
    """No direct publication entry may continue from a previously complete decision."""
    prior = dict(tag='v1.9.22')
    context = qualification.context(SOURCE, 'v2.0.0', prior, 'replacement')
    bound = dict(context=context, approval=45, recoveryApproval=46, run='50/1',
                 recovery=dict(external=dict(operation='joined'), b1=dict(operation='preserved')))
    release = dict(tag='v2.0.0', version='2.0.0', sourceRevision=SOURCE, predecessor=prior,
                   qualificationEvidence=bound, releaseId=4, nativeAttempt='10/1', image=image.IMAGE)
    monkeypatch.setenv('GITHUB_ACTIONS', 'true')
    monkeypatch.setenv('APPLICATION_PREPARATION', json.dumps(release))
    monkeypatch.setattr(public_bundle, 'recheck', lambda *args, **kwargs: None)
    monkeypatch.setattr(public_bundle, 'target_assets', lambda *args, **kwargs: None)
    # Reuse the native component and simulate only the missing recovery execution.
    approval = dict(event='pull_request', workflow=WORKFLOW, source=SOURCE, target='v2.0.0',
                    external=dict(id=1, run=90, attempt=1), b1=dict(id=2, run=90, attempt=1))
    monkeypatch.setattr(hosted, 'approved', lambda *args: (approval, None))
    monkeypatch.setattr(hosted, 'source_approval', lambda *args: TREE)
    monkeypatch.setattr(hosted, 'run_metadata', lambda *args: {})
    monkeypatch.setattr(hosted, 'pair', lambda *args: [(dict(platform=p, normal=dict(raw='{"Application":{},"Operator":{}}')), {})
                                                    for p in image.PLATFORMS])
    monkeypatch.setattr(qualification, 'corroborate', lambda record, expected: dict(image=record['platform']))
    monkeypatch.setattr(version, 'check', lambda *args: None)
    monkeypatch.setattr(version, 'read_version_state', lambda: type('Prepared', (), dict(version='2.0.0')))
    monkeypatch.setattr(image, 'run', lambda *args: {('git', 'status', '--porcelain', '--untracked-files=all'): '',
                                                  ('git', 'rev-parse', 'HEAD'): SOURCE,
                                                  ('git', 'rev-parse', 'HEAD^{tree}'): TREE}[args])

    def unavailable(path):
        """The approved recovery attempt has expired after preparation."""
        assert path == 'actions/runs/90/attempts/1'
        raise version.ValidationError('expired recovery execution')

    monkeypatch.setattr(hosted, 'api', unavailable)
    monkeypatch.setattr(image, 'build', lambda *args: pytest.fail('reached build'))
    with pytest.raises(version.ValidationError, match='expired recovery execution'):
        if command == 'native':
            image.publish(release, tmp_path / 'pending')
        elif command == 'index':
            image.publish_index(release, tmp_path, tmp_path / 'pending')
        elif command == 'anonymous':
            image.anonymous(release, 'sha256:' + '0'*64, tmp_path / 'pending')
        else:
            public_bundle.publish(tmp_path, release, {})


def test_acknowledged_mutation_needs_disposition(monkeypatch):
    """Only a matching receipt, retained readback and prior informed choice authorize restore."""
    from uuid import uuid4
    operation, installation, trip = (str(uuid4()) for _ in range(3))
    fields = dict(receiptContract=recovery_evidence.CONTRACT, Id=trip, Name='Acknowledged')
    permit = recovery_evidence.create_permit_input('subject', fields)
    request = dict(tripId=trip, operationId=str(uuid4()), subjectId='subject', name=fields['Name'],
                   requestDigest=permit['requestDigest'])
    receipt = dict(contract='trip-lifecycle-receipt-1', scope=[], futureEffects=False, adapter='web', kind='trip-create', state='applied',
                   historicalOutcome='applied', completedAtUtc='2026-01-01T10:03:00Z',
                   executeBeforeUtc='2026-01-01T10:17:30Z', receiptRetainUntilUtc='2026-01-31T10:17:30Z',
                   result=dict(format=1, tripId=trip, outcome='created', fallbackRegionId=str(uuid4()),
                               fallbackRegionOrder=0, continuation='index', isPublic=False, shareProgressEnabled=False,
                               updatedAtUtc='2026-01-01T10:03:00.000001Z',
                               fieldDigests=recovery_evidence.shell_digests(request['name'])),
                   operationId=request['operationId'], subjectId='subject', requestDigest=request['requestDigest'])
    plan = dict(Operation=str(uuid4()), Target=dict(Backup=dict(Source=dict(ExpectedMigrations=[]))),
                Archive=str(uuid4()), Captured='2026-01-01T10:00:00+00:00', SourceInstallation=installation,
                PreviousGeneration=None, CandidateGeneration='91595faa76c84365b26f9a6e202c98a3')
    container = dict(State=dict(Running=False), HostConfig=dict(RestartPolicy=dict(Name='no')))
    fence = dict(at='2026-01-01T10:05:00Z', operation=operation, installation=installation,
                 containers={'wayfarer': container, 'backup-scheduler': container})
    empty = dict(tripId=trip, rows=0, receipt=None)
    written = dict(tripId=trip, rows=1, receipt=receipt, generation=None)
    mutation = dict(operation=operation, installation=installation, receipt=receipt, request=request, writeStatus=200,
                    archive=dict(empty, receipt='schema-unavailable', archive=plan['Archive'], sha256='a'*64), affected=written,
                    preserved=dict(archive=str(uuid4()), sha256='b'*64, readback=written), fence=fence,
                    migrationStarted='2026-01-01T10:01:00Z', writesPossible='2026-01-01T10:02:00Z',
                    acknowledgedAt='2026-01-01T10:04:00Z', preservedAt='2026-01-01T10:06:00Z',
                    restoreStarted='2026-01-01T10:08:00Z', activeAt='2026-01-01T10:09:00Z', decision=4)
    for change in (dict(historicalOutcome='unapplied'), dict(completedAtUtc=receipt['executeBeforeUtc']),
                   dict(result=dict(receipt['result'], updatedAtUtc='2026-01-01T10:12:00Z'))):
        with pytest.raises(version.ValidationError):
            recovery_evidence.acknowledged_create(dict(mutation, receipt=dict(receipt, **change)))
    retry = str(uuid4())
    proof = dict(interruptedOperation=operation, acceptedOperation=str(uuid4()), joinedRestoreReceipt=dict(Plan=plan, CandidateAttempt=0),
                 acceptedReceipt=dict(RecoveryArchive=retry, RecoverySha256='c'*64,
                     RecoveryName=f'wayfarer-recovery-v1_{installation}_20260101T1009300000000Z_{retry}.tar'),
                 interruptedReceipt=dict(RecoverySha256='a'*64, RecoveryArchive=plan['Archive'],
                     RecoveryName=f"wayfarer-recovery-v1_{installation}_20260101T1000000000000Z_{plan['Archive']}.tar"),
                 mutation=mutation, restart=dict(at='2026-01-01T10:10:00Z'))
    preserved = mutation['preserved']
    capture = dict(operation=operation, installation=installation, generation=None, at=mutation['preservedAt'],
                   archive=preserved['archive'], sha256=preserved['sha256'])
    proof['custody'] = dict(capture=capture, custodian='operator',
                            verification=dict(preserved, at='2026-01-01T10:06:30Z'))
    scope = dict(installation=installation, restore=plan['Operation'], forward=proof['acceptedOperation'],
                 mutation=request['operationId'], generation=plan['CandidateGeneration'])
    written = dict(tripId=trip, rows=1, receipt=receipt)
    for choice, state in [('reconciled', written), ('accepted-loss', empty)]:
        mutation.update(disposition=choice, active=dict(empty, receipt='schema-unavailable', **scope),
                        final=dict(state, **scope), finalAt='2026-01-01T10:11:00Z')
        proof['restart']['configuration'] = dict(StorageGeneration=scope['generation'])
        mutation['intervention'] = (dict(scope, decision=4, sha256=preserved['sha256'], result=written,
                                         at='2026-01-01T10:10:30Z') if choice == 'reconciled' else None)
        decision = dict(purpose='administrator-loss', installation=installation, operation=operation,
                        archive=mutation['archive'], preserved=mutation['preserved'], disposition=choice,
                        risk='later writes including unobserved changes may be lost')
        when = '2026-01-01T10:07:00Z'
        monkeypatch.setattr(hosted, 'approved', lambda *_: (decision, when))
        recovery_evidence.disposition(proof)
        for change in (dict(receipt='unrelated'), dict(request=dict(request, name='Changed')), dict(request=dict(request, operationId=str(uuid4()))),
                       dict(preserved=dict(mutation['preserved'], readback=empty))):
            with pytest.raises(version.ValidationError):
                recovery_evidence.disposition(dict(proof, mutation=dict(mutation, **change)))
        for collision in (dict(archive=retry), dict(sha256='c'*64), dict(archive=retry, sha256='c'*64)):
            changed = dict(preserved, **collision)
            decision['preserved'] = changed
            with pytest.raises(version.ValidationError, match='collision'):
                recovery_evidence.disposition(dict(proof, mutation=dict(mutation, preserved=changed)))
        decision['preserved'] = preserved
        for change in (dict(final=None), dict(active=dict(mutation['active'], receipt=None)),
                       dict(activeAt='2026-01-01T10:09:30Z'), dict(finalAt=proof['restart']['at'])):
            with pytest.raises(version.ValidationError):
                recovery_evidence.disposition(dict(proof, mutation=dict(mutation, **change)))
        with pytest.raises(version.ValidationError, match='preserved'):
            recovery_evidence.disposition(dict(proof, custody=dict(proof['custody'], custodian='')))
        if choice == 'reconciled':
            with pytest.raises(version.ValidationError, match='reconciliation'):
                recovery_evidence.disposition(dict(proof, mutation=dict(mutation, intervention=dict(
                    mutation['intervention'], decision=5))))
        verify_staging_retry(proof)
        mutation['restoreStarted'] = '2026-01-01T10:09:31Z'
        mutation['activeAt'] = '2026-01-01T10:09:40Z'
        with pytest.raises(version.ValidationError, match='forward capture'):
            recovery_evidence.disposition(proof)
        mutation.update(restoreStarted='2026-01-01T10:08:00Z', activeAt='2026-01-01T10:09:00Z')
        when = '2026-01-01T11:00:00Z'
        with pytest.raises(version.ValidationError, match='precede restore'):
            recovery_evidence.disposition(proof)


def verify_staging_retry(proof):
    """Retry changes every generation observation while preserving the original authorization."""
    mutation = proof['mutation']
    plan = proof['joinedRestoreReceipt']['Plan']
    proof['joinedRestoreReceipt']['CandidateAttempt'] = 1
    with pytest.raises(version.ValidationError, match='active generation'):
        recovery_evidence.disposition(proof)
    # RestoreReceipt.EffectivePlan on the original AMD64 plan from 49152590748.
    observations = [mutation['active'], mutation['final']]
    if mutation['intervention']:
        observations.append(mutation['intervention'])
    for row in observations:
        row['generation'] = 'c172384c7dae2585d8cd081153a30c64'
    proof['restart']['configuration']['StorageGeneration'] = observations[0]['generation']
    recovery_evidence.disposition(proof)
    proof['joinedRestoreReceipt']['CandidateAttempt'] = 101
    with pytest.raises(version.ValidationError, match='attempt'):
        recovery_evidence.disposition(proof)
    proof['joinedRestoreReceipt']['CandidateAttempt'] = 0
    for row in observations:
        row['generation'] = plan['CandidateGeneration']
    proof['restart']['configuration']['StorageGeneration'] = plan['CandidateGeneration']


def test_bound_discovery_cannot_bypass_production(monkeypatch):
    """Distinguish a skipped run from exhausted discovery and a pinned retry."""
    monkeypatch.setattr(hosted, 'api', lambda path: dict(total_count=0, workflow_runs=[]))
    assert qualification.candidates(SOURCE, WORKFLOW, 'pull_request', None) == []
    monkeypatch.setattr(hosted, 'api', lambda path: dict(total_count=31))
    with pytest.raises(version.ValidationError, match='exhausted'):
        qualification.candidates(SOURCE, WORKFLOW, 'workflow_dispatch', None)
    assert qualification.candidates(SOURCE, WORKFLOW, 'workflow_dispatch', '12/3') == [(12, 3)]


def test_ordinary_inspection_cannot_seal_selected_journeys(tmp_path):
    """Neither historical requirement can be discharged by a successful candidate inspection."""
    inputs = dict(platform='linux/amd64', transition='ordinary', bridge=dict(predecessor='prior'))
    assert qualification.observations(tmp_path, 'amd64', inputs, False, False)['predecessor'] == 'prior'
    for replacement, planning, missing in [(True, False, 'regression'), (True, True, 'planning')]:
        with pytest.raises(version.ValidationError, match='missing ' + missing):
            qualification.observations(tmp_path, 'amd64', inputs, replacement, planning)


def test_pr_merge_requires_run_specific_revision(monkeypatch):
    """The P1 merge after run completion cannot impersonate the producing PR workflow."""
    repository = dict(full_name=hosted.REPOSITORY)
    run = dict(id=11, run_attempt=1, repository=repository, head_repository=repository, event='pull_request',
               path='.github/workflows/tests.yml', conclusion='success', head_sha=SOURCE, workflow_id=7,
               created_at='2026-12-13T10:43:00Z', referenced_workflows=[])
    commit = dict(sha=WORKFLOW, parents=[{}, dict(sha=SOURCE)],
                  commit=dict(committer=dict(date='2026-12-13T15:43:56Z')))
    data = {'actions/runs/11/attempts/1': run, 'actions/workflows/tests.yml': dict(id=7), 'commits/'+WORKFLOW: commit}
    monkeypatch.setattr(hosted, 'api', data.__getitem__)
    args = (11, 1, SOURCE, WORKFLOW, 'pull_request')
    with pytest.raises(version.ValidationError, match='workflow revision'):
        hosted.run_metadata(*args)
    run['referenced_workflows'].append(dict(path=hosted.REPOSITORY+'/.github/workflows/managed.yml', sha=WORKFLOW))
    with pytest.raises(version.ValidationError, match='workflow revision'):
        hosted.run_metadata(*args)
    commit['commit']['committer']['date'] = '2026-12-13T10:42:59Z'
    assert hosted.run_metadata(*args) == run


def test_recovery_material_bytes(tmp_path):
    """An authentic outer archive cannot excuse a different operator, image or extra runtime files."""
    import bundle
    import recovery_materials as materials

    files = {path: path.encode() for path in bundle.PAYLOADS}
    target = dict(raw='{}', files={path: hashlib.sha256(data).hexdigest() for path, data in files.items()})
    files.update({'release.json': b'{}', 'image.tar': b'candidate bytes'})
    archive = tmp_path / 'materials.zip'

    def retrieve(destination, **changes):
        """Reissue the immutable ZIP identity while retaining the exercised native observations."""
        with zipfile.ZipFile(archive, 'w') as stream:
            for path, data in (files | changes).items():
                stream.writestr(path, data)
        transfer = dict(size=archive.stat().st_size, digest='sha256:' + bundle.digest(archive),
                        imageSha256=hashlib.sha256(files['image.tar']).hexdigest())
        materials.unpack(archive, destination, transfer, target)

    retrieve(tmp_path / 'valid')
    for path in ('wayfarerctl', 'image.tar', 'deployment.env'):
        with pytest.raises(version.ValidationError):
            retrieve(tmp_path / path, **{path: b'substitute'})
