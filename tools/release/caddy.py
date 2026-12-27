"""Exact proxy bridge and read-only pre-publication compatibility qualification."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tarfile

import image
import version

REPLACEMENT = '20261227092853_TripReplacement'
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


def selection(source, fingerprint, target):
    """Mirror UpdateOptions selection only after enforcing the shared release boundary."""
    import public_bundle
    public_bundle.boundary(source, fingerprint, target)
    basis = '20261129120000_SegmentProviderDurationBasis'
    for release in (source, target):
        if version.parse_semver(release['Version']) >= (1, 9, 24):
            if not {basis, REPLACEMENT}.issubset(release['Application']['Migrations']):
                raise version.ValidationError('Trip replacement migration capability missing')
    if source['Images']['CaddyDigest'] != target['Images']['CaddyDigest']:
        return 'replacement', 2
    if version.parse_semver(source['Version']) < (1, 9, 24) <= version.parse_semver(target['Version']):
        return 'planning', 3
    if basis in target['Application']['Migrations'] and basis not in source['Application']['Migrations']:
        return 'segment', 3
    return 'ordinary', 1


def transition(source, fingerprint, target):
    """Check selected ownership whenever measured operator declarations are available."""
    kind, protocol = selection(source, fingerprint, target)
    if version.parse_semver(source['Version']) >= version.parse_semver(target['Version']):
        raise version.ValidationError('transition must advance the release')
    # Preliminary compatibility has no compiled target. Never invent its minimum.
    if 'MinimumVersion' in target['Operator']:
        owner = source if protocol == 1 else target
        operator = owner['Operator']
        if (operator['Version'] != owner['Version'] or
                version.parse_semver(operator['Version']) < version.parse_semver(target['Operator']['MinimumVersion'])):
            raise version.ValidationError('selected operator below target minimum')
        required = {1, protocol}
        if version.parse_semver(target['Version']) >= (1, 9, 24):
            required.add(3)
        for key in ('UpdateReceiptSchemas', 'RestoreReceiptSchemas'):
            if not required.issubset(operator[key]) or not required.issubset(target['Operator'][key]):
                raise version.ValidationError('selected operator lacks ' + key)
    return kind, protocol


def qualification(release, prior, kind):
    """Bind the complete decision at preparation and check the same references thereafter."""
    import qualification as evidence
    expected = evidence.context(release['sourceRevision'], release['tag'], prior, kind)
    bound = release.get('qualificationEvidence')
    if 'predecessor' in release and not bound:
        raise version.ValidationError('missing bound qualification')
    release['qualificationEvidence'] = evidence.require(expected, bound)


def preflight(release):
    """Resolve compatibility before any create-only native-image or index write, with no publication side effects."""
    import public_bundle
    if 'predecessor' in release and os.environ.get('GITHUB_ACTIONS') == 'true':
        # Only the official workflow wires trusted preparation output into later jobs.
        # Standalone invocations repeat the observations instead of trusting a supplied record.
        decision = image.prepared(release['tag'], release['sourceRevision'])
        if any(release.get(key) != value for key, value in decision.items()):
            raise version.ValidationError('predecessor differs from trusted workflow preparation')
        public_bundle.recheck(release['tag'], release['predecessor'], release)
        import qualification as evidence
        evidence.revalidate(release)
        return release['predecessor']
    prior, manifests = public_bundle.resolve(release['tag'], release if 'releaseId' in release else None)
    if prior is None:
        return
    qualification(release, prior, requirements(release['version'], prior, manifests))
    return prior


def requirements(number, prior, manifests):
    """Resolve preliminary compatibility for inspection without admitting publication."""
    import bundle
    database = bundle.accepted_database()
    migrations = sorted(path.stem for path in (version.REPO_ROOT / 'Migrations').glob('*.cs')
                        if not path.name.endswith('.Designer.cs') and path.name[0].isdigit())
    transitions = set()
    for platform in image.PLATFORMS:
        source = manifests[platform]
        fingerprint = prior['fingerprints'][platform]
        target = dict(BundleContract=1, ConfigurationSchema=1, Platform=platform, Version=number,
                      Images=dict(DatabaseDigest=next(item['platformDigest'] for item in database['platforms'] if item['platform'] == platform),
                                  CaddyDigest=bundle.CADDY),
                      Files=[dict(Path=path, Sha256=bundle.digest(version.REPO_ROOT / 'deploy/compose' / path))
                             for path in ('compose.yaml', *POLICY['unchanged'])],
                      Application=dict(Migrations=migrations), Operator=dict(UpdateReceiptSchemas=[1, 2], RestoreReceiptSchemas=[1, 2]))
        kind, _ = transition(source, fingerprint, target)
        transitions.add(kind)
    if len(transitions) != 1:
        raise version.ValidationError('native transition disagreement')
    return transitions.pop()
