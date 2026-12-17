"""Release-grade provenance and write-boundary regressions for #1070."""
import hashlib
import io
import json
from pathlib import Path
import sys
import zipfile

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import caddy
import hosted
import image
import public_bundle
import qualification
import recovery_evidence
import version

SOURCE = 'a' * 40
WORKFLOW = 'b' * 40
TREE = 'c' * 40


@pytest.fixture
def authority(monkeypatch):
    """Serve the reviewed main controller and separately prepared candidate."""
    event = 'workflow_dispatch'
    authority = dict(purpose='qualification', source=SOURCE, tree=TREE, workflow=WORKFLOW, event=event,
                     target='v2.0.0', predecessor='v1.9.22', transition='replacement')
    comment = dict(id=45, author_association='OWNER', user=dict(login='stef-k'),
                   issue_url=f'https://api.github.com/repos/{hosted.REPOSITORY}/issues/1070',
                   created_at='2026-01-02T00:00:00Z', updated_at='2026-01-02T00:00:00Z', body=json.dumps(authority))
    records = {'issues/comments/45': comment, 'commits/' + SOURCE: dict(sha=SOURCE, commit=dict(tree=dict(sha=TREE))),
               'compare/' + WORKFLOW + '...main?per_page=1': dict(status='identical')}
    monkeypatch.setattr(hosted, 'api', lambda path, **kwargs: records[path])
    return records


def test_independent_approval(authority):
    """Changing the reviewed scope, author or chronology invalidates the dispatch."""
    comment = authority['issues/comments/45']
    body = json.loads(comment['body'])
    args = (45, SOURCE, WORKFLOW, 'v2.0.0', 'v1.9.22', 'replacement', '2026-01-03T00:00:00Z')
    assert hosted.source_approval(*args) == TREE
    with pytest.raises(version.ValidationError, match='too late'):
        hosted.source_approval(*args[:-1], comment['created_at'])
    for change in (dict(source=WORKFLOW), dict(workflow=SOURCE), dict(tree=SOURCE), dict(event='pull_request')):
        comment['body'] = json.dumps(dict(body, **change))
        with pytest.raises(version.ValidationError, match='approval scope'):
            hosted.source_approval(*args)
    comment.update(body=json.dumps(body), author_association='CONTRIBUTOR')
    with pytest.raises(version.ValidationError, match='maintainer'):
        hosted.source_approval(*args)


def managed_observations():
    """Fresh setup precedes recovery. Upgraded create follows the accepted restart."""
    region = '4788a099-2873-4753-98be-41d2864b42c6'

    def write(minute):
        """Keep both database samples within the request interval."""
        prefix = f'2026-12-13T15:{minute}:'
        result = dict(fallbackRegionId=region, updatedAtUtc=prefix + '02.123456Z')
        return dict(startedAt=prefix + '01Z', acknowledgedAt=prefix + '03Z', regionId=region,
                    receipt=dict(result=result, completedAtUtc=prefix + '02Z'))

    return dict(sourceProxy=dict(startedAt='2026-12-13T15:14:00Z'),
                acceptedProxy=dict(startedAt='2026-12-13T15:31:00.123456789Z', restart=dict(Name='unless-stopped')),
                tls=dict(observedAt='2026-12-13T15:14:10Z', leaf=dict(notBefore='Dec 13 15:10:00 2026 GMT',
                                                                   notAfter='Dec 14 15:10:00 2026 GMT')),
                fresh=dict(proxy=dict(startedAt='2026-12-13T15:13:10Z'), create=write(14)), create=write(32))


@pytest.fixture
def dispatch(authority):
    """Serve the reviewed run."""
    return serve_run(authority, 49099736643, 100)


