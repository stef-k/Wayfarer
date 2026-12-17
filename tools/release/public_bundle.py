"""Public stable asset provenance, immediate prior-source binding and create-only publication."""
from __future__ import annotations

import hashlib
import json
import tarfile
import tempfile
from pathlib import Path
import re
import subprocess

import image
import caddy
import version

REPOSITORY = 'stef-k/Wayfarer'
LIMIT = 512 * 1024 * 1024
METADATA_LIMIT = 1024 * 1024
# Application support floor, independent of operator protocols and historical recovery schemas.
MINIMUM_COMPOSE_VERSION = (1, 9, 21)


def asset_name(tag: str, platform=None) -> str:
    """One versioned native platform identity, with no mutable aliases."""
    version.parse_semver(tag.removeprefix('v'))
    if not tag.startswith('v'):
        raise version.ValidationError('stable tag required')
    return f'wayfarer-{tag}-{(platform or image.PLATFORM).replace("/", "-")}.tar.gz'


def metadata(tag: str) -> dict:
    """Use gh for project metadata; no repository/admin permission or arbitrary URL selection."""
    text = image.run('gh', 'api', f'repos/{REPOSITORY}/releases/tags/{tag}')
    if len(text.encode()) > METADATA_LIMIT:
        raise version.ValidationError('public metadata exceeds bound')
    return json.loads(text)


def asset_names(tag: str, platform=None) -> tuple[str, ...]:
    """The entire platform's create-only publication identity includes both archives and sidecars."""
    deployment = asset_name(tag, platform)
    bootstrap = 'wayfarerctl-' + (platform or image.PLATFORM).replace('/', '-') + '.tar.gz'
    return deployment, deployment + '.sha256', bootstrap, bootstrap + '.sha256'


def _application_assets(release):
    """Check all versioned archives against the tag before selecting any native asset."""
    tag = release['tag_name']
    prefix = f"wayfarer-v{tag.removeprefix('v')}-"
    if not isinstance(release['assets'], list):
        raise version.ValidationError(f'invalid application asset list for {tag}')
    assets = []
    for item in release['assets']:
        name = item['name']
        if name.startswith('wayfarer-v') and not name.startswith(prefix):
            raise version.ValidationError(f'contradictory stable application identity for {tag}')
        if name.startswith(('wayfarer-v', 'wayfarerctl-linux-')):
            assets.append(item)
    return assets


def _stable_assets(release, tag):
    """Validate the public release and all application names before selecting a platform."""
    if (release.get('tag_name') != tag or release.get('name') != tag or
            release.get('draft') is not False or release.get('prerelease') is not False or
            release.get('html_url') != f'{image.SOURCE}/releases/tag/{tag}' or
            not re.fullmatch(r'https://api.github.com/repos/stef-k/Wayfarer/releases/[1-9][0-9]*', release.get('url', ''))):
        raise version.ValidationError('invalid public stable release identity')
    return _application_assets(release)


def target_assets(publication, *, vacant=False):
    """Fetch one exact observation for the established publication."""
    return observe_target(publication, metadata(publication['tag']), vacant=vacant)


def authorization(evidence):
    """The published Release notes commit to every field of the reviewed preflight."""
    data = json.dumps(evidence, sort_keys=True, separators=(',', ':'), allow_nan=False)
    return 'Wayfarer-Preflight: sha256:' + hashlib.sha256(data.encode()).hexdigest()


