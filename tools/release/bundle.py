"""Assemble a deterministic candidate or explicit stable bundle using the existing release authority."""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile

sys.dont_write_bytecode = True
import image
import version
import public_bundle

# This mirrors the fixed C# inventory; the shipped validator is the final authority.
PAYLOADS = ('compose.yaml', 'external.yaml', 'caddy/Caddyfile', 'db/20-wayfarer.sh',
            'config/deployment.env.example', 'compose.sh', 'INSTALL.md', 'wayfarerctl',
            'wayfarer-recovery', 'WayfarerRecoverySource.dll')
CAPTURE_PAYLOADS = ('capture/wayfarer-recovery', 'capture/WayfarerRecoverySource.dll')
CADDY = 'sha256:eb4d35b7452d1ab6171fbdbe8d9275b2301dad6dad92115d91e19fb9b24d510f'


def mode(name: str) -> int:
    """Fixed executable roles, independent of checkout umask."""
    if Path(name).name in ('wayfarerctl', 'wayfarer-recovery'):
        return 0o555
    if Path(name).name == 'WayfarerRecoverySource.dll':
        return 0o444
    return 0o755 if name in ('compose.sh', 'db/20-wayfarer.sh') else 0o644


def digest(path: Path) -> str:
    """Hash actual retained file bytes without loading executable payloads into memory."""
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def probe(ref: str, entry: str, *args: str, mount: Path | None = None) -> str:
    """No network, daemon socket, installation mounts or writable root in payload probes."""
    command = ['docker', 'run', '--rm', '--pull=never', '--platform=' + image.PLATFORM, '--network=none',
               '--user=1654:1654', '--read-only', '--cap-drop=ALL', '--security-opt=no-new-privileges',
               '--memory=512m', '--pids-limit=64', '--tmpfs=/tmp:uid=1654,gid=1654,mode=0700,size=67108864']
    if mount:
        command += ['--volume', f'{mount}:/payload.dll:ro' if mount.suffix == '.dll' else f'{mount}:/payload:ro']
    if ref.startswith('ghcr.io/stef-k/wayfarer-db@'):
        command += ['--tmpfs=/var/lib/postgresql:ro,mode=000,size=65536']
    return image.run(*command, '--entrypoint=' + entry, ref, *args)


def runtime_inputs(ref: str) -> str:
    """Compare actual runtime packages and resolved .NET dependencies across separate native builds."""
    packages = probe(ref, 'dpkg-query', '-W')
    dependencies = probe(ref, 'cat', '/app/Wayfarer.deps.json')
    return hashlib.sha256((packages + '\n' + dependencies).encode()).hexdigest()


def payload_inputs() -> str:
    """Bind the host SDK and resolved NuGet library identities without checkout paths."""
    inputs = [image.run('dotnet', '--version')]
    for project in ('WayfarerCtl', 'WayfarerRecovery', 'WayfarerRecoverySource'):
        assets = version.REPO_ROOT / 'tools' / project / 'obj/project.assets.json'
        libraries = json.loads(assets.read_text())['libraries']
        inputs.append({name: row.get('sha512') for name, row in libraries.items()})
    return hashlib.sha256(json.dumps(inputs, sort_keys=True).encode()).hexdigest()


