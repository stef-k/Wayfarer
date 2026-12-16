"""Missing proxy-transition proof: exact admission and refusal before publication writes."""
import copy
import json
from pathlib import Path
import sys

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import caddy
import image
import public_bundle
import version


def pair(platform='linux/amd64'):
    """Use the checked policy with independent source/target manifest objects."""
    policy = caddy.POLICY
    source = dict(Status='stable', Version='1.9.22', SourceRevision=policy['sourceRevision'],
                  BundleContract=1, ConfigurationSchema=1, Platform=platform, Sources=[],
                  Images=dict(DatabaseDigest='sha256:' + 'b' * 64, CaddyDigest=policy['sourceCaddy']),
                  Application=dict(Migrations=['20260101000000_Initial'], TerminalMigration='20260101000000_Initial'),
                  Files=[dict(Path=path, Sha256=digest) for path, digest in
                         {**policy['unchanged'], 'compose.yaml': policy['sourceCompose']}.items()])
    target = copy.deepcopy(source)
    target.update(Version='9999.0.0', Operator=dict(UpdateReceiptSchemas=[1, 2], RestoreReceiptSchemas=[1, 2]))
    target['Images']['CaddyDigest'] = policy['targetCaddy']
    next(item for item in target['Files'] if item['Path'] == 'compose.yaml')['Sha256'] = policy['targetCompose']
    return source, policy['sources'][platform], target


@pytest.mark.parametrize('platform', image.PLATFORMS)
def test_only_the_exact_forward_template_pair_is_admitted(platform):
    """The image/comment change passes; every unrelated hash and reverse/source substitution fails."""
    source, fingerprint, target = pair(platform)
    assert public_bundle.boundary(source, fingerprint, target)['Fingerprint'] == fingerprint
    for file in target['Files']:
        changed = copy.deepcopy(target)
        next(item for item in changed['Files'] if item['Path'] == file['Path'])['Sha256'] = 'f' * 64
        with pytest.raises(version.ValidationError):
            public_bundle.boundary(source, fingerprint, changed)
    for before, authority, after in [(target, fingerprint, source), (source, 'f' * 64, target)]:
        with pytest.raises(version.ValidationError):
            public_bundle.boundary(before, authority, after)


@pytest.mark.parametrize('command', ['publish', 'index'])
@pytest.mark.parametrize('failure', ['unsupported predecessor', 'unqualified transition'])
def test_compatibility_failure_precedes_every_publication_write(monkeypatch, tmp_path, command, failure):
    """Call the real publication entry points and reject before build/tag/push/index creation."""
    def refuse(release):
        raise version.ValidationError(failure)
    monkeypatch.setattr(caddy, 'preflight', refuse)
    monkeypatch.setattr(image, 'run', lambda *args: pytest.fail('publication operation before compatibility'))
    monkeypatch.setattr(image, 'require_absent', lambda *args: pytest.fail('publication preparation before compatibility'))
    monkeypatch.setattr(image, 'build', lambda *args: pytest.fail('build before compatibility'))
    with pytest.raises(version.ValidationError, match=failure):
        if command == 'publish':
            image.publish(dict(tag='v9999.0.0'), tmp_path / 'receipt', tmp_path)
        else:
            image.publish_index(dict(tag='v9999.0.0'), tmp_path, tmp_path / 'receipt')


@pytest.mark.parametrize('supported', [False, True])
def test_real_preflight_refuses_unsupported_or_unqualified_bridge_before_writes(monkeypatch, tmp_path, supported):
    """Exercise actual compatibility composition through publish, including genuine-template checks before qualification."""
    import bundle
    source, fingerprint, _ = pair()
    migrations = sorted(path.stem for path in (version.REPO_ROOT / 'Migrations').glob('*.cs')
                        if path.name[0].isdigit() and not path.name.endswith('.Designer.cs'))
    source['Application'].update(Migrations=migrations[:1], TerminalMigration=migrations[0])
    if not supported:
        source['Version'] = '1.9.21'
    monkeypatch.setattr(public_bundle, 'resolve', lambda tag, publication: (
        dict(fingerprints=caddy.POLICY['sources']),
        {platform: {**source, 'Platform': platform} for platform in image.PLATFORMS}))
    monkeypatch.setattr(bundle, 'accepted_database', lambda: dict(platforms=[
        dict(platform=platform, platformDigest=source['Images']['DatabaseDigest']) for platform in image.PLATFORMS]))
    def unqualified(*args):
        raise version.ValidationError('unqualified transition')
    monkeypatch.setattr(caddy, 'qualification', unqualified)
    monkeypatch.setattr(image, 'build', lambda *args: pytest.fail('preflight reached image build'))
    monkeypatch.setattr(image, 'run', lambda *args: pytest.fail('preflight reached publication'))
    with pytest.raises(version.ValidationError, match='unqualified transition' if supported else 'unsupported Caddy replacement'):
        image.publish(dict(tag='v9999.0.0', version='9999.0.0'), tmp_path / 'receipt', tmp_path)


