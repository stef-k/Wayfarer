"""Reconcile measured candidate bytes with the native inspect and operation records."""
import copy
import hashlib
import json
import re
import subprocess
from uuid import UUID

import bundle
import image
import public_bundle
import proxy_evidence
import version
from receipt_evidence import (archives, check, readiness,
                              joined_authorization, reconciliation, unique)


def observe(directory, inspect, protocol):
    """Retain the original bytes and independently measure every file in the fixed inventory."""
    raw = (directory / 'release.json').read_bytes().decode()
    manifest = json.loads(raw, object_pairs_hook=unique)
    files = {path: bundle.digest(directory / path) for path in bundle.PAYLOADS}
    return dict(raw=raw, files=files, protocol=protocol, inspected=inspect, fingerprint=inspect['Fingerprint'],
                version=manifest['Version'], revision=manifest['SourceRevision'],
                platform=manifest['Platform'], operatorSha256=files['wayfarerctl'])


def manifest_of(facts, platform):
    """Reconstruct the shipped release fingerprint without trusting the owner summary."""
    raw = facts['raw'].encode()
    manifest = json.loads(raw, object_pairs_hook=unique)
    digest = hashlib.sha256(b'wayfarer-release:1:1\n' + hashlib.sha256(raw).digest())
    files = facts['files']
    check(set(files) == set(bundle.PAYLOADS) and len(manifest['Files']) == len(files), 'inventory')
    for path in sorted(files):
        item = dict(Path=path, Mode=bundle.mode(path), Type='file', Sha256=files[path])
        check(item in manifest['Files'] and re.fullmatch('[a-f0-9]{64}', files[path]), path)
        digest.update(path.encode() + b'\n' + bytes.fromhex(files[path]))
    check(digest.hexdigest() == facts['fingerprint'] and facts['operatorSha256'] == files['wayfarerctl'],
          'measured fingerprint or executable')
    check(manifest['Platform'] == facts['platform'] == platform and manifest['Repository'] == image.SOURCE
          and manifest['SourceRevision'] == facts['revision'] and manifest['Version'] == facts['version'],
          'manifest source')
    check(manifest['Status'] in ('candidate', 'stable') and re.fullmatch('[a-f0-9]{40}', facts['revision'])
          and manifest['Tag'] == ('v' + facts['version'] if manifest['Status'] == 'stable' else None),
          'release identity')
    operator = manifest['Operator']
    check(manifest['Schema'] == manifest['ConfigurationSchema'] == manifest['BundleContract'] == 1
          and manifest.get('LegacyCapture') is None and operator['Contract'] == 1
          and operator['ManifestSchemas'] == operator['ArchiveSchemas'] == [1]
          and operator['InstallationSchemas'] == [1, 2, 3, 4]
          and operator['Version'] == manifest['Application']['CompiledVersion'] == facts['version']
          and version.parse_semver(operator['MinimumVersion']) <= version.parse_semver(operator['Version']),
          'release or operator contract')
    app = manifest['Application']
    check(app['DataProtectionName'] == 'Wayfarer' and app['ProtectedCredentialRequirement'] == 'ready'
          and app['SupportedLegacySourceSchemas'] in ([], [2])
          and re.fullmatch('[A-Za-z0-9.-]{1,128}', app['QuartzCompatibilityContract'])
          and app['Ring'] == 'data-protection' and app['Uploads'] == 'uploads'
          and re.fullmatch(r'[0-9]+(?:[.][0-9]+){3}', app['WorkerVersion']), 'application recovery contract')
    if '20261129120000_SegmentProviderDurationBasis' in app['Migrations']:
        check(version.parse_semver(operator['MinimumVersion']) >= (1, 9, 23)
              and 3 in operator['UpdateReceiptSchemas'] and 3 in operator['RestoreReceiptSchemas'], 'Segment capability')
    for key in ('UpdateReceiptSchemas', 'RestoreReceiptSchemas'):
        check(operator[key] in ([1], [1, 2], [1, 2, 3]), key)
    check(all(manifest['Images'][key] == value for key, value in bundle.DATABASE_PROFILE.items()), 'database profile')
    name = manifest['Tag'] or f"candidate-v{facts['version']}-{facts['revision']}"
    inspected = facts['inspected']
    check(inspected['Integrity'] == 'validated' and inspected['Release'] == name
          and inspected['Status'] == manifest['Status'] and inspected['Fingerprint'] == facts['fingerprint']
          and inspected['Images'] == 'not-qualified', 'native release inspect')
    return manifest