def serve_run(authority, run_id, first):
    """Model the inherited AMD64 job and ARM retry of 49099736643, then regenerate both."""
    run = dict(id=run_id, run_attempt=2, run_started_at='2026-12-13T15:12:27Z',
               updated_at='2026-12-13T15:38:11Z', head_sha=WORKFLOW, event='workflow_dispatch',
               path='.github/workflows/qualification.yml')
    prefix = f'actions/runs/{run_id}'
    jobs, artifacts, responses = [], [], {}
    for i, arch in enumerate(('amd64', 'arm64')):
        jobs.append(dict(id=first+10+i, name='Managed ' + arch, run_id=run['id'], run_attempt=2, runner_id=501+i,
                         started_at='2026-12-13T15:13:00Z', completed_at='2026-12-13T15:38:00Z',
                         runner_name=arch, labels=[('ubuntu-24.04', 'ubuntu-24.04-arm')[i]], conclusion='success',
                         steps=[dict(name=name, conclusion='success', started_at='2026-12-13T15:37:00Z',
                                     completed_at='2026-12-13T15:37:59Z') for name in
                                ('Require actual native observations', 'Upload native qualification', 'Upload recovery materials',
                                 'Verify the approved checkout before running repository code',
                                 'Prepare exact disposable release pairs',
                                 'Qualify fresh Web lifecycle writes and the published Caddy bridge')]))
        jobs[-1]['steps'][-1].update(started_at='2026-12-13T15:13:02Z', completed_at='2026-12-13T15:36:59Z')
        execution = dict(GITHUB_REPOSITORY=hosted.REPOSITORY, GITHUB_RUN_ID=str(run['id']), GITHUB_RUN_ATTEMPT='2',
                         GITHUB_JOB='caddy-replacement', GITHUB_EVENT_NAME='workflow_dispatch', GITHUB_WORKFLOW_SHA=WORKFLOW,
                         GITHUB_WORKFLOW_REF=hosted.REPOSITORY + '/' + run['path'] + '@refs/heads/main', approval='45',
                         RUNNER_ARCH=('X64', 'ARM64')[i], source=SOURCE, tree=TREE)
        content = io.BytesIO()
        with zipfile.ZipFile(content, 'w') as archive:
            installation = '12345678-1234-1234-1234-123456789012'
            plan = dict(SourceInstallation=installation, Captured='2026-12-13T15:15:00.0000001+00:00')
            name = f'wayfarer-recovery-v1_{installation}_20261213T1515000000001Z_{installation}.tar'
            held = dict(RecoveryArchive=installation, RecoveryName=name)
            retry = dict(held, ServiceRestartPolicies=dict(caddy='unless-stopped'), RecoveryName=name.replace('151500', '153000'))
            archive.writestr('native.json', json.dumps(dict(platform='linux/' + arch, execution=execution,
                normal=dict(version='2.0.0'),
                imageArchiveSha256='f'*64, transition='replacement', joinedRestoreReceipt=dict(Plan=plan), interruptedReceipt=held, acceptedReceipt=retry, **managed_observations())))
        data = content.getvalue()
        responses[f'actions/artifacts/{first+i}/zip'] = data
        artifacts.append(dict(id=first+i, created_at='2026-12-13T15:37:56Z', workflow_run=dict(id=run['id'], head_sha=WORKFLOW), name='qualification-2-' + arch,
                              digest='sha256:' + hashlib.sha256(data).hexdigest(), expired=False, size_in_bytes=len(data)))
    materials = [dict(row, id=first+100+i, name=row['name'].replace('qualification', 'recovery-materials'))
                 for i, row in enumerate(artifacts)]
    for i, arch in enumerate(('amd64', 'arm64')):
        jobs.append(dict(jobs[i], name='Inspect ' + arch, id=first+20+i, runner_id=601+i,
                         started_at='2026-12-13T15:38:00Z', completed_at='2026-12-13T15:38:10Z',
                         steps=[dict(name=name, conclusion='success', started_at='2026-12-13T15:38:01Z',
                                     completed_at='2026-12-13T15:38:09Z') for name in
                                ('Verify controller checkout', 'Inspect immutable receipts')]))
    previous = [dict(id=1)]
    responses[prefix + '/attempts/1/jobs?per_page=100'] = dict(total_count=1, jobs=previous)
    responses[prefix + '/attempts/2/jobs?per_page=100'] = dict(total_count=len(jobs), jobs=jobs)
    listing = dict(total_count=4, artifacts=artifacts + materials)
    responses[prefix + '/artifacts?per_page=100'] = listing
    repository = dict(full_name=hosted.REPOSITORY)
    run.update(head_branch='main', repository=repository, head_repository=repository, workflow_id=8,
               conclusion='success', created_at='2026-12-13T10:43:00Z')
    authority.update(responses)
    authority[prefix + '/attempts/2'] = run
    authority['actions/workflows/qualification.yml'] = dict(id=8)
    return run, previous, jobs, artifacts, materials, listing


