"""Separate technical recovery decisions for independent external ingress and post-write proof."""
from datetime import timedelta
from receipt_evidence import bounded, archives, effective_generation, instant
from uuid import UUID
import json
import re
import zipfile

import hosted
import version
from native_evidence import check, operations, authority, manifest_of, installations, refusals, create_permit_input, frame_digest, CONTRACT


def fenced(event, installation, operation):
    """Retain the stopped writer and scheduler inspect results before any cutover."""
    check(event['installation'] == installation and event['operation'] == operation
          and set(event['containers']) == {'wayfarer', 'backup-scheduler'}, 'writer fence scope')
    for container in event['containers'].values():
        check(container['State']['Running'] is False and container['HostConfig']['RestartPolicy']['Name'] == 'no',
              'writer still restartable')
    return instant(event['at'])


def preservation(proof, affected):
    """Join independently measured custody and verification to three disjoint archive identities."""
    mutation = proof['mutation']
    preserved = mutation['preserved']
    first, retry = proof['interruptedReceipt'], proof['acceptedReceipt']
    restore = proof['joinedRestoreReceipt']['Plan']
    ids = [restore['SourceInstallation'], proof['interruptedOperation'], restore['Operation'],
           proof['acceptedOperation'], mutation['request']['operationId'], restore['Archive'],
           preserved['archive'], retry['RecoveryArchive']]
    digests = {first['RecoverySha256'], preserved['sha256'], retry['RecoverySha256']}
    check(all(UUID(value).int and str(UUID(value)) == value for value in ids) and len(set(ids)) == len(ids)
          and len(digests) == 3 and all(re.fullmatch('[a-f0-9]{64}', value) and value != '0'*64 for value in digests),
          'archive role collision or invalid identity')
    custody = proof['custody']
    check(custody['capture'] == dict(installation=restore['SourceInstallation'], operation=proof['interruptedOperation'],
                                     generation=restore['PreviousGeneration'], at=mutation['preservedAt'],
                                     archive=preserved['archive'], sha256=preserved['sha256'])
          and isinstance(custody['custodian'], str) and custody['custodian'].strip()
          and custody['verification'] == dict(archive=preserved['archive'], sha256=preserved['sha256'],
                                             readback=affected, at=custody['verification']['at'])
          and preserved['readback'] == affected, 'preserved affected generation')
    return instant(custody['verification']['at'])


def readbacks(proof, empty, written, source_empty, retry):
    """Distinguish source schema limitations from observed target absence after restart."""
    mutation = proof['mutation']
    restore = proof['joinedRestoreReceipt']
    generation = effective_generation(restore)
    scope = dict(installation=restore['Plan']['SourceInstallation'], restore=restore['Plan']['Operation'],
                 forward=proof['acceptedOperation'], mutation=mutation['request']['operationId'], generation=generation)
    active, restarted = instant(mutation['activeAt']), instant(proof['restart']['at'])
    final = instant(mutation['finalAt'])
    check(instant(mutation['restoreStarted']) < active < retry < restarted < final,
          'restored readback, forward capture or final ordering')
    loss = mutation['disposition'] == 'accepted-loss'
    check((loss or mutation['disposition'] == 'reconciled')
          and mutation['final'] == dict(empty if loss else written, **scope)
          and proof['restart']['configuration']['StorageGeneration'] == generation, 'final active generation')
    absent = mutation['active'] == dict(source_empty, **scope)
    if loss:
        check(absent and mutation.get('intervention') is None, 'informed loss readback')
        return
    intervention = mutation['intervention']
    when = instant(intervention['at'])
    check(intervention == dict(scope, at=intervention['at'], decision=mutation['decision'],
                               sha256=mutation['preserved']['sha256'], result=written)
          and (absent and restarted < when < final
               or source_empty == empty and mutation['active'] == dict(written, **scope)
               and instant(mutation['restoreStarted']) < when < active), 'authorized reconciliation')


def shell_digests(name):
    """TripMetadataResultDigests for the Id and Name form with all optional inputs omitted."""
    return dict(name=frame_digest(['trip-metadata-result-1', 'name', 's', name]),
                notes=frame_digest(['trip-metadata-result-1', 'notes', 'n', '']),
                isPublic=frame_digest(['trip-metadata-result-2', 'isPublic', 'b', '0']),
                center=frame_digest(['trip-metadata-result-2', 'center', 'p', 'n', '', 'n', '']),
                zoom=frame_digest(['trip-metadata-result-2', 'zoom', 'n', '']),
                coverImage=frame_digest(['trip-metadata-result-2', 'coverImage', 'n', '']))