def authority(facts, name):
    """Derive the exact C# release authority from measured payload facts."""
    return dict(Name=name, Fingerprint=facts['fingerprint'], OperatorVersion=facts['version'],
                OperatorSha256=facts['operatorSha256'])


# Pin both sides of the independent Planning regression when release numbering moves on.
PLANNING_SOURCE = 'bf6ad80c66bc035383c66f5d49bea6e2bedca909'
PLANNING_TARGET = 'dae2f2811ff3b648a2c2cba91ee4575ae7f2c985'


def candidate(facts, platform, revision, number, protocol):
    """Require the actual compiled candidate, including retained recovery capabilities."""
    manifest = manifest_of(facts, platform)
    operator = manifest['Operator']
    images = manifest['Images']
    check(manifest['Status'] == 'candidate' and manifest['Tag'] is None and facts['revision'] == revision
          and facts['version'] == operator['Version'] == manifest['Application']['CompiledVersion']
          == images['OciVersion'] == number and manifest['Schema'] == 1, 'compiled candidate')
    check(operator == facts['protocol'] and operator['Contract'] == 1, 'operator protocol')
    required = {1, protocol}
    if version.parse_semver(number) >= (1, 9, 24):
        required.add(3)
        check(version.parse_semver(operator['MinimumVersion']) >= (1, 9, 24), 'operator floor')
    for key in ('UpdateReceiptSchemas', 'RestoreReceiptSchemas'):
        check(required.issubset(operator[key]), key)
    return candidate_payload(manifest, facts, platform, revision)


def candidate_payload(manifest, facts, platform, revision):
    """Check compiled resources and templates against the corresponding source."""
    images = manifest['Images']
    # A pinned historical build uses its own migration inventory and shipped files.
    def digest(path):
        """Compare the same tracked inputs used by the producer."""
        if revision == PLANNING_TARGET:
            return hashlib.sha256(subprocess.check_output(['git', 'show', revision + ':' + path], cwd=version.REPO_ROOT)).hexdigest()
        return bundle.digest(version.REPO_ROOT / path)

    paths = (version.REPO_ROOT / 'Migrations').glob('*.cs')
    if revision == PLANNING_TARGET:
        listing = subprocess.check_output(['git', 'ls-tree', '--name-only', revision + ':Migrations'], cwd=version.REPO_ROOT, text=True)
        paths = (version.REPO_ROOT / name for name in listing.splitlines() if name.endswith('.cs'))
    migrations = sorted(path.stem for path in paths if path.name[0].isdigit() and not path.name.endswith('.Designer.cs'))
    check(manifest['Application']['QuartzSha256'] == digest('Scripts/tables_postgres.sql'), 'Quartz resource')
    check(manifest['Application']['Migrations'] == migrations
          and manifest['Application']['TerminalMigration'] == migrations[-1], 'compiled migration inventory')
    db = next(row for row in bundle.accepted_database()['platforms'] if row['platform'] == platform)
    check(images['DatabaseDigest'] == db['platformDigest'] and images['CaddyDigest'] == bundle.CADDY
          and images['ApplicationRepository'] == image.IMAGE and images['ApplicationDigest'] == images['PlatformDigest']
          and re.fullmatch('sha256:[a-f0-9]{64}', images['PlatformDigest']), 'image identity')
    for path in bundle.PAYLOADS[:7]:
        root = 'tools/release' if path == 'INSTALL.md' else 'deploy/compose'
        check(facts['files'][path] == digest(root + '/' + path), path)
    return manifest