def test_native_attempt_and_regeneration(dispatch):
    """Refuse inherited executions and missing, expired or substituted uploads."""
    run, previous, jobs, artifacts, materials, listing = dispatch
    previous[0]["id"] = jobs[0]["id"]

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
        listing['artifacts'] = [artifacts[0], dict(artifacts[1], **change)] + materials
        with pytest.raises(version.ValidationError, match=reason):
            read()
    listing.update(total_count=3, artifacts=artifacts + [artifacts[0]])
    with pytest.raises(version.ValidationError, match='duplicate'):
        read()
    listing.update(total_count=2, artifacts=artifacts)
    with pytest.raises(version.ValidationError, match='missing.*materials'):
        read()
    listing.update(total_count=4, artifacts=artifacts + materials)
    jobs[0]['run_attempt'] = 1
    with pytest.raises(version.ValidationError, match='producer job'):
        read()
    jobs[0]['run_attempt'] = 2
    with pytest.raises(version.ValidationError, match='actual checkout'):
        list(hosted.pair(run, WORKFLOW, TREE, WORKFLOW, 45))
    checkout = hosted.distinct(jobs[0]['steps'], 'Verify the approved checkout before running repository code')
    checkout['conclusion'] = 'skipped'
    with pytest.raises(version.ValidationError, match='checkout.*skipped'):
        read()
    checkout['conclusion'] = 'success'
    for job, reason in ((jobs[0], 'managed journey'), (jobs[-1], 'Inspect immutable')):
        step = job['steps'].pop()
        with pytest.raises(version.ValidationError, match='missing or skipped'):
            read()
        job['steps'].append(step)
        step['conclusion'] = 'failure'
        with pytest.raises(version.ValidationError, match=reason):
            read()
        step['conclusion'] = 'success'
    assert [row['platform'] for row, _ in read()] == list(image.PLATFORMS)


@pytest.fixture
def prepared_release(monkeypatch, authority, dispatch):
    """Bind the selected dispatch with controlled checkout, product and recovery observations."""
    prior = dict(tag='v1.9.22')
    release = dict(tag='v2.0.0', version='2.0.0', sourceRevision=SOURCE,
                   releaseId=4, nativeAttempt='10/1', image=image.IMAGE)
    monkeypatch.setenv('GITHUB_ACTIONS', 'true')
    monkeypatch.setenv('QUALIFICATION_RUN', '49099736643/2')
    monkeypatch.setenv('QUALIFICATION_APPROVAL', '45')
    monkeypatch.setenv('RECOVERY_APPROVAL', '46')
    monkeypatch.setattr(public_bundle, 'recheck', lambda *args, **kwargs: None)
    monkeypatch.setattr(public_bundle, 'target_assets', lambda *args, **kwargs: None)
    recovery = dict(purpose='recovery', source=SOURCE, target='v2.0.0',
                    external=dict(id=1, run=90, attempt=1), b1=dict(id=2, run=90, attempt=1))
    authority['issues/comments/46'] = dict(authority['issues/comments/45'], id=46, body=json.dumps(recovery))
    monkeypatch.setattr(qualification, 'corroborate', lambda record, expected: dict(image=record['platform'], application={}, protocol={}))
    monkeypatch.setattr(version, 'check', lambda *args: None)
    monkeypatch.setattr(version, 'read_version_state', lambda: type('Prepared', (), dict(version='2.0.0')))
    monkeypatch.setattr(image, 'run', lambda *args: {('git', 'status', '--porcelain', '--untracked-files=all'): '',
                                                  ('git', 'rev-parse', 'HEAD'): SOURCE,
                                                  ('git', 'rev-parse', 'HEAD^{tree}'): TREE}[args])

    with monkeypatch.context() as setup:
        setup.setattr(recovery_evidence, 'independent', lambda kind, *args: dict(observed=kind))
        caddy.qualification(release, prior, 'replacement')
    release['predecessor'] = prior
    monkeypatch.setenv('APPLICATION_PREPARATION', json.dumps(release))
    return release