def archive(bundle: Path, output: Path) -> Path:
    """Reproducible USTAR/gzip bytes; checksum lives beside the archive, never inside it."""
    manifest = json.loads((bundle / 'release.json').read_text())
    name = f"wayfarer-candidate-v{manifest['Version']}-{manifest['SourceRevision']}-{manifest['Platform'].replace('/', '-')}.tar.gz"
    if manifest.get("Status") == "stable":
        name = public_bundle.asset_name(manifest["Tag"])
    target = output / name
    with target.open('xb') as raw, gzip.GzipFile(filename='', mode='wb', fileobj=raw, mtime=0) as compressed:
        with tarfile.open(fileobj=compressed, mode='w', format=tarfile.USTAR_FORMAT) as tar:
            for name in sorted([entry['Path'] for entry in manifest['Files']] + ['release.json']):
                info = tarfile.TarInfo(name)
                info.size = (bundle / name).stat().st_size
                info.mode = mode(name)
                with (bundle / name).open('rb') as source:
                    tar.addfile(info, source)
    with (output / (target.name + '.sha256' if manifest.get('Status') == 'stable' else 'SHA256SUMS')).open('x') as sums:
        sums.write(f'{digest(target)}  {target.name}\n')
    if manifest.get('Status') == 'stable':
        bootstrap_archive(bundle, output)
    return target


def bootstrap_archive(bundle: Path, output: Path) -> Path:
    """Package the exact canonical operator bytes once, with the ordinary executable name and fixed mode."""
    target = output / ('wayfarerctl-' + json.loads((bundle / 'release.json').read_text())['Platform'].replace('/', '-') + '.tar.gz')
    operator = bundle / 'wayfarerctl'
    with target.open('xb') as raw, gzip.GzipFile(filename='', mode='wb', fileobj=raw, mtime=0) as compressed:
        with tarfile.open(fileobj=compressed, mode='w', format=tarfile.USTAR_FORMAT) as tar:
            info = tarfile.TarInfo('wayfarerctl')
            info.size = operator.stat().st_size
            info.mode = mode('wayfarerctl')
            with operator.open('rb') as source:
                tar.addfile(info, source)
    with (output / (target.name + '.sha256')).open('x') as sums:
        sums.write(f'{digest(target)}  {target.name}\n')
    return target


def stable_image(release: dict, digest: str, db_digest: str) -> str:
    """Bind the stable tag's registry descriptor, immutable manifest and tested config to the exact published digest."""
    ref = f"{image.IMAGE}:{release['tag']}"
    descriptor = image.run('docker', 'buildx', 'imagetools', 'inspect', ref)
    if re.findall(r'^Digest:\s+(sha256:[a-f0-9]{64})$', descriptor, re.MULTILINE) != [digest]:
        raise version.ValidationError('published stable application tag does not match the exact supplied digest')
    selected = image.selected_digest(f'{image.IMAGE}@{digest}')
    for reference in (f'{image.IMAGE}@{selected}', 'ghcr.io/stef-k/wayfarer-db@' + db_digest, 'caddy@' + CADDY):
        image.run('docker', 'pull', '--platform', image.PLATFORM, reference)
    return selected