def recovery_binding(config, manifest):
    """Compare the retained backup source and layout with authenticated release files."""
    files = {item['Path']: item['Sha256'] for item in manifest['Files']}
    layout = hashlib.sha256(b''.join(bytes.fromhex(files[name]) for name in bundle.PAYLOADS[:4])).hexdigest()
    payload = hashlib.sha256(b''.join(bytes.fromhex(files[name]) for name in bundle.PAYLOADS[-2:])).hexdigest()
    backup = config['Backup']
    app = manifest['Application']
    snapshot = backup['Source']['QuartzSnapshotFingerprint']
    # ReleaseBundle.Target(currentCapture: true) plus the observed per-installation snapshot.
    expected = dict(Kind='compose', ApplicationName=app['DataProtectionName'], ApplicationVersion=app['CompiledVersion'],
                    SourceRevision=manifest['SourceRevision'], Platform=manifest['Platform'], Project=config['Project'],
                    ReleaseStatus='released' if manifest['Status'] == 'stable' else 'candidate',
                    ApplicationImage=image.IMAGE + '@' + config['AppDigest'],
                    DatabaseImage=image.IMAGE + '-db@' + config['DbDigest'],
                    BundleFingerprint=layout, PayloadFingerprint=payload, StableIdentity='ready',
                    ExpectedMigrations=app['Migrations'], WorkerVersion=app['WorkerVersion'], ConfigurationSchema=3,
                    QuartzCompatibilityContract=app['QuartzCompatibilityContract'], QuartzSnapshotFingerprint=snapshot,
                    SupportedLegacySourceSchemas=app['SupportedLegacySourceSchemas'])
    check(backup['Enabled'] is True and backup['PayloadSha256'] == payload and backup['Source'] == expected
          and backup['Uploads'] == app['Uploads'] and backup['Ring'] == app['Ring']
          and re.fullmatch('[a-f0-9]{64}', backup['Generation']) and re.fullmatch('[a-f0-9]{32}', snapshot), 'recovery payload or source contract')


def configurations(record, source, target):
    """Join activation, restore and retry to independently retained configuration snapshots."""
    first = record['interruptedReceipt']
    joined = record['joinedRestoreReceipt']
    restore = joined['Plan']
    current = first['Plan']['Current']
    joined_authorization(joined)
    payload = current['Backup']['PayloadSha256']
    check(restore['Target'] == current and restore['Root'] == first['Plan']['Root']
          and restore['BundleFingerprint'] == current['Backup']['Source']['BundleFingerprint']
          and restore['CapturePayloadFingerprint'] == restore['RestorePayloadFingerprint'] == payload
          and restore['PreviousGeneration'] == current.get('StorageGeneration')
          and joined['RestartPolicies'] == first['RestartPolicies']
          and joined['Containers'][:len(first['Containers'])] == first['Containers']
          and joined['WritesPossible'] is True and joined['OldConfiguration'] == first['NewConfiguration']
          == record['restoredReceipt']['NewConfiguration'], 'restore payload or installation')
    check(joined['SecretsFingerprint'] == restore['LocalSecretsFingerprint'] == first['Plan']['SecretsFingerprint']
          == record['acceptedReceipt']['Plan']['SecretsFingerprint']
          and re.fullmatch('[a-f0-9]{64}', joined['SecretsFingerprint'])
          and joined['ProtectedCredentialStatus'] in ('none present', 'readable'), 'restore credentials')
    recovered = json.loads(joined['NewConfiguration'], object_pairs_hook=unique)
    # The typed inspector checks EffectivePlan. Match the resulting storage to the actual handoff.
    generation = recovered['StorageGeneration']
    volumes = [f"{current['Project']}_{role}_{generation}" for role in ('db-data', 'app-data', 'app-cache')]
    prefix = f"{current['Project']}-restore-{generation}-"
    check(joined['Volumes'][-3:] == volumes and generation != restore['PreviousGeneration']
          and all(prefix + role in joined['Containers'] for role in ('db', 'initialize', 'files', 'sql', 'inspect'))
          and joined['NewConfiguration'] == record['acceptedReceipt']['Plan']['OldConfiguration']
          and recovered == dict(current, StorageGeneration=generation, IngressOperator=record['targetOwner'])
          == record['acceptedReceipt']['Plan']['Current'], 'restored generation or retained configuration')
    resumes = record.get('resumes', {})
    check(isinstance(resumes, dict) and set(resumes) <= {record['interruptedOperation'], record['acceptedOperation']},
          'unrelated resume')
    readiness(record['activeHistory'])
    # Resolved and resume observations repeat these same two operations.
    updates = first, record['acceptedReceipt']
    containers = [update[key] for update in updates for key in ('MigrationContainerId', 'HistoryContainerId')
                  if update[key] is not None]
    check(len(containers) == len(set(containers)), 'maintenance container reused across roles or operations')
    for update in updates:
        plan = update['Plan']
        before, after = plan['Current'], plan['Target']
        active = json.loads(update['NewConfiguration'], object_pairs_hook=unique)
        check(plan['Root'] == restore['Root'] and json.loads(plan['OldConfiguration'], object_pairs_hook=unique) == before
              and after == dict(before, Bundle=after['Bundle'], AppDigest=after['AppDigest'],
                                Release=after['Release'], Platform=target['Platform'], IngressOperator=record['targetOwner']),
              'update configuration drift')
        reconciliation(update, target['Application'], resumes.get(plan['Operation']), record['activeHistory'])
        recovery_binding(before, source)
        recovery_binding(active, target)


