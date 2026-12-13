"""Reconcile measured candidate bytes with the native inspect and operation records."""
import copy
import hashlib
import json
import re
from uuid import UUID

import bundle
import image
import public_bundle
import version


def check(condition, claim):
    """Report the first broken evidence join."""
    if not condition:
        raise version.ValidationError('contradictory qualification evidence: ' + claim)


def unique(items):
    """Reject duplicate authorities before JSON decoding can discard them."""
    result = dict(items)
    check(len(result) == len(items), 'duplicate JSON key')
    return result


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
    operator = manifest['Operator']
    check(manifest['Schema'] == manifest['ConfigurationSchema'] == manifest['BundleContract'] == 1
          and manifest.get('LegacyCapture') is None and operator['Contract'] == 1
          and operator['ManifestSchemas'] == operator['ArchiveSchemas'] == [1]
          and operator['InstallationSchemas'] == [1, 2, 3, 4]
          and operator['Version'] == manifest['Application']['CompiledVersion'] == facts['version']
          and version.parse_semver(operator['MinimumVersion']) <= version.parse_semver(operator['Version']),
          'release or operator contract')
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
    migrations = sorted(path.stem for path in (version.REPO_ROOT / 'Migrations').glob('*.cs')
                        if path.name[0].isdigit() and not path.name.endswith('.Designer.cs'))
    check(manifest['Application']['Migrations'] == migrations
          and manifest['Application']['TerminalMigration'] == migrations[-1], 'compiled migration inventory')
    db = next(row for row in bundle.accepted_database()['platforms'] if row['platform'] == platform)
    check(images['DatabaseDigest'] == db['platformDigest'] and images['CaddyDigest'] == bundle.CADDY
          and images['ApplicationRepository'] == image.IMAGE and images['ApplicationDigest'] == images['PlatformDigest']
          and re.fullmatch('sha256:[a-f0-9]{64}', images['PlatformDigest']), 'image identity')
    for path in bundle.PAYLOADS[:7]:
        root = 'tools/release' if path == 'INSTALL.md' else 'deploy/compose'
        check(facts['files'][path] == bundle.digest(version.REPO_ROOT / root / path), path)
    return manifest


def plan_identity(receipt):
    """Match Plan.Hash over the ordered System.Text.Json bytes emitted by these ASCII fixtures."""
    encoded = json.dumps(receipt['Plan'], separators=(',', ':'))
    # Default .NET encoding escapes quotes inside OldConfiguration and HTML-sensitive characters.
    encoded = encoded.replace(r'\"', r'\u0022')
    for char in "&<>'`":
        encoded = encoded.replace(char, f'\\u{ord(char):04X}')
    check(hashlib.sha256(encoded.encode()).hexdigest() == receipt['PlanHash'], 'operation plan hash')


def recovery_binding(config, manifest):
    """Compare the retained backup source and layout with authenticated release files."""
    files = {item['Path']: item['Sha256'] for item in manifest['Files']}
    layout = hashlib.sha256(b''.join(bytes.fromhex(files[name]) for name in bundle.PAYLOADS[:4])).hexdigest()
    payload = hashlib.sha256(b''.join(bytes.fromhex(files[name]) for name in bundle.PAYLOADS[-2:])).hexdigest()
    backup = config['Backup']
    source = backup['Source']
    check(backup['Enabled'] is True and backup['PayloadSha256'] == source['PayloadFingerprint'] == payload
          and source['BundleFingerprint'] == layout and source['ExpectedMigrations'] == manifest['Application']['Migrations']
          and source['SourceRevision'] == manifest['SourceRevision'] and source['ApplicationVersion'] == manifest['Version']
          and source['Project'] == config['Project'] and source['Platform'] == manifest['Platform']
          and source['ApplicationImage'] == image.IMAGE + '@' + config['AppDigest']
          and source['DatabaseImage'] == image.IMAGE + '-db@' + config['DbDigest'], 'recovery payload or layout')


def configurations(record, source, target):
    """Join activation, restore and retry to independently retained configuration snapshots."""
    first = record['interruptedReceipt']
    joined = record['joinedRestoreReceipt']
    restore = joined['Plan']
    current = first['Plan']['Current']
    payload = current['Backup']['PayloadSha256']
    check(restore['Target'] == current and restore['Root'] == first['Plan']['Root']
          and restore['BundleFingerprint'] == current['Backup']['Source']['BundleFingerprint']
          and restore['CapturePayloadFingerprint'] == restore['RestorePayloadFingerprint'] == payload
          and restore['PreviousGeneration'] == current.get('StorageGeneration') and not restore['NewInstall']
          and joined['WritesPossible'] is True and joined['OldConfiguration'] == first['NewConfiguration']
          == record['restoredReceipt']['NewConfiguration'], 'restore payload or installation')
    recovered = json.loads(joined['NewConfiguration'], object_pairs_hook=unique)
    check(re.fullmatch('[a-f0-9]{32}', restore['CandidateGeneration'])
          and recovered == dict(current, StorageGeneration=restore['CandidateGeneration'], IngressOperator=record['targetOwner'])
          == record['acceptedReceipt']['Plan']['Current'], 'restored generation or retained configuration')
    for update in (first, record['acceptedReceipt']):
        plan = update['Plan']
        before, after = plan['Current'], plan['Target']
        active = json.loads(update['NewConfiguration'], object_pairs_hook=unique)
        check(plan['Root'] == restore['Root'] and json.loads(plan['OldConfiguration'], object_pairs_hook=unique) == before
              and after == dict(before, Bundle=after['Bundle'], AppDigest=after['AppDigest'],
                                Release=after['Release'], IngressOperator=record['targetOwner'])
              and dict(active, Backup=after['Backup']) == after
              and active['Backup']['Generation'] == update['PlanHash']
              and active['Backup']['Payload'] == after['Bundle'] + '/wayfarer-recovery', 'activation configuration')
        recovery_binding(before, source)
        recovery_binding(active, target)