def accepted_database() -> dict:
    """Read promoted DB publication evidence independently of the current candidate recipe."""
    try:
        evidence = json.loads(Path(__file__).with_name('database-release.json').read_text())
        if evidence['image'] != 'ghcr.io/stef-k/wayfarer-db' or evidence['source'] != image.SOURCE:
            raise version.ValidationError('accepted DB repository/source mismatch')
        if (not re.fullmatch(r'[a-f0-9]{40}', evidence['sourceRevision'])
                or evidence['tag'] != evidence['version'] + '-' + evidence['sourceRevision']
                or not image.DIGEST.fullmatch(evidence['manifestDigest'])
                or evidence['qualification'] != 'two qualified native manifests bound to immutable index'):
            raise version.ValidationError('invalid accepted DB publication identity/qualification')
        family = re.fullmatch(r'pg([0-9]+\.[0-9]+)-postgis([0-9]+\.[0-9]+\.[0-9]+)-([a-z][a-z0-9]*)', evidence['version'])
        if not family:
            raise version.ValidationError('invalid accepted DB package family')
        postgres, postgis, suite = family.groups()
        package = 'postgresql-' + postgres.split('.')[0]
        packages = evidence['packages']
        if (set(packages) != {package, package + '-postgis-3', package + '-postgis-3-scripts'}
                or not re.fullmatch(re.escape(postgres) + r'-[0-9][a-z0-9.+~]*', packages[package])
                or not re.fullmatch(re.escape(postgis) + r'\+dfsg-[0-9][a-z0-9.+~]*', packages[package + '-postgis-3'])
                or packages[package + '-postgis-3-scripts'] != packages[package + '-postgis-3']):
            raise version.ValidationError('inconsistent accepted DB version/packages')
        facts = evidence['platforms']
        if (not isinstance(facts, list) or len(facts) != 2
                or {fact['platform'] for fact in facts} != set(image.PLATFORMS)):
            raise version.ValidationError('accepted DB requires exactly one evidence entry per supported platform')
        for fact in facts:
            if any(fact[key] != evidence[key] for key in ('image', 'source', 'sourceRevision', 'version', 'tag', 'packages')):
                raise version.ValidationError('accepted DB platform contradicts common evidence')
            if (not image.DIGEST.fullmatch(fact['manifestDigest'])
                    or fact['manifestDigest'] != fact['platformDigest']
                    or not image.DIGEST.fullmatch(fact['configDigest'])
                    or not re.fullmatch(re.escape(f'postgres:{postgres}-{suite}@') + r'sha256:[a-f0-9]{64}', fact['baseImage'])
                    or fact['qualification'] != 'anonymous pull and full Compose qualification passed'
                    or not re.fullmatch(re.escape(image.SOURCE) + r'/actions/runs/[1-9][0-9]*', fact['workflowRun'])
                    or not re.fullmatch(r'[1-9][0-9]*', fact['workflowAttempt'])):
                raise version.ValidationError('invalid accepted native DB digest/base/qualification')
        if (len({fact['manifestDigest'] for fact in facts}) != 2
                or any(fact['manifestDigest'] == evidence['manifestDigest'] for fact in facts)
                or facts[0]['baseImage'] != facts[1]['baseImage']):
            raise version.ValidationError('accepted DB requires distinct native manifests and one pinned base')
        return evidence
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise version.ValidationError(f'invalid accepted DB evidence: {error}') from error


def stable_database_digest() -> str:
    """Bind the promoted immutable index and both native configs before selecting this platform."""
    evidence = accepted_database()
    reference = evidence['image'] + '@' + evidence['manifestDigest']
    try:
        manifest = json.loads(image.run('docker', 'manifest', 'inspect', reference))
        if not isinstance(manifest.get('manifests'), list) or len(manifest['manifests']) != 2:
            raise version.ValidationError('accepted DB index must contain exactly two native manifests')
        for fact in evidence['platforms']:
            if image.selected_digest(reference, fact['platform']) != fact['manifestDigest']:
                raise version.ValidationError('accepted DB index contradicts recorded native manifest')
            image.manifest_matches(evidence['image'] + '@' + fact['manifestDigest'], fact['manifestDigest'], fact['configDigest'])
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise version.ValidationError(f'invalid accepted DB registry evidence: {error}') from error
    return next(fact['manifestDigest'] for fact in evidence['platforms'] if fact['platform'] == image.PLATFORM)


# Native manifest profile shared with read-only candidate inspection.
DATABASE_PROFILE = {'PostgreSqlMajor': 18, 'Postgis': '3.6.4',
                   'Citext': '1.8', 'Encoding': 'UTF8', 'Collation': 'C.UTF-8', 'CharacterType': 'C.UTF-8', 'LocaleProvider': 'c'}