def operations(record, source, target, boundary, protocol):
    """Join interrupted, archived, restored and accepted plans to the held recovery archive."""
    interrupted = record['interruptedReceipt']
    restored = record['restoredReceipt']
    joined = record['joinedRestoreReceipt']
    accepted = record['acceptedReceipt']
    restore = joined['Plan']
    check(interrupted['RestoreOperation'] is None and not interrupted['RestoreAccepted']
          and accepted['RestoreOperation'] is None and accepted['RecoverySha256'] != interrupted['RecoverySha256']
          and UUID(restore['SourceInstallation']).int, 'archive or restore state')
    check(target == record['targetOwner'] == record['recoveredOwner'] == restore['OperatorOwner'], 'owner')
    for update in (interrupted, restored, accepted):
        plan = update['Plan']
        check(update['Schema'] == plan['UpdateProtocol'] == protocol and plan['OperatorOwner'] == target
              and plan['Current']['Release'] == source and plan['Target']['Release'] == target
              and plan['Boundary'] == boundary
              and plan['Current']['Installation'] == plan['Target']['Installation'] == restore['SourceInstallation'],
              'update plan')
        check(update['MigrationPossible'] is True and update['WritesPossible'] is True
              and update['RecoverySha256'] != '0'*64 and re.fullmatch('[0-9a-f]{64}', update['RecoverySha256']),
              'exposure and held recovery')
    archives(record)
    check(restored == dict(interrupted, RestoreOperation=restore['Operation'], RestoreAccepted=True, Resolved=True)
          and interrupted['Phase'] == restored['Phase'] == 8 and interrupted['Resolved'] is False
          and restored['RestoreAccepted'] is True and restored['Resolved'] is True
          and accepted['Phase'] == 9 and accepted['Resolved'] is True and not accepted['RestoreAccepted'],
          'update outcomes')
    check(joined['Schema'] == protocol and joined['Phase'] == 8 and restore['CaptureMode'] == 'quiesced'
          and restore['Target']['Release'] == source and restore['Operation'] == restored['RestoreOperation']
          and restore['FromUpdate'] == interrupted['Plan']['Operation'] == record['interruptedOperation']
          and accepted['Plan']['Operation'] == record['acceptedOperation'], 'restore join')
    check(restore['Archive'] == interrupted['RecoveryArchive'] == restored['RecoveryArchive']
          and restore['ArchiveSha256'] == interrupted['RecoverySha256'] == restored['RecoverySha256'],
          'held archive')
    ids = [restore['SourceInstallation'], record['interruptedOperation'], record['acceptedOperation'], restore['Operation'],
           restore['Archive'], accepted['RecoveryArchive']]
    check(all(UUID(value).int and str(UUID(value)) == value for value in ids) and len({UUID(value) for value in ids}) == len(ids), 'operation reuse')


