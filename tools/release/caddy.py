"""Exact proxy bridge and read-only pre-publication compatibility qualification."""
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import tarfile
import tempfile

import image
import version

POLICY = json.loads(Path(__file__).with_name('caddy-replacement.json').read_text())


def require(source, fingerprint, target):
    """Only the genuine native v1.9.22 authority and reviewed image/comment delta may cross."""
    def file_hash(manifest, path):
        """Select the one authenticated payload hash used by the exact template boundary."""
        return next(item['Sha256'] for item in manifest['Files'] if item['Path'] == path)
    if (source['Status'] != 'stable' or source['Version'] != POLICY['sourceVersion'] or
            source['SourceRevision'] != POLICY['sourceRevision'] or
            fingerprint != POLICY['sources'].get(source['Platform']) or
            source['Images']['CaddyDigest'] != POLICY['sourceCaddy'] or
            target['Images']['CaddyDigest'] != POLICY['targetCaddy'] or
            file_hash(source, 'compose.yaml') != POLICY['sourceCompose'] or
            file_hash(target, 'compose.yaml') != POLICY['targetCompose']):
        raise version.ValidationError('unsupported Caddy replacement release/template authority')
    for path, digest in POLICY['unchanged'].items():
        if file_hash(source, path) != digest or file_hash(target, path) != digest:
            raise version.ValidationError('Caddy replacement changes unrelated template authority')
    if any(2 not in target['Operator'][key] for key in ('UpdateReceiptSchemas', 'RestoreReceiptSchemas')):
        raise version.ValidationError('target lacks replacement recovery protocols')


def source_bundle(tag, platform, directory):
    """Hash public bytes and bounded regular payloads without executing a historical operator."""
    import public_bundle
    name = public_bundle.asset_name(tag, platform)
    asset = public_bundle.asset(public_bundle.metadata(tag), tag, name, platform)
    subprocess.run(['gh', 'release', 'download', tag, '--repo', public_bundle.REPOSITORY,
                    '--pattern', name, '--dir', str(directory)], check=True)
    archive = directory / name
    with archive.open('rb') as stream:
        archive_digest = hashlib.file_digest(stream, 'sha256').hexdigest()
    if archive.stat().st_size != asset['size'] or 'sha256:' + archive_digest != asset['digest']:
        raise version.ValidationError('predecessor archive differs from public authority')
    return inspect_source(tag, platform, archive)


def inspect_source(tag, platform, archive):
    """Fingerprint a digest-verified native archive without running historical code."""
    with tarfile.open(archive, 'r:gz') as tar:
        members = []
        for member in tar:
            members.append(member)
            if len(members) > 16 or not member.isfile() or member.size > 256 * 1024 * 1024:
                raise version.ValidationError('invalid predecessor payload inventory')
        by_name = {item.name: item for item in members}
        if len(by_name) != len(members) or 'release.json' not in by_name or by_name['release.json'].size > 1024 * 1024:
            raise version.ValidationError('ambiguous predecessor inventory')
        raw = tar.extractfile('release.json').read()
        manifest = json.loads(raw)
        import bundle
        expected = set(bundle.PAYLOADS) | (set(bundle.CAPTURE_PAYLOADS) if manifest.get('LegacyCapture') else set())
        if (manifest.get('Schema') != 1 or manifest.get('BundleContract') != 1 or manifest.get('ConfigurationSchema') != 1 or
                manifest.get('Version') != tag[1:] or manifest.get('Repository') != image.SOURCE or
                {item['Path'] for item in manifest['Files']} != expected or len(manifest['Files']) != len(expected)):
            raise version.ValidationError('unsupported predecessor release contract')
        if (manifest['Platform'] != platform or manifest['Status'] != 'stable' or manifest['Tag'] != tag or
                set(by_name) != {'release.json', *(item['Path'] for item in manifest['Files'])}):
            raise version.ValidationError('predecessor manifest identity differs')
        fingerprint = hashlib.sha256(b'wayfarer-release:1:1\n' + hashlib.sha256(raw).digest())
        for item in sorted(manifest['Files'], key=lambda item: item['Path']):
            member = by_name[item['Path']]
            digest = hashlib.file_digest(tar.extractfile(member), 'sha256').digest()
            if digest.hex() != item['Sha256'] or member.mode != item['Mode'] or item['Mode'] != bundle.mode(item['Path']) or item['Type'] != 'file':
                raise version.ValidationError('predecessor payload differs')
            fingerprint.update(item['Path'].encode() + b'\n' + digest)
    return manifest, fingerprint.hexdigest(), archive


def scope_hash(revision='HEAD'):
    """Retain the behavioral scope independently of exact version and source identity."""
    import qualification_scope
    inputs = qualification_scope.scope(revision)
    return hashlib.sha256((inputs['payload'] + inputs['producer']).encode()).hexdigest()