def release_manifest(release: dict, app_digest: str, application: dict, operator: dict,
                     bundle: Path, payloads: tuple, stable: bool, evidence: dict | None,
                     platform_digest: str | None = None, *, db_digest: str) -> dict:
    """One v1 manifest constructor for candidate and exact-source stable authoring, with no installed facts."""
    return {'Schema': 1, 'BundleContract': 1, 'ConfigurationSchema': 1, 'Status': 'stable' if stable else 'candidate',
        'Version': release['version'], 'Tag': release['tag'] if stable else None, 'Repository': image.SOURCE,
        'SourceRevision': release['sourceRevision'], 'Platform': image.PLATFORM,
        'Images': {'ApplicationRepository': image.IMAGE, 'ApplicationDigest': app_digest, 'PlatformDigest': platform_digest or app_digest, 'OciVersion': release['version'],
                   'DatabaseDigest': db_digest, 'CaddyDigest': CADDY, **DATABASE_PROFILE},
        'Application': application, 'Operator': operator, 'Sources': [],
        'LegacyCapture': {'WorkerVersion': evidence['WorkerVersion'], 'ReleaseStatus': evidence['ReleaseStatus']} if evidence else None,
        'Files': [{'Path': name, 'Sha256': digest(bundle / name), 'Type': 'file', 'Mode': mode(name)} for name in sorted(payloads)]}

def build_payloads(bundle, payloads, capture_directory):
    """Build the native operator and recovery payloads and stage their fixed inventory."""
    with tempfile.TemporaryDirectory(prefix='wayfarer-bundle-publish-') as temporary:
        temp = Path(temporary)
        for project, destination in [('WayfarerCtl', 'operator'), ('WayfarerRecovery', 'worker')]:
            subprocess.run(['dotnet', 'publish', f'tools/{project}', '-c', 'Release', '-r', image.RID,
                            '--self-contained', 'true', '-o', str(temp / destination)], check=True)
        subprocess.run(['dotnet', 'build', 'tools/WayfarerRecoverySource', '-c', 'Release'], check=True)
        for name in PAYLOADS[:6]:
            target = bundle / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(version.REPO_ROOT / 'deploy/compose' / name, target)
        shutil.copyfile(version.REPO_ROOT / 'tools/release/INSTALL.md', bundle / 'INSTALL.md')
        shutil.copyfile(temp / 'operator/wayfarerctl', bundle / 'wayfarerctl')
        shutil.copyfile(temp / 'worker/wayfarer-recovery', bundle / 'wayfarer-recovery')
        shutil.copyfile(version.REPO_ROOT / 'tools/WayfarerRecoverySource/bin/Release/net10.0/WayfarerRecoverySource.dll',
                        bundle / 'WayfarerRecoverySource.dll')
    if capture_directory:
        (bundle / 'capture').mkdir()
        for name in CAPTURE_PAYLOADS:
            shutil.copyfile(capture_directory / Path(name).name, bundle / name)
    for name in payloads:
        (bundle / name).chmod(mode(name))