def installations(record, source, target, mode):
    """Corroborate the actual platform and selected images in every persisted installation."""
    configurations(record, source, target)
    # operations() requires the resolved copy to repeat the interrupted plan exactly.
    for name in ('interruptedReceipt', 'acceptedReceipt', 'joinedRestoreReceipt'):
        plan = record[name]['Plan']
        if name == 'joinedRestoreReceipt':
            sides = [(plan['Target'], source)]
        else:
            sides = [(plan['Current'], source), (plan['Target'], target)]
            migrations = target['Application']['Migrations']
            check(plan['TargetMigrations'] == migrations
                  and plan['MigrationDelta'] == migrations[len(source['Application']['Migrations']):]
                  and plan['Target']['IngressOperator'] == record['targetOwner'], 'migration or retained owner')
        for installation, manifest in sides:
            check(installation['Schema'] == 4 and installation['Bundle'] == plan['Root'] + '/releases/' + installation['Release']['Name']
                  and installation['Mode'] == mode and ('linux/amd64' if installation.get('Platform') is None else installation['Platform']) == manifest['Platform']
                  and installation['AppDigest'] == manifest['Images']['PlatformDigest']
                  and installation['DbDigest'] == manifest['Images']['DatabaseDigest'], 'installed payload')
    check(record['acceptedReceipt']['Plan']['Current']['IngressOperator'] == record['targetOwner'],
          'retained owner after restore')


def managed(record, platform, revision, number, predecessor, protocol=2):
    """Bound qualification-only substitution to the operator and the constructed source boundary."""
    old, normal, exercised = (record[key] for key in ('predecessor', 'normal', 'target'))
    source = manifest_of(old, platform)
    check(old['fingerprint'] == predecessor['fingerprints'][platform]
          and old['revision'] == predecessor['sourceRevision'] and source['Tag'] == predecessor['tag'],
          'public predecessor')
    original = candidate(normal, platform, revision, number, protocol)
    actual = candidate(exercised, platform, revision, number, protocol)
    expected = copy.deepcopy(original)
    check(expected['Sources'] == [] and normal['operatorSha256'] != exercised['operatorSha256'], 'normal candidate')
    boundary = public_bundle.boundary(source, old['fingerprint'], original)
    expected['Sources'] = [boundary]
    next(item for item in expected['Files'] if item['Path'] == 'wayfarerctl')['Sha256'] = exercised['operatorSha256']
    check(actual == expected, 'disposable substitution')
    owner = authority(exercised, f'candidate-v{number}-{revision}')
    name = predecessor['tag'] or f"candidate-v{old['version']}-{old['revision']}"
    operations(record, authority(old, name), owner, boundary, protocol)
    retained_floor(record['tripDispatchFloor'], owner)
    if revision != PLANNING_TARGET:
        fallback_refusals(record['fallbackWrites'])
        check_replacement(record['replacement'], record['create'])
    if protocol == 3:
        check(record['observedModes'] == ['planning', 'segment-only', 'planning']
              and record['predecessorRefused'] == ['plan', 'dispatch-plan', 'accept', 'resume', 'restore'],
              'Planning journey')
    return owner


CONTRACT = 'trip-lifecycle-receipt-1'


def create_permit_input(subject, fields):
    """Hash the published form fields as ordered length-prefixed frames."""
    registry = ('receiptContract', 'Id', 'Name', 'Notes', 'IsPublic', 'ShareProgressEnabled',
                'CenterLat', 'CenterLon', 'Zoom', 'CoverImageUrl', 'submitAction')
    frames = [CONTRACT, 'trip-create', 'web', subject, 'form', bytes(4)]
    for field in registry:
        frames.extend((field, int(field in fields).to_bytes(4, 'big')))
        if field in fields:
            frames.append(fields[field])
    return dict(contract=CONTRACT, scope=[], requestDigest=frame_digest(frames))


def frame_digest(frames):
    """Apply the shared Trip metadata length framing to request or result values."""
    digest = hashlib.sha256()
    for frame in frames:
        data = frame.encode() if isinstance(frame, str) else frame
        digest.update(len(data).to_bytes(4, 'big'))
        digest.update(data)
    return 'sha256:' + digest.hexdigest()


def refusal_routes(trip):
    """The ten legacy and composition POST shapes exercised through the listener."""
    return ['/uSeR/tRiP/cReAtE/', f'/USER/TRIP/DELETE/{trip}/', '/User/Trip/Clone',
              '/user/trip/IMPORT/', '/User/Trip/ToggleShareProgress', '/API/TRIP-COMPOSITIONS/versions/',
              '/api/TRIP-COMPOSITIONS/', f'/api/trip-compositions/{trip.replace("-", "")}/ACTIONS/',
              f'/api/trip-compositions/{trip}/finish/', '/api/trip-compositions/COPY/']