@pytest.mark.parametrize('path,value', [
    ('fresh.create.regionId', TREE[:32]),
    ('create.regionId', TREE[:32]),
    ('create.receipt.completedAtUtc', '2026-12-13T15:14:00Z'),
    ('acceptedProxy.startedAt', '2030-12-13T15:31:00Z'),
    ('acceptedReceipt.ServiceRestartPolicies.caddy', 'no'),
    ('tls.leaf.notAfter', 'Dec 13 15:11:00 2026 GMT'),
])
def test_contradiction_stops_pull(prepared_release, authority, dispatch, path, value, tmp_path, monkeypatch):
    """Reissue a correctly hashed ZIP with one contradictory observation before a dependent pull."""
    key = 'actions/artifacts/100/zip'
    with zipfile.ZipFile(io.BytesIO(authority[key])) as archive:
        record = json.loads(archive.read('native.json'))
    parent = record
    *keys, field = path.split('.')
    for item in keys:
        parent = parent[item]
    parent[field] = value
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, 'w') as archive:
        archive.writestr('native.json', json.dumps(record))
    authority[key] = stream.getvalue()
    dispatch[3][0].update(size_in_bytes=len(authority[key]), digest='sha256:' + hashlib.sha256(authority[key]).hexdigest())
    original = image.run
    monkeypatch.setattr(image, 'run', lambda *args: pytest.fail('reached Docker') if args[0] == 'docker' else original(*args))
    with pytest.raises(version.ValidationError, match='Region|exposure|lifetime|restart|certificate|outside execution'):
        image.anonymous(prepared_release, 'sha256:' + '0'*64, tmp_path / 'pending')


def test_preflight_binds_published_selection(prepared_release, authority, monkeypatch, tmp_path, capsys):
    """Two complete dispatches for one source cannot exchange publication authority."""
    from test_bundle import distribution
    release = prepared_release
    prior = release['predecessor']
    serve_run(authority, 49099736644, 500)
    monkeypatch.setattr(recovery_evidence, 'independent', lambda kind, *args: dict(observed=kind))
    monkeypatch.setattr(public_bundle, 'resolve', lambda *args: (prior, {}))
    monkeypatch.setattr(caddy, 'requirements', lambda *args: 'replacement')
    monkeypatch.setattr(image, 'require_absent', lambda ref: None)
    monkeypatch.setattr(image, 'identity', lambda *args: dict(tag='v2.0.0', sourceRevision=SOURCE, version='2.0.0'))
    monkeypatch.setattr(sys, 'argv', ['qualification.py', 'verify'])

    def verify(run):
        """Use the actual read-only command for both selections."""
        monkeypatch.setenv('QUALIFICATION_RUN', run)
        qualification.main()
        return capsys.readouterr().out.splitlines()[-1]

    second = verify('49099736644/2')
    first = verify('49099736643/2')
    assert first.startswith('Wayfarer-Preflight: ') and first != second
    monkeypatch.setattr(public_bundle, 'target_assets', lambda release: public_bundle.observe_target(release, target))
    event = tmp_path / 'event'
    target = dict(distribution(release['tag']), assets=[], body=first)
    image.write_evidence(event, dict(release=target))
    monkeypatch.setattr(public_bundle, 'metadata', lambda tag: target)
    for key, value in dict(GITHUB_JOB='prepare', GITHUB_EVENT_NAME='release', GITHUB_RUN_ID='10',
                           GITHUB_RUN_ATTEMPT='1', GITHUB_REPOSITORY=hosted.REPOSITORY, GITHUB_EVENT_PATH=str(event),
                           GITHUB_WORKFLOW_REF=hosted.REPOSITORY + '/.github/workflows/application-release.yml@refs/tags/v2.0.0').items():
        monkeypatch.setenv(key, value)
    decision = tmp_path / 'decision'
    candidate = image.identity(None, None)
    for body, run in [(first, '49099736644/2'), ('', '49099736643/2'), (second, '49099736643/2'),
                      (first + '\n' + second, '49099736643/2')]:
        target['body'] = body
        monkeypatch.setenv('QUALIFICATION_RUN', run)
        with pytest.raises(version.ValidationError, match='publication authorization'):
            image.prepare(candidate, decision)
        assert not decision.exists()
    target['body'] = first
    target['assets'] = [dict(name=public_bundle.asset_names(release['tag'], 'linux/arm64')[0])]
    with pytest.raises(version.ValidationError, match='occupied'):
        image.prepare(candidate, decision)
    target['assets'].clear()
    image.prepare(candidate, decision)
    assert json.loads(decision.read_text())['qualificationEvidence'] == release['qualificationEvidence']