def assemble(output: Path, app_digest: str, capture_directory: Path | None = None,
             capture_evidence: Path | None = None, *, stable: bool = False,
             tag: str | None = None, source: str | None = None, db_digest: str | None = None,
             preparation: dict | None = None) -> Path:
    """Reuse version/image authorities and publish only three bounded lifecycle payloads."""
    if stable and db_digest is not None:
        raise version.ValidationError('--db-digest is an unsupported override in stable mode')
    if not stable and (db_digest is None or not image.DIGEST.fullmatch(db_digest)):
        raise version.ValidationError('candidate assembly requires an explicit native DB manifest digest')
    if not image.DIGEST.fullmatch(app_digest):
        raise version.ValidationError('an actual immutable local application digest is required')
    if image.run('git', 'status', '--porcelain', '--untracked-files=normal'):
        raise version.ValidationError('assembly requires a clean committed source tree')
    if stable and (not tag or not source or capture_directory or capture_evidence):
        raise version.ValidationError('stable authoring requires exact tag/source and no historical capture')
    if not stable and (tag or source):
        raise version.ValidationError('tag/source require explicit --stable')
    release = image.identity(tag if stable else None, source if stable else None)
    platform_digest = app_digest
    if stable:
        if preparation is None:
            raise version.ValidationError('stable assembly requires application preparation')
        release.update(preparation)
        predecessor = release['predecessor']
        public_bundle.admit(release, vacant=True)
        db_digest = stable_database_digest()
        platform_digest = stable_image(release, app_digest, db_digest)
    evidence = None
    if capture_directory or capture_evidence:
        if not (capture_directory and capture_evidence) or capture_evidence.stat().st_size > 131072:
            raise version.ValidationError('historical capture requires a pair directory and bounded independent source evidence')
        evidence = json.loads(capture_evidence.read_text())
        if not re.fullmatch('[a-f0-9]{40}', evidence['SourceRevision']):
            raise version.ValidationError('invalid historical application source')
        release['sourceRevision'] = evidence['SourceRevision']
    payloads = (*PAYLOADS, *CAPTURE_PAYLOADS) if evidence else PAYLOADS
    ref = f'{image.IMAGE}@{platform_digest}'
    actual = image.inspect_image(release, ref)
    if ref not in actual.get('RepoDigests', []):
        raise version.ValidationError('digest is not present in local repository identity')
    if stable:
        image.manifest_matches(ref, platform_digest, image.config_digest(actual))
    else:
        # Candidates qualify the current recipe; stable DB bytes were independently published/qualified.
        import db_image
        database = json.loads(image.run('docker', 'image', 'inspect', 'ghcr.io/stef-k/wayfarer-db@' + db_digest))[0]
        db_source = database['Config']['Labels']['org.opencontainers.image.revision']
        if not re.fullmatch('[a-f0-9]{40}', db_source):
            raise version.ValidationError('invalid DB source identity')
        db_image.inspect_payload({'sourceRevision': db_source, 'version': db_image.DB_VERSION},
                                 'ghcr.io/stef-k/wayfarer-db@' + db_digest)
    output.mkdir(parents=True, exist_ok=False)
    bundle = output / (tag if stable else f"candidate-v{release['version']}-{release['sourceRevision']}")
    bundle.mkdir(mode=0o755)
    build_payloads(bundle, payloads, capture_directory)
    application = json.loads(probe(ref, 'dotnet', 'exec', '--runtimeconfig', '/app/Wayfarer.runtimeconfig.json',
        '--depsfile', '/app/Wayfarer.deps.json', '/payload.dll', 'release-contract', mount=bundle / 'WayfarerRecoverySource.dll'))
    worker = json.loads(probe('ghcr.io/stef-k/wayfarer-db@' + db_digest, '/payload', 'runtime-check', mount=bundle / 'wayfarer-recovery'))
    application['WorkerVersion'] = worker['Version']
    operator = json.loads(probe('ghcr.io/stef-k/wayfarer-db@' + db_digest, '/payload', 'release', 'protocol', mount=bundle / 'wayfarerctl'))
    manifest = release_manifest(release, app_digest, application, operator, bundle, payloads, stable, evidence, platform_digest, db_digest=db_digest)
    if stable and predecessor:
        expected = release['qualificationEvidence']['native'][image.PLATFORM]
        if (payload_inputs() != expected['payloadInputs'] or operator != expected['protocol']
                or application != expected['application']):
            raise version.ValidationError('resolved payload inputs or compiled identity changed; requalify')
        manifest['Sources'] = [public_bundle.native_boundary(predecessor, manifest, bundle / 'wayfarerctl')]
    (bundle / 'release.json').write_text(json.dumps(manifest, sort_keys=True, separators=(',', ':')) + '\n')
    (bundle / 'release.json').chmod(0o644)
    # Offline inspection uses the same shipped C# validator as import/dispatch.
    inspected = json.loads(image.run(str(bundle / 'wayfarerctl'), 'release', 'inspect', str(bundle)))
    if evidence:
        subprocess.run([str(bundle / 'wayfarerctl'), 'release', 'corroborate', str(bundle), str(capture_evidence)], check=True)
    if not stable and not evidence:
        image.write_evidence(output / 'build-inputs.json', dict(runtimeInputs=runtime_inputs(ref),
                                                               payloadInputs=payload_inputs()))
    archive(bundle, output)
    if stable:
        retain_pending(output, manifest, inspected, preparation)
    return bundle