def persisted_time(value):
    """Both the ledger and the projected Trip round-trip through PostgreSQL microseconds."""
    whole, nanos = instant(value)
    check(nanos % 1000 == 0, 'persisted create precision')
    return whole.replace(microsecond=nanos // 1000)


def acknowledged_create(mutation):
    """Verify the original Web create before trusting any copies of its ledger entry."""
    receipt, request = mutation['receipt'], mutation['request']
    name = request['name']
    fields = dict(receiptContract=CONTRACT, Id=request['tripId'], Name=name)
    permit = create_permit_input(request['subjectId'], fields)
    check(isinstance(receipt, dict) and name.strip() and len(name.encode('utf-16-le')) <= 400
          and request['subjectId'].strip() and request['requestDigest'] == permit['requestDigest']
          and all(receipt[key] == value for key, value in permit.items())
          and receipt['kind'] == 'trip-create' and receipt['adapter'] == 'web'
          and receipt['state'] == receipt['historicalOutcome'] == 'applied' and receipt['futureEffects'] is False
          and receipt['subjectId'] == request['subjectId'] and receipt['operationId'] == request['operationId']
          and mutation['writeStatus'] == 200, 'acknowledged mutation receipt')
    check(set(receipt) == set(permit) | {'subjectId', 'adapter', 'kind', 'operationId', 'executeBeforeUtc',
          'state', 'historicalOutcome', 'futureEffects', 'completedAtUtc', 'receiptRetainUntilUtc', 'result'},
          'create envelope')
    result = receipt['result']
    check(set(result) == {'format', 'tripId', 'outcome', 'fallbackRegionId', 'fallbackRegionOrder', 'isPublic',
          'shareProgressEnabled', 'continuation', 'fieldDigests', 'updatedAtUtc'}, 'create result fields')
    for identifier in (request['tripId'], request['operationId'], result['fallbackRegionId']):
        parsed = UUID(identifier)
        check(parsed.int and str(parsed) == identifier, 'create identity')
    check(bounded(result['format'], 1, 1) and bounded(result['fallbackRegionOrder'], 0, 0)
          and result['outcome'] == 'created' and result['tripId'] == request['tripId']
          and result['continuation'] == 'index' and result['isPublic'] is False
          and result['shareProgressEnabled'] is False and result['fieldDigests'] == shell_digests(name),
          'created Trip projection')
    deadline = persisted_time(receipt['executeBeforeUtc'])
    completed = persisted_time(receipt['completedAtUtc'])
    retained = persisted_time(receipt['receiptRetainUntilUtc'])
    check(timedelta(0) < deadline - completed <= timedelta(minutes=15)
          and retained - deadline == timedelta(days=30), 'create permit or retention')
    # The app stamps the persisted shell and PostgreSQL samples completion independently.
    # Bound both by the observed write interval without ordering their clocks against each other.
    persisted_time(result['updatedAtUtc'])
    start, end = instant(mutation['writesPossible']), instant(mutation['acknowledgedAt'])
    check(start <= instant(result['updatedAtUtc']) <= end and start <= instant(receipt['completedAtUtc']) <= end,
          'create outside acknowledged write interval')


def disposition(proof):
    """Correlate a protected Trip create with retained readbacks across the destructive cutoff."""
    mutation = proof['mutation']
    update = proof['interruptedReceipt']
    restore = proof['joinedRestoreReceipt']['Plan']
    installation = restore['SourceInstallation']
    operation = proof['interruptedOperation']
    receipt, request = mutation['receipt'], mutation['request']
    check(mutation.get('acknowledged', True) is True and mutation.get('writersFenced', True) is True
          and mutation.get('riskShownBeforeRestore', True) is True, 'mutation safeguards')
    acknowledged_create(mutation)
    before, affected, preserved = (mutation[key] for key in ('archive', 'affected', 'preserved'))
    empty = dict(tripId=request['tripId'], rows=0, receipt=None)
    migrations = restore['Target']['Backup']['Source']['ExpectedMigrations']
    source_empty = empty if '20261127120000_TripMetadataReceipts' in migrations else dict(empty, receipt='schema-unavailable')
    written = dict(tripId=request['tripId'], rows=1, receipt=receipt)
    check(isinstance(preserved, dict) and mutation['operation'] == operation and mutation['installation'] == installation
          and before == dict(source_empty, archive=restore['Archive'], sha256=update['RecoverySha256'])
          and affected == dict(written, generation=restore['PreviousGeneration']), 'affected generation')
    verified = preservation(proof, affected)
    decision, when = hosted.approved(mutation['decision'], 'administrator-loss')
    check(decision == dict(purpose='administrator-loss', installation=installation, operation=operation,
                           archive=before, preserved=preserved, disposition=mutation['disposition'],
                           risk='later writes including unobserved changes may be lost'),
          'informed administrator decision')
    first, retry = archives(proof)
    readbacks(proof, empty, written, source_empty, retry)
    check(first < instant(mutation['migrationStarted'])
          < instant(mutation['writesPossible']) <= instant(mutation['acknowledgedAt']) < fenced(mutation['fence'], installation, operation)
          <= instant(mutation['preservedAt']) < verified < instant(when) < instant(mutation['restoreStarted'])
          < instant(mutation['activeAt']) <= instant(proof['restart']['at']),
          'administrator authorization must follow preservation and precede restore')


def external(proof, reference):
    """Verify ordered administrator policy, live HTTPS marker and actual refusal before writer start."""
    restore = proof['joinedRestoreReceipt']['Plan']
    host = restore['Target']['Hostname']
    installation = restore['SourceInstallation']
    events = proof['cutovers']
    operations = (proof['interruptedOperation'], restore['Operation'], proof['acceptedOperation'])
    check(proof['ingress'] == 'external' and len(events) == 3
          and proof.get('writersStopped', True) is True and proof.get('httpsBeforeExposure', True) is True
          and proof.get('legacyWriteStatus', 409) == 409
          and proof.get('policies', ['planning', 'closed', 'planning']) == ['planning', 'closed', 'planning'], 'external cutovers')
    previous, retry = archives(proof)
    for event, operation, mode in zip(events, operations, ('planning', 'closed', 'planning')):
        stopped = fenced(event['fence'], installation, operation)
        policy = event['policy']
        probe = event['https']
        check(previous < stopped <= instant(policy['at']) < instant(probe['at'])
              < instant(event['writerStarted']) <= instant(proof['restart']['at']), 'external ordering')
        check(policy['administrator'] == reference['administrator'] and policy['administrator']
              and policy['operation'] == operation and policy['installation'] == installation
              and policy['mode'] == mode and policy['sha256'] == reference['policies'][mode]
              and re.fullmatch('[a-f0-9]{64}', policy['sha256'])
              and probe['url'] == 'https://' + host + '/.well-known/wayfarer-trip-dispatch'
              and probe['status'] == 200 and probe['tlsVerifyResult'] == 0
              and probe['body'] == 'wayfarer-trip-dispatch-5-' + mode, 'administrator policy or HTTPS marker')
        refusals(probe['refusedPaths'])
        # The restored writer runs before the next quiesced backup. The retry
        # fence may already be in place at capture, but exposure must follow it.
        if operation == proof['acceptedOperation']:
            check(previous < retry < instant(event['writerStarted']), 'retry outside restored/forward exposure')
        if mode == 'closed':
            check(probe['protected'] == dict(path='/api/trip-lifecycle/web/trip-create/operations', status=409,
                                             body=dict(status=409, code='trip-write-upgrade-required')),
                  'restored writer exposed')
        previous = instant(event['writerStarted'])
    check(reference['policies']['planning'] != reference['policies']['closed'], 'external policy unchanged')


def retrieve(kind, reference, source):
    """Pin owner-reviewed recovery workflow, exact execution, upload and immutable artifact."""
    run_id, attempt = hosted.number(reference['run']), hosted.number(reference['attempt'])
    root = f'actions/runs/{run_id}'
    path = f'{root}/attempts/{attempt}'
    run = hosted.api(path)
    workflow = reference['workflow']
    check(re.fullmatch(r'\.github/workflows/[\w-]+\.ya?ml', workflow)
          and run['id'] == run_id and run['run_attempt'] == attempt and run['conclusion'] == 'success'
          and run['repository']['full_name'] == run['head_repository']['full_name'] == hosted.REPOSITORY
          and run['head_sha'] == source and run['path'] == workflow and run['event'] == 'workflow_dispatch'
          and run['workflow_id'] == hosted.api('actions/workflows/' + workflow.split('/')[-1])['id'],
          kind + ' recovery workflow')
    jobs = hosted.listing(path + '/jobs', 'jobs')
    job = hosted.distinct(jobs, 'Recovery ' + kind)
    artifact = hosted.distinct(hosted.listing(root + '/artifacts', 'artifacts'), f'recovery-{attempt}-{kind}')
    check(job['id'] == reference['job'] and artifact['id'] == reference['id']
          and artifact['digest'] == reference['digest'] and artifact['size_in_bytes'] == reference['size'],
          kind + ' reviewed execution')
    hosted.execution(run, job, artifact, 'Upload ' + kind + ' recovery')
    earlier = set()
    if attempt > 1:
        earlier = {row['id'] for row in hosted.listing(f'{root}/attempts/{attempt-1}/jobs', 'jobs')}
    hosted.inspection(jobs, earlier, run, 'recovery ' + kind, artifact)
    proof = hosted.download(artifact, kind + '.json')
    first, _ = archives(proof)
    check(proof['execution'] == dict(run=run_id, attempt=attempt, workflow=workflow, source=source, job=job['id'])
          and ('ubuntu-24.04' if proof['platform'] == 'linux/amd64' else 'ubuntu-24.04-arm') in job['labels']
          and instant(job['started_at']) <= first
          < instant(proof['restart']['at']) <= instant(artifact['created_at']), kind + ' execution interval')
    if kind == 'b1':
        check(instant(proof['mutation']['finalAt']) <= instant(artifact['created_at']), 'final readback outside execution')
    return proof


def independent(kind, reference, context, natives):
    """Owner-reviewed immutable inputs must independently establish the full operation join."""
    proof = retrieve(kind, reference, context['source'])
    check(proof['context'] == context and proof['claim'] == kind and proof['result'] == 'passed', kind)
    platform = proof['platform']
    native = natives[platform]
    check(native.get('materials') and proof.get('materials') == native['materials'],
          'missing or changed recovery materials, regenerate via qualification.yml and repeat recovery')
    owner = native['targetOwner']
    source = authority(native['predecessor'], context['predecessor']['tag'])
    boundary = manifest_of(native['target'], platform)['Sources'][0]
    check(proof['normalFingerprint'] == native['normal']['fingerprint']
          and proof['interruptedOperation'] != native['interruptedOperation']
          and proof.get('restartVerified', True) is True and proof['retainedOwner'] == proof['restart']['operator'] == owner
          and proof['restart']['configuration'] == json.loads(proof['acceptedReceipt']['NewConfiguration'])
          and proof['restart']['health'] == 'healthy', kind + ' independent execution')
    operations(proof, source, owner, boundary, 2)
    first, retry = archives(proof)
    check(instant(native['materials']['createdAt']) <= first, 'recovery predates material handoff')
    check(retry < instant(proof['restart']['at']), 'forward archive after restart')
    check(proof['ingress'] in ('managed', 'external'), 'ingress mode')
    installations(proof, manifest_of(native['predecessor'], platform), manifest_of(native['target'], platform),
                  proof['ingress'])
    for key in ('acceptedOperation', 'interruptedOperation'):
        check(proof[key] != native[key], 'managed receipt substituted for recovery')
    check(proof['restoredReceipt']['RestoreOperation'] != native['restoredReceipt']['RestoreOperation']
          and proof['interruptedReceipt']['RecoveryArchive'] != native['interruptedReceipt']['RecoveryArchive']
          and proof['joinedRestoreReceipt']['Plan']['SourceInstallation']
          != native['joinedRestoreReceipt']['Plan']['SourceInstallation'], 'managed installation or archive reused')
    if kind == 'external':
        external(proof, reference)
    else:
        disposition(proof)
        for journey in (native, native['fresh']):
            check(proof['mutation']['request']['operationId'] != journey['create']['receipt']['operationId'],
                  'managed acknowledgement reused')
    return dict(reference=reference, platform=platform, operation=proof['interruptedOperation'],
                restore=proof['restoredReceipt']['RestoreOperation'], accepted=proof['acceptedOperation'])


def evaluate(context, natives, identifier):
    """Preserve each technical outcome for readiness composition, with no release authorization."""
    if context['transition'] != 'replacement':
        return {}
    try:
        body, _ = hosted.approved(identifier, 'recovery')
    except (version.ValidationError, KeyError, ValueError, TypeError) as error:
        return {kind: dict(blocked=f'RECOVERY_APPROVAL unavailable: {error}') for kind in ('external', 'b1')}
    check(body['source'] == context['source'] and body['target'] == context['target'], 'recovery review scope')
    if isinstance(body.get('external'), dict) and isinstance(body.get('b1'), dict):
        check(not body['external'].get('id') or body['external']['id'] != body['b1'].get('id'),
              'duplicate recovery authority')
    results = {}
    for kind in ('external', 'b1'):
        try:
            check(kind in body and isinstance(body[kind], dict) and body[kind].get('id'), 'missing ' + kind + ' artifact')
            results[kind] = independent(kind, body[kind], context, natives)
        except (version.ValidationError, ValueError, KeyError, TypeError, IndexError, AttributeError, zipfile.BadZipFile) as error:
            results[kind] = dict(blocked=f'{error}. Reconcile or refresh the reviewed {kind} recovery artifact.')
    return results