def test_bound_dispatch(monkeypatch, prepared_release, tmp_path):
    """Recheck the original selection before the first anonymous Docker operation."""
    release = prepared_release
    bound = release['qualificationEvidence']
    assert bound['run'] == '49099736643/2' and bound['workflow'] == WORKFLOW
    monkeypatch.setattr(recovery_evidence, 'independent', lambda kind, *args: dict(observed=kind))
    original = image.run

    def intercept(*args):
        """Stop at pull before any network operation."""
        if args[:2] == ('docker', 'pull'):
            raise RuntimeError('intercepted pull')
        return original(*args)

    monkeypatch.setattr(image, 'run', intercept)
    with pytest.raises(RuntimeError, match='intercepted pull'):
        image.anonymous(release, 'sha256:' + '0'*64, tmp_path / 'pending')
    bound['run'] = '49099736643/1'
    with pytest.raises(version.ValidationError, match='trusted preparation'):
        image.anonymous(release, 'sha256:' + '0'*64, tmp_path / 'pending')


@pytest.mark.parametrize('command', ['native', 'index', 'deployment', 'anonymous'])
def test_lost_recovery_stops_production_commands(monkeypatch, tmp_path, command, prepared_release):
    """No direct publication entry may continue from a previously complete decision."""
    release = prepared_release
    monkeypatch.setattr(image, 'build', lambda *args: pytest.fail('reached build'))
    with pytest.raises(version.ValidationError, match='actions/runs/90/attempts/1'):
        if command == 'native':
            image.publish(release, tmp_path / 'pending', tmp_path)
        elif command == 'index':
            image.publish_index(release, tmp_path, tmp_path / 'pending')
        elif command == 'anonymous':
            image.anonymous(release, 'sha256:' + '0'*64, tmp_path / 'pending')
        else:
            public_bundle.publish(tmp_path, release, {})


def acknowledged_trip(trip):
    """Build the original protected request and its applied receipt before copying it into custody."""
    from uuid import uuid4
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
    return request, receipt