def refusals(rows):
    """Require one actual response per route, preserving the common trip identity."""
    check(len(rows) == 10 and all(isinstance(row, dict) for row in rows), 'refusal observations')
    trip = str(UUID(rows[1]['path'].split('/')[-2]))
    check(rows == [dict(path=path, status=409, body=dict(status=409, code='trip-write-upgrade-required'))
                   for path in refusal_routes(trip)], 'refusal routes and outcomes')


def fallback_routes():
    """Probe affected families with impossible IDs through each recovered listener."""
    zero = str(UUID(int=0))
    trip = '/api/trips/' + zero
    return [('PUT', trip), ('PUT', f'{trip}/editor/places/{zero}/receipt'),
            ('pAtCh', trip + '/conditional'), ('PATCH', f'{trip}/planning/place/{zero}/receipt'),
            ('POST', trip + '/editor/metadata/conditional/operations'),
            ('POST', '/api/trips/native/import'), ('POST', f'/api/trips/compositions/{zero}/actions'),
            ('POST', '/api/trip-lifecycle/bearer/copy/operations')]


def fallback_refusals(rows):
    """Require private upgrade refusals even for bearer and mixed writes."""
    check(rows == [dict(method=method, path=path, status=409, cache='private, no-store',
                        body=dict(status=409, code='trip-write-upgrade-required'))
                   for method, path in fallback_routes()], 'Trip replacement fallback')


def check_replacement(result, create):
    """Bind the marked Notes operation and persisted readback to this journey's new Trip."""
    scope, marker = result['replacementBase'].rsplit('.', 1)
    check(result['tripId'] == create['tripId'] and result['replacementCheck'] == 1
          and result['state'] == 'applied' and result['notesHtml'] == 'Gate'
          and re.fullmatch(r'r1[.][0-9a-f]{64}', scope) and UUID(marker).int and str(UUID(marker)) == marker,
          'protected Notes')


def retained_floor(files, owner):
    """Compare the protected on-disk Planning authority to the exercised executable."""
    marker, retained = files['trip-dispatch-minimum'], files['trip-dispatch-planning-owner.json']
    raw = json.dumps(owner, separators=(',', ':')).encode()
    check(marker['hex'] == '350a' and marker['protection'] == retained['protection'] == '0:0:600:1'
          and retained['sha256'] == hashlib.sha256(raw).hexdigest(), 'retained Planning operator')


def public_permit(permit):
    """Only correlation fields may leave the disposable runner. Exclude the attempt proof."""
    return {key: permit[key] for key in ('contract', 'scope', 'subjectId', 'kind', 'adapter',
                                         'requestDigest', 'operationId', 'executeBeforeUtc')}


def check_create(write):
    """Match the recovered receipt to the issued permit and the independently queried Trip."""
    receipt, permit = write['receipt'], write['permit']
    check(write['writeStatus'] == 200 and write['tripRows'] == 1 and write['writeBodyDiscarded'] is True
          and receipt['state'] == receipt['historicalOutcome'] == 'applied' and receipt['futureEffects'] is False
          and receipt['result']['outcome'] == 'created' and receipt['result']['tripId'] == write['tripId']
          and permit['contract'] == CONTRACT and permit['scope'] == []
          and permit['kind'] == 'trip-create' and permit['adapter'] == 'web'
          and permit == public_permit(receipt),
          'protected lifecycle')


def lifecycle(record, source, target):
    """Require managed TLS, retained writer restrictions and real fresh and upgraded writes."""
    proxy_evidence.replacement(record, source, target)
    deletion = record['delayedDelete']
    check(deletion['status'] == 409 and deletion['refusal']['code'] == 'trip-write-upgrade-required'
          and deletion['tripRowsBefore'] == deletion['tripRowsAfter'] == 1 and deletion['sourceControlDeleted'],
          'restored writer')
    retained_floor(record['fresh']['floor'], record['targetOwner'])
    check(record['create']['receipt']['operationId'] != record['fresh']['create']['receipt']['operationId'],
          'fresh write reused')
    for journey in (record, record['fresh']):
        check_create(journey['create'])
        check_replacement(journey['replacement'], journey['create'])
        refusals(journey['refusedPaths'])
