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


def operations(record, source, target, boundary, protocol):
    """Join interrupted, archived, restored and accepted plans to the held recovery archive."""
    interrupted = record['interruptedReceipt']
    restored = record['restoredReceipt']
    joined = record['joinedRestoreReceipt']
    accepted = record['acceptedReceipt']
    restore = joined['Plan']
    check(target == record['targetOwner'] == record['recoveredOwner'] == restore['OperatorOwner'], 'owner')
    for update in (interrupted, restored, accepted):
        plan = update['Plan']
        check(update['Schema'] == plan['UpdateProtocol'] == protocol and plan['OperatorOwner'] == target
              and plan['Current']['Release'] == source and plan['Target']['Release'] == target
              and plan['Boundary'] == boundary and plan['RecoveryRequirement'] == 'fresh-verified-quiesced-held'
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
    check(len({UUID(value) for value in ids}) == len(ids), 'operation reuse')


def installations(record, source, target, mode):
    """Corroborate the actual platform and selected images in every persisted installation."""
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
    operations(record, authority(old, predecessor['tag']), owner, boundary, protocol)
    installations(record, source, actual, 'managed')
    lifecycle(record, source, actual)
    return owner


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
              and journey[key]['trip-dispatch-minimum']['hex'] == '350a' and len(journey['refusedPaths']) >= 10,
              'protected lifecycle')