def retain_pending(directory, manifest, inspected, preparation):
    """Preserve measured intent before the assembly runner relinquishes the bytes."""
    tag = manifest['Tag']
    names = public_bundle.asset_names(tag)
    assets = {name: 'sha256:' + digest(directory / name) for name in names}
    publication = dict(**preparation, tag=tag, source=manifest['SourceRevision'],
                       bundleFingerprint=inspected['Fingerprint'], asset=names[0], assetDigest=assets[names[0]],
                       imageDigest=manifest['Images']['ApplicationDigest'], platform=image.PLATFORM,
                       operatorSha256=digest(directory / tag / 'wayfarerctl'), assets=assets,
                       sources=manifest['Sources'], status='intended; upload pending')
    image.write_evidence(directory / 'publication.json', publication)


def upload(directory, release, app_digest):
    """Only the asset writer may complete a retained assembly, without executing transferred files."""
    if not image.publication_attempt('upload'):
        raise version.ValidationError('publication requires the official release workflow')
    path = directory / 'publication.json'
    pending = json.loads(path.read_text())
    tag, source = release['tag'], release['sourceRevision']
    expected = dict(image.prepared(tag, source), tag=tag, source=source, imageDigest=app_digest,
                    platform=image.PLATFORM, status='intended; upload pending')
    if any(pending.get(key) != value for key, value in expected.items()) or 'uploadedAssets' in pending:
        raise version.ValidationError('different or incomplete pending assembly; stop and reconcile')
    version.stable_source(tag, source)
    uploaded = public_bundle.publish(directory, release, pending['assets'])
    image.write_evidence(path, dict(pending, uploadedAssets=uploaded, status='uploaded; public acceptance pending'))


def main() -> int:
    """Explicit stable mode shares exact-source identity and preserves candidate/offline authoring."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--app-digest', required=True)
    parser.add_argument('--db-digest', help='Required exact locally built native DB manifest in candidate mode; unsupported in stable mode')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--capture-directory', type=Path, help='Explicit historical worker/inspection pair to retain unchanged')
    parser.add_argument('--capture-evidence', type=Path, help='Independent configured SourceIdentity; never an archive manifest')
    parser.add_argument('--stable', action='store_true', help='Exact published stable release authoring')
    parser.add_argument('--tag')
    parser.add_argument('--source')
    parser.add_argument('--index', type=Path, help='Retained image-index.json for stable authoring')
    parser.add_argument('--publish', action='store_true', help='Create-only assets on the exact existing stable Release')
    args = parser.parse_args()
    try:
        if args.stable and (not args.tag or not args.source):
            raise version.ValidationError('stable authoring requires exact tag/source')
        if args.publish and not args.stable:
            raise version.ValidationError('publication requires explicit stable mode')
        preparation = None
        if args.stable and args.db_digest is not None:
            raise version.ValidationError('--db-digest is an unsupported override in stable mode')
        if args.stable:
            preparation = image.prepared(args.tag, args.source)
            release = dict(image=image.IMAGE, tag=args.tag, version=args.tag[1:], sourceRevision=args.source,
                           **preparation)
            image.require_stage(args.index, release, args.app_digest, native=False)
            if args.publish:
                upload(args.output.resolve(), release, args.app_digest)
                return 0
        result = assemble(args.output.resolve(), args.app_digest, args.capture_directory, args.capture_evidence,
                          stable=args.stable, tag=args.tag, source=args.source, db_digest=args.db_digest,
                          preparation=preparation)
        print(result)
        return 0
    except (version.ValidationError, OSError, subprocess.CalledProcessError, ValueError, KeyError, TypeError) as error:
        print(f'Bundle assembly failed: {error}', file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
