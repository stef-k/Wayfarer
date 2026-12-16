"""Build and corroborate the native input pairs for disposable managed ingress qualification."""
import hashlib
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


PREDECESSOR = native_evidence.PLANNING_SOURCE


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


def extract(old, archive, source):
    """Restore the authenticated native executable modes before inspection."""
    old.mkdir()
    with tarfile.open(archive) as tar:
        tar.extractall(old, filter='data')
    # Python's data filter adds owner write permission; restore the authenticated release modes.
    for entry in source['Files']:
        (old / entry['Path']).chmod(entry['Mode'])


def prepare(output, planning=False, replacement=False):
    """Prepare the published bridge to this head and the independent same-proxy Planning promotion."""
    if run('git', 'status', '--porcelain').stdout.strip():
        raise RuntimeError('qualification preparation requires a clean committed head')
    head = run('git', 'rev-parse', 'HEAD').stdout.strip()
    caddy.version.check(False, False)
    version = caddy.version.read_version_state().version
    tag = 'v' + version
    decision, manifests = public_bundle.resolve(tag)
    if not decision:
        raise RuntimeError('No supported qualification predecessor')
    expected_kind = caddy.requirements(version, decision, manifests)
    if os.getenv('GITHUB_EVENT_NAME') == 'workflow_dispatch':
        expected = tuple(os.environ[key] for key in ('SOURCE', 'TARGET', 'PREDECESSOR', 'TRANSITION'))
        if (head, tag, decision['tag'], expected_kind) != expected:
            raise RuntimeError('Prepared source or resolved transition differs from approved dispatch')
    output.mkdir(parents=True, exist_ok=False)
    source, fingerprint, archive = caddy.source_bundle(decision['tag'], image.PLATFORM, output)
    assert source == manifests[image.PLATFORM] and fingerprint == decision['fingerprints'][image.PLATFORM]
    public_bundle.recheck(tag, decision)
    old = output / 'old'
    extract(old, archive, source)
    db_digest = source['Images']['DatabaseDigest']
    for reference in ('ghcr.io/stef-k/wayfarer@' + source['Images']['PlatformDigest'],
                      'ghcr.io/stef-k/wayfarer-db@' + db_digest,
                      'caddy@' + caddy.POLICY['sourceCaddy'], 'caddy@' + caddy.POLICY['targetCaddy']):
        run('docker', 'pull', reference)

    target = build_candidate(head, version, db_digest, output / 'target')
    normal = bundle_facts(target)
    # Only the current normal candidate supplies stable rebuild inputs, never a historical fixture.
    normal.update(json.loads((target.parent / 'build-inputs.json').read_text()))
    old_facts = bundle_facts(old, target / 'wayfarerctl')
    assert old_facts['fingerprint'] == fingerprint
    shutil.copyfile(old / 'release.json', output / 'caddy-predecessor-manifest.json')
    kind, protocol = caddy.transition(source, fingerprint, json.loads(normal['raw']))
    native_evidence.check(kind == expected_kind, 'observed transition differs from preflight')
    native_evidence.candidate(normal, image.PLATFORM, head, version, protocol)
    bridge = output / 'caddy-bridge'
    bridge_facts = None
    if protocol == 1:
        # Only the authenticated installed owner supplies the ordinary execution protocol.
        old_facts['protocol'] = json.loads(run(str(old / 'wayfarerctl'), 'release', 'protocol').stdout)
    if kind in ('replacement', 'planning'):
        shutil.copytree(target, bridge)
        bridge_facts = bind_candidate(old, bridge, head, output / 'caddy-bridge-manifest.json')
    execution = {key: os.environ.get(key) for key in (
        'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT', 'GITHUB_EVENT_NAME',
        'GITHUB_WORKFLOW_SHA', 'GITHUB_WORKFLOW_REF', 'RUNNER_ARCH', 'GITHUB_JOB')}
    execution.update(approval=os.getenv('QUALIFICATION_APPROVAL'), source=head, tree=run('git', 'rev-parse', 'HEAD^{tree}').stdout.strip())
    evidence = dict(qualificationRevision=head, decision=decision, transition=kind, normal=normal, execution=execution, scopeSha256=caddy.scope_hash(), platform=image.PLATFORM,
                    bridge=dict(oldBundle=str(old), targetBundle=str(bridge), predecessor=old_facts, target=bridge_facts))
    if replacement and kind != 'replacement':
        # The PR owns a real regression even after the release predecessor moves on.
        prior, pinned, archive = caddy.source_bundle('v1.9.22', image.PLATFORM, output)
        native_evidence.check(pinned == caddy.POLICY['sources'][image.PLATFORM], 'regression predecessor')
        run('docker', 'pull', 'ghcr.io/stef-k/wayfarer@' + prior['Images']['PlatformDigest'])
        original, disposable = output / 'published', output / 'regression'
        extract(original, archive, prior)
        shutil.copytree(target, disposable)
        evidence['regression'] = dict(oldBundle=str(original), targetBundle=str(disposable),
                                      predecessor=bundle_facts(original, target / 'wayfarerctl'),
                                      target=bind_candidate(original, disposable, head, output / 'regression-manifest.json'))
    if planning:
        # Keep the actual v1.9.24 tree once main has advanced beyond this fixture.
        historical = head if version == '1.9.24' else native_evidence.PLANNING_TARGET
        if historical != head:
            target = build_candidate(historical, '1.9.24', db_digest, output / 'historical')
        evidence['planningNormal'] = bundle_facts(target)
        predecessor = build_candidate(PREDECESSOR, '1.9.23', db_digest, output / 'predecessor')
        predecessor_facts = bundle_facts(predecessor, target / 'wayfarerctl')
        shutil.copyfile(predecessor / 'release.json', output / 'planning-predecessor-manifest.json')
        target_facts = bind_candidate(predecessor, target, historical, output / 'planning-target-manifest.json')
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
    expected_source = ('1.9.23', PREDECESSOR) if pair == 'planning' else (
        inputs['decision']['tag'][1:], inputs['decision']['sourceRevision'])
    expected = (expected_source, (caddy.version.read_version_state().version, head))
    if pair == 'planning':
        expected = (expected_source, ('1.9.24', inputs['planningNormal']['revision']))
    if pair == 'regression':
        expected = (('1.9.22', caddy.POLICY['sourceRevision']), expected[1])
    assert tuple((item['version'], item['revision']) for item in (predecessor, successor)) == expected
    assert predecessor['platform'] == successor['platform'] == image.PLATFORM
    if pair == 'regression' or (pair == 'bridge' and inputs['transition'] == 'replacement'):
        assert predecessor['fingerprint'] == caddy.POLICY['sources'][image.PLATFORM]
    return old, target, evidence
