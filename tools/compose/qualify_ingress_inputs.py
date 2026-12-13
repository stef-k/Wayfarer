"""Build and corroborate the native input pairs for disposable managed ingress qualification."""
import os
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile

from qualify_ctl import ROOT, run

sys.path.insert(0, str(ROOT / 'tools/release'))
import caddy
import image
import public_bundle
import native_evidence


PREDECESSOR = 'bf6ad80c66bc035383c66f5d49bea6e2bedca909'


def build_candidate(revision, expected_version, db_digest, output):
    """Build the native image and bundle from an unmodified, exact committed tree."""
    output.mkdir()
    with tempfile.TemporaryDirectory(prefix='wayfarer-caddy-candidate-') as temporary:
        checkout = Path(temporary) / 'source'
        run('git', 'clone', '--shared', '--no-checkout', str(ROOT), str(checkout))
        subprocess.run(['git', 'checkout', '--detach', revision], cwd=checkout, check=True)
        recipe = """
import sys
sys.path.insert(0, 'tools/release')
import image
release = image.identity(None, None)
assert (release['sourceRevision'], release['version']) == tuple(sys.argv[1:])
release['tag'] = 'candidate-caddy-' + release['sourceRevision']
reference = image.build(release)
print(image.inspect_image(release, reference)['RepoDigests'][0].split('@')[1])
"""
        result = subprocess.run(['python3', '-B', '-c', recipe, revision, expected_version],
                                cwd=checkout, check=True, text=True, stdout=subprocess.PIPE)
        digest = result.stdout.splitlines()[-1]
        subprocess.run(['python3', '-B', 'tools/release/bundle.py', '--app-digest', digest,
                        '--db-digest', db_digest, '--output', str(output / 'bundle')], cwd=checkout, check=True)
    return next((output / 'bundle').glob('candidate-*'))


def bundle_facts(bundle, inspector=None):
    """Bind the observed native fingerprint and exact executable bytes to their manifest source."""
    executable = bundle / 'wayfarerctl'
    inspected = json.loads(run(str(inspector or executable), 'release', 'inspect', str(bundle)).stdout)
    protocol = None if inspector else json.loads(run(str(executable), 'release', 'protocol').stdout)
    return native_evidence.observe(bundle, inspected, protocol)


def bind_candidate(source, target, revision, output):
    """Admit local candidates only through the existing scoped qualification operator build."""
    manifest = json.loads((target / 'release.json').read_text())
    assert manifest['SourceRevision'] == revision and manifest['Status'] == 'candidate'
    prior = json.loads((source / 'release.json').read_text())
    fingerprint = bundle_facts(source, target / 'wayfarerctl')['fingerprint']
    manifest['Sources'] = [public_bundle.boundary(prior, fingerprint, manifest)]
    with tempfile.TemporaryDirectory(prefix='wayfarer-caddy-operator-') as temporary:
        checkout = Path(temporary) / 'source'
        run('git', 'clone', '--shared', '--no-checkout', str(ROOT), str(checkout))
        subprocess.run(['git', 'checkout', '--detach', revision], cwd=checkout, check=True)
        operator = Path(temporary) / 'operator'
        subprocess.run(['dotnet', 'publish', 'tools/WayfarerCtl', '-c', 'Release', '-r', image.RID,
                        '--self-contained', 'true', '-p:DefineConstants=UPDATE_QUALIFICATION', '-o', str(operator)],
                       cwd=checkout, check=True)
        executable = target / 'wayfarerctl'
        assert json.loads(run(str(operator / 'wayfarerctl'), 'release', 'protocol').stdout) == manifest['Operator']
        executable.unlink()
        shutil.copyfile(operator / 'wayfarerctl', executable)
        executable.chmod(0o555)
    next(item for item in manifest['Files'] if item['Path'] == 'wayfarerctl')['Sha256'] = hashlib.sha256(executable.read_bytes()).hexdigest()
    (target / 'release.json').write_text(json.dumps(manifest, sort_keys=True, separators=(',', ':')) + '\n')
    shutil.copyfile(target / 'release.json', output)
    return bundle_facts(target)