def test_acknowledged_mutation_needs_disposition(monkeypatch):
    """Only a matching receipt, retained readback and prior informed choice authorize restore."""
    from uuid import uuid4
    operation, installation, trip = (str(uuid4()) for _ in range(3))
    request, receipt = acknowledged_trip(trip)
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
    wrong_name = dict(receipt['result']['fieldDigests'], name='sha256:' + '1'*64)
    for change in (dict(result=dict(receipt['result'], fieldDigests=wrong_name)),
                   dict(historicalOutcome='unapplied'), dict(completedAtUtc=receipt['executeBeforeUtc']),
                   dict(result=dict(receipt['result'], updatedAtUtc='2026-01-01T10:12:00Z'))):
        with pytest.raises(version.ValidationError):
            recovery_evidence.acknowledged_create(dict(mutation, receipt=dict(receipt, **change)))
    retry = str(uuid4())
    # Use the effective configuration checked by the controller, including a staging retry.
    generation = 'c172384c7dae2585d8cd081153a30c64'
    joined = dict(Plan=plan, CandidateAttempt=1, NewConfiguration=json.dumps(dict(StorageGeneration=generation)))
    proof = dict(interruptedOperation=operation, acceptedOperation=str(uuid4()), joinedRestoreReceipt=joined,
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
                 mutation=request['operationId'], generation=generation)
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
        with pytest.raises(version.ValidationError, match='active generation'):
            recovery_evidence.disposition(dict(proof, mutation=dict(mutation, final=dict(
                mutation['final'], generation=plan['CandidateGeneration']))))
        mutation['restoreStarted'] = '2026-01-01T10:09:31Z'
        mutation['activeAt'] = '2026-01-01T10:09:40Z'
        with pytest.raises(version.ValidationError, match='forward capture'):
            recovery_evidence.disposition(proof)
        mutation.update(restoreStarted='2026-01-01T10:08:00Z', activeAt='2026-01-01T10:09:00Z')
        when = '2026-01-01T11:00:00Z'
        with pytest.raises(version.ValidationError, match='precede restore'):
            recovery_evidence.disposition(proof)


def test_explicit_dispatch_only(monkeypatch, authority):
    """Preparation refuses missing, unavailable and successful but unrelated runs."""
    release = dict(sourceRevision=SOURCE, tag='v2.0.0')
    prior = dict(tag='v1.9.22')
    monkeypatch.delenv('QUALIFICATION_RUN', raising=False)
    for value in (None, '11', '11/0', '11/1/2'):
        if value:
            monkeypatch.setenv('QUALIFICATION_RUN', value)
        with pytest.raises(version.ValidationError, match='QUALIFICATION_RUN'):
            caddy.qualification(release, prior, 'replacement')
    monkeypatch.setenv('QUALIFICATION_RUN', '11/1')
    monkeypatch.delenv('QUALIFICATION_APPROVAL', raising=False)
    with pytest.raises(version.ValidationError, match='QUALIFICATION_APPROVAL'):
        caddy.qualification(release, prior, 'replacement')
    monkeypatch.setenv('QUALIFICATION_APPROVAL', '45')
    with pytest.raises(version.ValidationError, match='actions/runs/11/attempts/1'):
        caddy.qualification(release, prior, 'replacement')
    repository = dict(full_name=hosted.REPOSITORY)
    run = dict(id=11, run_attempt=1, repository=repository, head_repository=repository, event='pull_request',
               path='.github/workflows/tests.yml', conclusion='success', head_sha=SOURCE, workflow_id=7)
    authority['actions/runs/11/attempts/1'] = run
    authority['actions/workflows/qualification.yml'] = dict(id=8)
    for change in ({}, dict(path='.github/workflows/qualification.yml', workflow_id=8),
                   dict(event='workflow_dispatch', workflow_id=7)):
        run.update(change)
        with pytest.raises(version.ValidationError, match='producer workflow'):
            caddy.qualification(release, prior, 'replacement')


def test_ordinary_inspection_cannot_seal_selected_journeys(tmp_path):
    """Neither historical requirement can be discharged by a successful candidate inspection."""
    inputs = dict(platform='linux/amd64', transition='ordinary', bridge=dict(predecessor='prior'))
    assert qualification.observations(tmp_path, 'amd64', inputs, False, False)['predecessor'] == 'prior'
    for replacement, planning, missing in [(True, False, 'regression'), (True, True, 'planning')]:
        with pytest.raises(version.ValidationError, match='missing ' + missing):
            qualification.observations(tmp_path, 'amd64', inputs, replacement, planning)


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