def operations(record, source, target, boundary, protocol):
    """Join interrupted, archived, restored and accepted plans to the held recovery archive."""
    interrupted = record['interruptedReceipt']
    restored = record['restoredReceipt']
    joined = record['joinedRestoreReceipt']
    accepted = record['acceptedReceipt']
    restore = joined['Plan']
    for receipt in (interrupted, restored, joined, accepted):
        plan_identity(receipt)
    check(interrupted['RestoreOperation'] is None and not interrupted['RestoreAccepted']
          and accepted['RestoreOperation'] is None and accepted['RecoverySha256'] != interrupted['RecoverySha256']
          and UUID(restore['SourceInstallation']).int, 'archive or restore state')
    check(target == record['targetOwner'] == record['recoveredOwner'] == restore['OperatorOwner'], 'owner')
    for update in (interrupted, restored, accepted):
        plan = update['Plan']
        check(update['Schema'] == plan['UpdateProtocol'] == protocol and plan['OperatorOwner'] == target
              and plan['Current']['Release'] == source and plan['Target']['Release'] == target
              and plan['Boundary'] == boundary and plan['RecoveryRequirement'] == 'fresh-verified-quiesced-held'
              and plan['Fencing'] == 'stop-app-jobs-ingress-scheduler;restart=no'
              and plan['Current']['Installation'] == plan['Target']['Installation'] == restore['SourceInstallation'],
              'update plan')
        check(update['MigrationPossible'] is True and update['WritesPossible'] is True
              and update['MigrationExit'] == 0 and re.fullmatch('[0-9a-f]{64}', update['RecoverySha256']),
              'exposure and held recovery')
    check(interrupted['Plan'] == restored['Plan'] and interrupted['PlanHash'] == restored['PlanHash']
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
    ids = [record['interruptedOperation'], record['acceptedOperation'], restore['Operation'],
           restore['Archive'], accepted['RecoveryArchive']]
    check(all(UUID(value).int for value in ids) and len({UUID(value) for value in ids}) == len(ids), 'operation reuse')


def installations(record, source, target, mode):
    """Corroborate the actual platform and selected images in every persisted installation."""
    configurations(record, source, target)
    for name in ('interruptedReceipt', 'restoredReceipt', 'acceptedReceipt', 'joinedRestoreReceipt'):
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
            check(installation['Mode'] == mode and installation['Platform'] == manifest['Platform']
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
    installations(record, source, actual, 'managed')
    if protocol == 3:
        check(record['observedModes'] == ['planning', 'segment-only', 'planning']
              and record['predecessorRefused'] == ['plan', 'dispatch-plan', 'accept', 'resume', 'restore']
              and record['tripDispatchFloor']['trip-dispatch-minimum']['hex'] == '350a', 'Planning journey')
    else:
        lifecycle(record, source, actual)
    return owner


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


def lifecycle(record, source, target):
    """Require managed TLS, retained writer restrictions and real fresh and upgraded writes."""
    for proxy, manifest in ((record['sourceProxy'], source), (record['recoveredProxy'], source),
                            (record['targetProxy'], target), (record['acceptedProxy'], target),
                            (record['fresh']['proxy'], target)):
        expected_version = 'v2.11.4 ' if manifest is source else 'v2.11.7 '
        check(proxy['version'].startswith(expected_version) and proxy['reference'] == 'caddy@' + manifest['Images']['CaddyDigest']
              and proxy['platform'] == manifest['Platform'] and proxy['mounts'], 'proxy')
    check(all(record['tls'][key] for key in ('account', 'certificate', 'volumes', 'leaf')), 'TLS')
    deletion = record['delayedDelete']
    check(deletion['status'] == 409 and deletion['refusal']['code'] == 'trip-write-upgrade-required'
          and deletion['tripRowsBefore'] == deletion['tripRowsAfter'] == 1 and deletion['sourceControlDeleted'],
          'restored writer')
    for journey, key in ((record, 'tripDispatchFloor'), (record['fresh'], 'floor')):
        write = journey['create']
        check(write['writeStatus'] == 200 and write['tripRows'] == 1 and write['writeBodyDiscarded']
              and write['receipt']['state'] == 'applied' and write['receipt']['result']['outcome'] == 'created'
              and journey[key]['trip-dispatch-minimum']['hex'] == '350a',
              'protected lifecycle')
        refusals(journey['refusedPaths'])