def test_material_and_exact_claims():
    """Numbering and merge revisions cannot inherit an exact executable claim."""
    import qualification_scope as inputs
    for path in ('.dockerignore', 'package-lock.json', 'Dockerfile', 'wwwroot/js/site.js',
                 'tools/image-helper/Cargo.lock', 'tools/release/INSTALL.md',
                 'wwwroot/lib/jquery-validation/LICENSE.md', 'deploy/compose/Caddyfile', 'Resources/WebLocales.json'):
        assert inputs.material(path) == 'payload'
    for path in ('tests/packages.lock.json', 'tools/release/tests/test_image.py', 'docs/testing.md',
                 'tools/WayfarerRecovery/README.md', 'tools/image-helper/README.md', 'tools/image-helper/VALIDATION.md'):
        assert inputs.material(path) is None
    facts = dict(inputs.scope(), source='reviewed')
    assert inputs.applicability(facts, dict(facts, source='merged')) == 'behavior-only'
    assert inputs.applicability(facts, dict(facts, identity='next')) == 'behavior-only'
    assert inputs.applicability(facts, dict(facts, payload='different')) == 'refresh-required'


@pytest.mark.parametrize('before,after,kind', [
    ('1.9.21', '1.9.22', 'ordinary'), ('1.9.23', '1.9.24', 'planning'),
    ('2.0.0', '2.0.1', 'ordinary'), ('2.0.1', '2.1.0', 'ordinary')])
def test_same_proxy_progression(before, after, kind):
    """Controlled metadata exercises production compatibility without relabeling historical assets."""
    source, fingerprint, target = pair()
    basis = '20261129120000_SegmentProviderDurationBasis'
    source['Version'], target['Version'] = before, after
    source['Images']['CaddyDigest'] = target['Images']['CaddyDigest']
    source['Files'] = target['Files']
    source['Application'] = target['Application'] = dict(Migrations=[basis], TerminalMigration=basis)
    assert caddy.transition(source, fingerprint, target) == (kind, 3 if kind == 'planning' else 1)
    if before == '1.9.21':
        initial = '20260101000000_Initial'
        source['Application'] = dict(Migrations=[initial], TerminalMigration=initial)
        target['Application'] = dict(Migrations=[initial, basis], TerminalMigration=basis)
        assert caddy.transition(source, fingerprint, target) == ('segment', 3)
    if kind == 'planning':
        target['Version'] = '2.0.0'
        with pytest.raises(version.ValidationError, match='Planning'):
            caddy.transition(source, fingerprint, target)