def transition(source, fingerprint, target):
    """Mirror UpdateOptions selection only after enforcing the shared release boundary."""
    import public_bundle
    public_bundle.boundary(source, fingerprint, target)
    if source['Images']['CaddyDigest'] != target['Images']['CaddyDigest']:
        return 'replacement', 2
    if version.parse_semver(source['Version']) < (1, 9, 24) <= version.parse_semver(target['Version']):
        return 'planning', 3
    basis = '20261129120000_SegmentProviderDurationBasis'
    if basis in target['Application']['Migrations'] and basis not in source['Application']['Migrations']:
        return 'segment', 3
    return 'ordinary', 1


def require_qualification(directory, expected_scope, source_revision, prior=None, number=None):
    """Both native receipts must come from the same successful source workflow and exact compatibility inputs."""
    import native_evidence
    receipts = [json.loads(path.read_text(), object_pairs_hook=native_evidence.unique) for path in directory.rglob('caddy-replacement-*.json')]
    if len(receipts) != 2 or {item.get('platform') for item in receipts} != set(image.PLATFORMS):
        raise version.ValidationError('Caddy replacement needs native AMD64 and ARM64 qualification receipts')
    for receipt in receipts:
        owner = receipt.get('targetOwner')
        if not isinstance(owner, dict) or set(owner) != {'Name', 'Fingerprint', 'OperatorVersion', 'OperatorSha256'} or any(not re.fullmatch(r'[a-f0-9]{64}', owner.get(key, '')) for key in ('Fingerprint', 'OperatorSha256')):
            raise version.ValidationError('unqualified Caddy replacement receipt authority')
        if (receipt.get('result') != 'passed' or receipt.get('sourceRevision') != source_revision or
                receipt.get('scopeSha256') != expected_scope or
                receipt.get('sourceFingerprint') != POLICY['sources'][receipt['platform']] or
                receipt.get('sourceCaddy') != POLICY['sourceCaddy'] or receipt.get('targetCaddy') != POLICY['targetCaddy'] or
                receipt.get('recoveredOwner') != receipt.get('targetOwner') or not receipt.get('targetOwner') or
                receipt.get('tlsStateReadable') != ['2.11.4', '2.11.7']):
            raise version.ValidationError('unqualified Caddy replacement receipt authority')

        if not prior or not number:
            raise version.ValidationError('missing prepared qualification authority')
        native_evidence.managed(receipt, receipt['platform'], source_revision, number, prior)


def qualification():
    """Reuse only successful hosted receipts matching the current complete compatibility scope."""
    runs = json.loads(image.run('gh', 'run', 'list', '--repo', 'stef-k/Wayfarer', '--workflow', 'tests.yml',
                                '--status', 'success', '--limit', '30', '--json', 'databaseId,headSha'))
    expected = scope_hash()
    for run in runs:
        with tempfile.TemporaryDirectory(prefix='wayfarer-caddy-evidence-') as temporary:
            directory = Path(temporary)
            result = subprocess.run(['gh', 'run', 'download', str(run['databaseId']), '--repo', 'stef-k/Wayfarer',
                                     '--pattern', 'caddy-replacement-*', '--dir', temporary], capture_output=True)
            if result.returncode:
                continue
            try:
                require_qualification(directory, expected, run['headSha'])
                return
            except version.ValidationError:
                continue
    raise version.ValidationError('no successful hosted Caddy replacement qualification matches current inputs; publication refused')


def preflight(release):
    """Resolve compatibility before any create-only native-image or index write, with no publication side effects."""
    import bundle
    import public_bundle
    if 'predecessor' in release and os.environ.get('GITHUB_ACTIONS') == 'true':
        # Only the official workflow wires trusted preparation output into later jobs.
        # Standalone invocations repeat the observations instead of trusting a supplied record.
        decision = image.prepared(release['tag'], release['sourceRevision'])
        if any(release.get(key) != value for key, value in decision.items()):
            raise version.ValidationError('predecessor differs from trusted workflow preparation')
        public_bundle.recheck(release['tag'], release['predecessor'], release)
        return release['predecessor']
    prior, manifests = public_bundle.resolve(release['tag'], release if 'releaseId' in release else None)
    if prior is None:
        return
    database = bundle.accepted_database()
    migrations = sorted(path.stem for path in (version.REPO_ROOT / 'Migrations').glob('*.cs')
                        if not path.name.endswith('.Designer.cs') and path.name[0].isdigit())
    replacement = False
    for platform in image.PLATFORMS:
        source = manifests[platform]
        fingerprint = prior['fingerprints'][platform]
        target = dict(BundleContract=1, ConfigurationSchema=1, Platform=platform, Version=release['version'],
                      Images=dict(DatabaseDigest=next(item['platformDigest'] for item in database['platforms'] if item['platform'] == platform),
                                  CaddyDigest=bundle.CADDY),
                      Files=[dict(Path=path, Sha256=bundle.digest(version.REPO_ROOT / 'deploy/compose' / path))
                             for path in ('compose.yaml', *POLICY['unchanged'])],
                      Application=dict(Migrations=migrations), Operator=dict(UpdateReceiptSchemas=[1, 2], RestoreReceiptSchemas=[1, 2]))
        kind, _ = transition(source, fingerprint, target)
        replacement |= kind == 'replacement'
    if replacement:
        qualification()
    return prior