def prepare(output):
    """Prepare the published bridge to this head and the independent same-proxy Planning promotion."""
    if run('git', 'status', '--porcelain').stdout.strip():
        raise RuntimeError('qualification preparation requires a clean committed head')
    head = run('git', 'rev-parse', 'HEAD').stdout.strip()
    assert run('git', 'merge-base', '--is-ancestor', PREDECESSOR, head).returncode == 0
    output.mkdir(parents=True, exist_ok=False)
    source, fingerprint, archive = caddy.source_bundle('v1.9.22', image.PLATFORM, output)
    assert fingerprint == caddy.POLICY['sources'][image.PLATFORM]
    old = output / 'old'
    old.mkdir()
    with tarfile.open(archive) as tar:
        tar.extractall(old, filter='data')
    # Python's data filter adds owner write permission; restore the authenticated release modes.
    for entry in source['Files']:
        (old / entry['Path']).chmod(entry['Mode'])
    db_digest = source['Images']['DatabaseDigest']
    for reference in ('ghcr.io/stef-k/wayfarer@' + source['Images']['PlatformDigest'],
                      'ghcr.io/stef-k/wayfarer-db@' + db_digest,
                      'caddy@' + caddy.POLICY['sourceCaddy'], 'caddy@' + caddy.POLICY['targetCaddy']):
        run('docker', 'pull', reference)

    version = caddy.version.read_version_state().version
    target = build_candidate(head, version, db_digest, output / 'target')
    normal = bundle_facts(target)
    old_facts = bundle_facts(old, target / 'wayfarerctl')
    assert old_facts['fingerprint'] == fingerprint
    shutil.copyfile(old / 'release.json', output / 'caddy-predecessor-manifest.json')
    bridge = output / 'caddy-bridge'
    shutil.copytree(target, bridge)
    bridge_facts = bind_candidate(old, bridge, head, output / 'caddy-bridge-manifest.json')
    execution = {key: os.environ.get(key) for key in (
        'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT', 'GITHUB_EVENT_NAME',
        'GITHUB_WORKFLOW_SHA', 'GITHUB_WORKFLOW_REF', 'RUNNER_ARCH', 'GITHUB_JOB')}
    execution.update(source=head, tree=run('git', 'rev-parse', 'HEAD^{tree}').stdout.strip())
    evidence = dict(qualificationRevision=head, normal=normal, execution=execution, scopeSha256=caddy.scope_hash(), platform=image.PLATFORM,
                    bridge=dict(oldBundle=str(old), targetBundle=str(bridge), predecessor=old_facts, target=bridge_facts))
    if version == '1.9.24':
        predecessor = build_candidate(PREDECESSOR, '1.9.23', db_digest, output / 'predecessor')
        predecessor_facts = bundle_facts(predecessor)
        shutil.copyfile(predecessor / 'release.json', output / 'planning-predecessor-manifest.json')
        target_facts = bind_candidate(predecessor, target, head, output / 'planning-target-manifest.json')
        evidence['planning'] = dict(oldBundle=str(predecessor), targetBundle=str(target),
                                   predecessor=predecessor_facts, target=target_facts)
    (output / 'inputs.json').write_text(json.dumps(evidence, indent=2) + '\n')
    return evidence


def exact_pair(inputs, pair):
    """Check both native bundles and their exact release identities again before installation."""
    head = run('git', 'rev-parse', 'HEAD').stdout.strip()
    assert (inputs['qualificationRevision'], inputs['scopeSha256'], inputs['platform']) == (
        head, caddy.scope_hash(), image.PLATFORM)
    evidence = inputs[pair]
    old, target = Path(evidence['oldBundle']), Path(evidence['targetBundle'])
    predecessor = bundle_facts(old, target / 'wayfarerctl')
    successor = bundle_facts(target)
    assert predecessor == evidence['predecessor'] and successor == evidence['target']
    expected_source = ('1.9.23', PREDECESSOR) if pair == 'planning' else ('1.9.22', caddy.POLICY['sourceRevision'])
    expected = (expected_source, (caddy.version.read_version_state().version, head))
    assert tuple((item['version'], item['revision']) for item in (predecessor, successor)) == expected
    assert predecessor['platform'] == successor['platform'] == image.PLATFORM
    if pair == 'bridge':
        assert predecessor['fingerprint'] == caddy.POLICY['sources'][image.PLATFORM]
    return old, target, evidence