@pytest.mark.parametrize('before,after', [('2.0.0', '2.0.1'), ('2.0.1', '2.1.0')])
def test_installed_owner_and_candidate_contract(before, after):
    """Reconstruct valid observations even when testing a contradictory compiled declaration."""
    import hashlib
    import bundle
    import qualification

    def observed(number, stable, minimum=before, major=18):
        """Generate measured inventories and inspect identities for an ordinary future pair."""
        revision = ('a' if stable else 'b') * 40
        files = {path: bundle.digest(version.REPO_ROOT / ('tools/release' if path == 'INSTALL.md' else 'deploy/compose') / path)
                 for path in bundle.PAYLOADS[:7]}
        files.update({path: revision[:1]*64 for path in bundle.PAYLOADS[7:]})
        migrations = sorted(p.stem for p in (version.REPO_ROOT / 'Migrations').glob('[0-9]*.cs')
                            if not p.name.endswith('.Designer.cs'))
        protocol = dict(Version=number, MinimumVersion=minimum, Contract=1, ManifestSchemas=[1], ArchiveSchemas=[1],
                        InstallationSchemas=[1, 2, 3, 4], UpdateReceiptSchemas=[1, 2, 3], RestoreReceiptSchemas=[1, 2, 3])
        release = dict(version=number, tag='v'+number, sourceRevision=revision)
        db = next(row for row in bundle.accepted_database()['platforms'] if row['platform'] == image.PLATFORM)
        app = dict(CompiledVersion=number, Migrations=migrations, TerminalMigration=migrations[-1],
                   QuartzSha256=bundle.digest(version.REPO_ROOT / 'Scripts/tables_postgres.sql'),
                   DataProtectionName='Wayfarer', Uploads='uploads', Ring='data-protection',
                   QuartzCompatibilityContract='wayfarer-quartz-postgres-v1', SupportedLegacySourceSchemas=[2],
                   ProtectedCredentialRequirement='ready', WorkerVersion=number+'.0')
        manifest = bundle.release_manifest(release, 'sha256:'+revision[0]*64, app, protocol, None, (), stable, None,
                                           db_digest=db['platformDigest'])
        manifest['Images']['PostgreSqlMajor'] = major
        manifest['Files'] = [dict(Path=k, Mode=bundle.mode(k), Sha256=v, Type='file') for k, v in files.items()]
        raw = json.dumps(manifest)
        digest = hashlib.sha256(b'wayfarer-release:1:1\n' + hashlib.sha256(raw.encode()).digest())
        for path in sorted(files):
            digest.update(path.encode()+b'\n'+bytes.fromhex(files[path]))
        inspected = dict(Fingerprint=digest.hexdigest(), Integrity='validated', Status=manifest['Status'],
                         Release=manifest['Tag'] or f'candidate-v{number}-{revision}', Images='not-qualified')
        return dict(version=number, revision=revision, raw=raw, files=files, platform=image.PLATFORM, protocol=protocol,
                    runtimeInputs='a'*64, payloadInputs='b'*64,
                    fingerprint=digest.hexdigest(), inspected=inspected, operatorSha256=files['wayfarerctl'])

    old = observed(before, True)
    prior = dict(fingerprints={image.PLATFORM: old['fingerprint']}, tag='v'+before, sourceRevision=old['revision'])
    expected = qualification.context('b'*40, 'v'+after, prior, 'ordinary')
    record = dict(platform=image.PLATFORM, predecessor=old, normal=observed(after, False), decision=prior,
                  qualificationRevision=expected['source'], transition='ordinary', scopeSha256=caddy.scope_hash())
    result = qualification.corroborate(record, expected)
    assert result['selected'] == 1 and result['owner']['OperatorVersion'] == before
    for changes in (dict(minimum=after), dict(minimum='99.0.0'), dict(major=17)):
        with pytest.raises(version.ValidationError):
            qualification.corroborate(dict(record, normal=observed(after, False, **changes)), expected)


def test_material_tree_changes(tmp_path, monkeypatch):
    """Exercise Git additions, deletions, renames, revision-only and imported declaration changes."""
    import qualification_scope as inputs
    import subprocess
    monkeypatch.setattr(inputs, 'ROOT', tmp_path)

    def tree():
        """Use the tracked index without changing shared history."""
        subprocess.run(['git', 'add', '.'], cwd=tmp_path, check=True)
        return inputs.scope(subprocess.check_output(['git', 'write-tree'], cwd=tmp_path, text=True).strip())

    subprocess.run(['git', 'init', '-q'], cwd=tmp_path, check=True)
    props = tmp_path / 'Version.props'
    original = (version.REPO_ROOT / props.name).read_text()
    props.write_text(original)
    first = tree()
    for path in ('docs/Probe.cs', 'docs/Probe.json', 'tools/Directory.Build.props', 'tests/Probe.resx'):
        file = tmp_path / path
        file.parent.mkdir(exist_ok=True)
        file.write_text('material')
        added = tree()
        moved = file.rename(file.with_name('Other' + file.suffix))
        assert first['payload'] != added['payload'] != tree()['payload']
        moved.unlink()
        assert tree() == first
    for name in ('deployment/README.md', 'docs/testing.md', 'tests/test.cs'):
        file = tmp_path / name
        file.parent.mkdir(exist_ok=True)
        file.touch()
    props.write_text(original.replace(version.read_version_state().version, '8.8.8'))
    numbered = tree()
    assert dict(first, identity=numbered['identity']) == numbered and first != numbered
    props.write_text(original.replace('</Project>', '<Import Project="other.props"/></Project>'))
    assert tree()['payload'] != first['payload']