def observe_target(publication, release, *, vacant=False):
    """Apply one target contract to event, exact and listed metadata, allowing sibling uploads."""
    tag = publication['tag']
    try:
        assets = _stable_assets(release, tag)
        source = publication['sourceRevision']
        expected = publication['releaseId']
        if (type(expected) is not int or type(release['id']) is not int or release['id'] != expected or
                release['url'] != f"https://api.github.com/repos/{REPOSITORY}/releases/{expected}" or
                release['target_commitish'] != source or not re.fullmatch('[a-f0-9]{40}', source)):
            raise version.ValidationError(f'invalid release ID or source (expected {expected}, {source})')
        evidence = publication.get('qualificationEvidence')
        if evidence:
            markers = [line.strip() for line in (release.get('body') or '').splitlines()
                       if line.strip().startswith('Wayfarer-Preflight:')]
            if markers != [authorization(evidence)]:
                raise version.ValidationError('missing or changed publication authorization, repeat preflight and review')
        if vacant:
            names = asset_names(tag)
            for item in assets:
                if item['name'] in names:
                    raise version.ValidationError(f"{item['name']} already occupied; never rebuild/clobber")
        return assets
    except (version.ValidationError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise version.ValidationError(f'{tag} target validation failed: {error}. Stop and reconcile retained evidence.') from error


def _identifies_target(release, publication):
    """A changed tag cannot hide the retained ID or another explicit target identity."""
    tag = publication['tag']
    return (release.get('tag_name') == tag or release.get('name') == tag or
            release.get('id') == publication['releaseId'] or
            release.get('url') == f"https://api.github.com/repos/{REPOSITORY}/releases/{publication['releaseId']}" or
            release.get('html_url') == f'{image.SOURCE}/releases/tag/{tag}')


def asset(release: dict, tag: str, name: str | None = None, platform=None) -> dict:
    """Require the same stable release/asset digest boundary as anonymous operator acquisition."""
    expected = name or asset_name(tag, platform)
    if expected not in asset_names(tag, platform):
        raise version.ValidationError('unsupported public asset identity')
    return _uploaded_asset(_stable_assets(release, tag), tag, expected)


def _uploaded_asset(assets, tag, expected):
    """Check one intended identity within an already validated release."""
    matches = [item for item in assets if item['name'] == expected]
    if len(matches) != 1:
        raise version.ValidationError(f'incomplete {tag}: expected one uploaded {expected}, found {len(matches)}')
    result = matches[0]
    if (result.get('state') != 'uploaded' or type(result.get('size')) is not int or
            not 0 < result['size'] <= LIMIT or not re.fullmatch('sha256:[a-f0-9]{64}', result.get('digest', ''))):
        raise version.ValidationError(f'invalid public asset size/state/digest for {expected}')
    return result


def _candidate(release, target):
    """Check independent application identities before excluding history or ranking candidates."""
    if release.get('draft') is True or release.get('prerelease') is True:
        return None
    tag = release['tag_name']
    core = tag.removeprefix('v')
    name = release.get('name') or ''
    named = re.match(r'v[0-9]', name) or version.SEMVER_CORE_PATTERN.fullmatch(name)
    assets = _application_assets(release)
    if not core.isascii() or not version.SEMVER_CORE_PATTERN.fullmatch(core):
        if re.match(r'v?[0-9]+[.]', tag) or named or assets:
            raise version.ValidationError(f'malformed stable application tag {tag}')
        return None

    number = version.parse_semver(core)
    if max(number) > 999999:
        raise version.ValidationError(f'unsupported stable application version {tag}')
    if named and name.removeprefix('v') != core:
        raise version.ValidationError(f'contradictory stable application identity for {tag}')
    if not tag.startswith('v') and (number >= MINIMUM_COMPOSE_VERSION or assets):
        raise version.ValidationError(f'malformed stable application tag {tag}')
    return number if MINIMUM_COMPOSE_VERSION <= number < target else None


def _highest(target, publication, vacant):
    """Exhaust bounded discovery before choosing a release, independent of runner architecture."""
    seen_target = False
    found = {}
    for page in range(1, 11):
        text = image.run('gh', 'api', f'repos/{REPOSITORY}/releases?per_page=100&page={page}')
        if len(text.encode()) > 8 * METADATA_LIMIT:
            raise version.ValidationError('release discovery exceeds bound')
        releases = json.loads(text)
        if not isinstance(releases, list) or len(releases) > 100:
            raise version.ValidationError('invalid release discovery page')
        for release in releases:
            if publication is not None and _identifies_target(release, publication):
                observe_target(publication, release, vacant=vacant)
                if seen_target:
                    raise version.ValidationError('duplicate publication target; stop and reconcile')
                seen_target = True
                continue
            number = _candidate(release, target)
            if number is not None:
                if number in found:
                    raise version.ValidationError(f"duplicate stable publication {release['tag_name']}")
                found[number] = release
        if len(releases) < 100:
            if publication is not None and not seen_target:
                raise version.ValidationError('missing publication target; stop and reconcile')
            if not found:
                raise version.ValidationError('no supported Compose predecessor at or above v1.9.21')
            return found[max(found)]
    raise version.ValidationError('release discovery bound exhausted')


def _asset_facts(observed, tag, names):
    """Retain unique IDs and byte authority only after the required assets exist."""
    assets = {}
    for name in names:
        item = _uploaded_asset(observed, tag, name)
        if (type(item.get('id')) is not int or item['id'] <= 0 or
                item.get('browser_download_url') != f'{image.SOURCE}/releases/download/{tag}/{name}'):
            raise version.ValidationError(f'invalid public asset identity for {name}')
        assets[name] = {key: item[key] for key in ('id', 'size', 'digest')}
    if len({item['id'] for item in assets.values()}) != len(assets):
        raise version.ValidationError(f'contradictory public asset IDs for {tag}')
    return assets


def _distribution(release, tag):
    """Compare the complete two-platform distribution without mutable counters or timestamps."""
    names = [name for platform in image.PLATFORMS for name in asset_names(tag, platform)]
    assets = _asset_facts(_stable_assets(release, tag), tag, names)
    if release['url'] != f"https://api.github.com/repos/{REPOSITORY}/releases/{release['id']}":
        raise version.ValidationError(f'invalid release ID for {tag}')
    return dict(tag=tag, releaseId=release['id'], sourceRevision=release['target_commitish'], assets=assets)


def previous(tag: str, publication=None, *, vacant=False) -> dict | None:
    """Compare the highest listed release with exact metadata and the peeled remote tag."""
    if not tag.startswith('v') or not tag.isascii():
        raise version.ValidationError('stable tag required')
    target = version.parse_semver(tag[1:])
    if max(target) > 999999:
        raise version.ValidationError(f'unsupported stable application version {tag}')
    if target <= MINIMUM_COMPOSE_VERSION:
        return None
    try:
        listed = _highest(target, publication, vacant)
        prior = listed['tag_name']
        decision = _distribution(listed, prior)
        if decision != _distribution(metadata(prior), prior):
            raise version.ValidationError(f'{prior} changed between discovery and exact lookup')
        version.require_remote_tag(prior, decision['sourceRevision'])
        return decision
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise version.ValidationError(f'malformed predecessor authority for {tag}: {error}') from error


def _bootstrap(path, manifest):
    """Compare the single bootstrap executable with the authenticated deployment payload."""
    operator = next(item for item in manifest['Files'] if item['Path'] == 'wayfarerctl')
    with tarfile.open(path, 'r:gz') as archive:
        entry = archive.next()
        if (not entry or not entry.isfile() or entry.name != 'wayfarerctl' or entry.mode != operator['Mode']
                or not 0 < entry.size <= LIMIT
                or hashlib.file_digest(archive.extractfile(entry), 'sha256').hexdigest() != operator['Sha256']
                or archive.next() is not None):
            raise version.ValidationError(f'bootstrap differs from deployed operator: {path.name}')


def _download(decision, directory):
    """Verify all eight observed assets, including exact checksum file contents."""
    import bundle
    tag = decision['tag']
    patterns = [arg for name in decision['assets'] for arg in ('--pattern', name)]
    image.run('gh', 'release', 'download', tag, '--repo', REPOSITORY, '--dir', str(directory), *patterns)
    for name, fact in decision['assets'].items():
        path = directory / name
        if not path.is_file():
            raise version.ValidationError(f'unavailable predecessor asset {name}')
        if path.stat().st_size != fact['size'] or 'sha256:' + bundle.digest(path) != fact['digest']:
            raise version.ValidationError(f'{tag} predecessor bytes contradict public metadata: {name}')
        if name.endswith('.sha256'):
            archive = name.removesuffix('.sha256')
            expected = decision['assets'][archive]['digest'].removeprefix('sha256:')
            if path.stat().st_size > 512 or path.read_bytes() != f'{expected}  {archive}\n'.encode():
                raise version.ValidationError(f'invalid predecessor checksum {name}')


def resolve(tag, publication=None):
    """Return portable decision evidence and verified manifests for compatibility preflight."""
    decision = previous(tag, publication)
    manifests = {}
    if decision is None:
        return None, manifests
    prior = decision['tag']
    fingerprints = {}
    try:
        with tempfile.TemporaryDirectory(prefix='wayfarer-predecessor-') as temporary:
            directory = Path(temporary)
            _download(decision, directory)
            for platform in image.PLATFORMS:
                deployment, _, bootstrap, _ = asset_names(prior, platform)
                source, fingerprint, _ = caddy.inspect_source(prior, platform, directory / deployment)
                if (source['SourceRevision'] != decision['sourceRevision'] or
                        source['Application']['CompiledVersion'] != prior[1:] or
                        source['Operator']['Version'] != prior[1:] or
                        source['Images']['OciVersion'] != prior[1:]):
                    raise version.ValidationError(f'{prior} {platform} source contradicts release tag')
                _bootstrap(directory / bootstrap, source)
                manifests[platform] = source
                fingerprints[platform] = fingerprint
        left, right = manifests.values()
        if (left['Images']['ApplicationDigest'] != right['Images']['ApplicationDigest'] or
                left['Images']['PlatformDigest'] == right['Images']['PlatformDigest'] or
                left['Application'] != right['Application'] or left['Operator'] != right['Operator']):
            raise version.ValidationError(f'{prior} contradictory native application identities')
    except (tarfile.TarError, EOFError, ValueError, KeyError, TypeError, StopIteration) as error:
        raise version.ValidationError(f'invalid predecessor distribution {prior}: {error}') from error
    return dict(decision, fingerprints=fingerprints), manifests


def recheck(tag, expected, publication=None, *, vacant=False):
    """Reuse observed bytes only under identical public release, tag and asset authority."""
    try:
        actual = previous(tag, publication, vacant=vacant)
    except version.ValidationError as error:
        raise version.ValidationError(f'{tag} recheck failed; reconcile retained evidence: {error}') from error
    if actual is None and expected is None:
        return
    if not isinstance(expected, dict) or actual is None:
        raise version.ValidationError(f'{tag} missing prepared predecessor decision; stop and reconcile')
    fingerprints = expected.get('fingerprints', {})
    changed = [key for key, value in actual.items() if expected.get(key) != value]
    if (changed or not isinstance(fingerprints, dict) or set(fingerprints) != set(image.PLATFORMS) or
            not all(isinstance(value, str) and re.fullmatch('[a-f0-9]{64}', value) for value in fingerprints.values()) or
            len(set(fingerprints.values())) != 2):
        raise version.ValidationError(
            f"{tag} predecessor changed from {expected.get('tag')} to {actual['tag']} "
            f"({', '.join(changed) or 'native fingerprints'}); reconcile retained bytes and occupied identities")


def admit(publication, *, vacant=False):
    """Check exact and listed targets together with the prepared predecessor before a write."""
    observed = target_assets(publication, vacant=vacant)
    recheck(publication['tag'], publication['predecessor'], publication, vacant=vacant)
    import qualification
    qualification.revalidate(publication)
    return observed


def verify_public(directory):
    """Match both completed receipts to live asset identities before checkout-free acquisition."""
    import os
    from receipt_evidence import unique
    release = image.identity(os.environ['RELEASE_TAG'], os.environ['GITHUB_SHA'])
    tag, source = release['tag'], release['sourceRevision']
    decision = image.prepared(tag, source)
    observed = admit(dict(release, **decision))
    for platform in image.PLATFORMS:
        path = directory / ('deployment-publication-evidence-' + platform.split('/')[1]) / 'publication.json'
        receipt = json.loads(path.read_text(), object_pairs_hook=unique)
        facts = _asset_facts(observed, tag, asset_names(tag, platform))
        expected = dict(decision, tag=tag, source=source, platform=platform, uploadedAssets=facts,
                        status='uploaded; public acceptance pending',
                        assets={name: row['digest'] for name, row in facts.items()})
        if any(receipt.get(key) != value for key, value in expected.items()):
            raise version.ValidationError('public deployment differs from completed publication; reconcile')


def acquire_source(tag: str, directory: Path, operator: Path) -> tuple[dict, str]:
    """Validate public source bytes before extraction/execution; only the current trusted operator is run."""
    # The same anonymous product owner validates metadata/digest and safely stages the public source.
    # Never execute the previous bundle's operator: only this freshly built trusted operator is invoked.
    stage = directory / 'stage'
    stage.mkdir(mode=0o700)
    subprocess.run([str(operator), 'release', 'unpack', tag[1:], str(stage)], check=True)
    source = stage / 'bundle'
    inspected = json.loads(subprocess.run([str(operator), 'release', 'inspect', str(source)],
                           check=True, text=True, capture_output=True).stdout)
    manifest = json.loads((source / 'release.json').read_text())
    if manifest['Status'] != 'stable' or manifest['Tag'] != tag or manifest['Version'] != tag[1:]:
        raise version.ValidationError('previous stable bundle identity mismatch')
    return manifest, inspected['Fingerprint']


def native_boundary(predecessor, target, executable):
    """Bind the operator's anonymous acquisition to the exact native preflight observation."""
    with tempfile.TemporaryDirectory(prefix='wayfarer-public-source-') as temporary:
        source, fingerprint = acquire_source(predecessor['tag'], Path(temporary), executable)
    if (source['SourceRevision'] != predecessor['sourceRevision'] or
            fingerprint != predecessor['fingerprints'][image.PLATFORM] or
            source['Images']['PlatformDigest'] == target['Images']['PlatformDigest']):
        raise version.ValidationError('native source differs from prepared predecessor or reuses target image')
    operator = target['Operator']
    # Match the shipped Planning operator floor and retained receipt requirements.
    planning = version.parse_semver(target['Version']) >= (1, 9, 24)
    required = {1, 3} if planning else {1}
    if (operator['Version'] != target['Version'] or
            planning and version.parse_semver(operator['MinimumVersion']) < (1, 9, 24) or
            any(not required.issubset(operator[key]) for key in ('UpdateReceiptSchemas', 'RestoreReceiptSchemas'))):
        raise version.ValidationError('unsupported native target operator or recovery protocol')
    # Stable assembly must also respect the installed executable on ordinary updates.
    caddy.transition(source, fingerprint, target)
    return boundary(source, fingerprint, target)


def boundary(source: dict, fingerprint: str, target: dict) -> dict:
    """Bind one exact source only after the accepted DB/proxy/layout/migration compatibility boundary."""
    for key in ('BundleContract', 'ConfigurationSchema', 'Platform'):
        if source[key] != target[key]:
            raise version.ValidationError('incompatible prior stable topology contract')
    replacement = source['Images']['CaddyDigest'] != target['Images']['CaddyDigest']
    if source['Images']['DatabaseDigest'] != target['Images']['DatabaseDigest']:
        raise version.ValidationError('incompatible prior stable DB/proxy authority')
    if replacement:
        caddy.require(source, fingerprint, target)
    elif (version.parse_semver(source['Version']) < (1, 9, 24) <= version.parse_semver(target['Version'])
          and ((source['Version'], target['Version']) != ('1.9.23', '1.9.24')
               or '20261129120000_SegmentProviderDurationBasis' not in source['Application']['Migrations'])):
        # UpdateOptions.RequirePlanningBoundary allows only this historical same-proxy promotion.
        raise version.ValidationError('unsupported same-proxy Planning promotion')
    # Conservative exact templates are stronger than #704 normalized topology comparison.
    for path in ('compose.yaml', 'external.yaml', 'caddy/Caddyfile', 'db/20-wayfarer.sh'):
        before = next(item['Sha256'] for item in source['Files'] if item['Path'] == path)
        after = next(item['Sha256'] for item in target['Files'] if item['Path'] == path)
        if before != after and not (replacement and path == 'compose.yaml'):
            raise version.ValidationError('incompatible prior stable topology payload')
    migrations = source['Application']['Migrations']
    if (not migrations or source['Application']['TerminalMigration'] != migrations[-1] or
            target['Application']['Migrations'][:len(migrations)] != migrations):
        raise version.ValidationError('prior stable migrations are not an exact ordered prefix')
    # The accepted release-contract has no reference-seeding input; never infer support from metadata.
    if any(item.get('ReferenceSeeding') for item in source['Sources']):
        raise version.ValidationError('unsupported prior reference seeding')
    return dict(Version=source['Version'], Fingerprint=fingerprint,
                TerminalMigration=source['Application']['TerminalMigration'], ExactOrderedPrefix=True,
                ReferenceSeeding=False, RetryRestriction='manual-recovery', Warning='Migration is forward-only; retain held recovery.')


def publish(directory: Path, publication: dict, intended: dict) -> dict:
    """Bind the final vacancy check and uploaded bytes to the retained assembly decision."""
    import bundle
    tag = publication['tag']
    names = asset_names(tag)
    admit(publication, vacant=True)
    if intended != {name: 'sha256:' + bundle.digest(directory / name) for name in names}:
        raise version.ValidationError('intended asset bytes changed; stop and reconcile')
    subprocess.run(['gh', 'release', 'upload', tag, '--repo', REPOSITORY, *[str(directory / name) for name in names]], check=True)
    uploaded = target_assets(publication)
    facts = _asset_facts(uploaded, tag, names)
    for name, value in facts.items():
        if value['size'] != (directory / name).stat().st_size or value['digest'] != intended[name]:
            raise version.ValidationError('uploaded asset digest differs; stop and reconcile, never overwrite')
    return facts
