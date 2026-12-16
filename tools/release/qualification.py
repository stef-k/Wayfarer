"""Non-publishing qualification evaluation, shared with application publication and readiness."""
import argparse
from datetime import datetime, timezone
import json
import os
import re
import subprocess
from pathlib import Path
import zipfile

import caddy
import hosted
import image
import native_evidence as native
import proxy_evidence
import public_bundle
import qualification_scope
import recovery_evidence
import recovery_materials
import version


def context(source, tag, decision, transition):
    """The release number and commit are separate from behavioral applicability."""
    return dict(source=source, target=tag, predecessor=decision, transition=transition)


def corroborate(record, expected):
    """Only substantive results measured against the actual selected source are admissible."""
    source = expected['source']
    number = expected['target'][1:]
    platform = record['platform']
    prior = expected['predecessor']
    normal = record['normal']
    old = record['predecessor']
    native.check(record['qualificationRevision'] == source and record['scopeSha256'] == caddy.scope_hash()
                 and record['decision'] == prior and record['transition'] == expected['transition'],
                 'stale qualification, target or predecessor')
    manifest = native.manifest_of(old, platform)
    native.check(old['fingerprint'] == prior['fingerprints'][platform] and old['revision'] == prior['sourceRevision']
                 and manifest['Tag'] == prior['tag'] and manifest['Status'] == 'stable', 'source fingerprint')
    kind, protocol = caddy.transition(manifest, old['fingerprint'], native.manifest_of(normal, platform))
    native.check(kind == expected['transition'], 'selected transition')
    actual = native.candidate(normal, platform, source, number, protocol)
    native.check(actual['Sources'] == [] and actual['Images']['PlatformDigest'] != manifest['Images']['PlatformDigest'],
                 'normal candidate boundary')
    facts = dict(normal=native.authority(normal, f'candidate-v{number}-{source}'), protocol=actual['Operator'],
                 image=actual['Images']['PlatformDigest'], selected=protocol)
    native.check(all(re.fullmatch('[a-f0-9]{64}', normal[key]) for key in ('runtimeInputs', 'payloadInputs')),
                 'resolved native build inputs')
    facts.update(application=actual['Application'], runtimeInputs=normal['runtimeInputs'],
                 payloadInputs=normal['payloadInputs'])
    if protocol == 1:
        native.check(old['protocol'] == manifest['Operator'], 'installed operator protocol')
        facts.update(owner=native.authority(old, prior['tag']))
    else:
        facts.update(owner=facts['normal'])
    if kind == 'replacement':
        native.check(record['result'] == 'passed' and record['sourceRevision'] == source
                     and record['qualification'] == 'disposable' and record['sourceFingerprint'] == old['fingerprint']
                     and record['sourceCaddy'] == manifest['Images']['CaddyDigest']
                     and record['targetCaddy'] == actual['Images']['CaddyDigest']
                     and record['tlsStateReadable'] == ['2.11.4', '2.11.7'], 'managed observation')
        facts.update(exercised=native.managed(record, platform, source, number, prior),
                     interrupted=record['interruptedOperation'], accepted=record['acceptedOperation'])
    elif kind == 'planning':
        native.check(record['result'] == 'passed', 'Planning execution')
        facts.update(exercised=native.managed(record, platform, source, number, prior, 3))
    elif kind == 'segment':
        raise version.ValidationError('First Segment requires its own historical execution, inspection is insufficient')
    return facts


def inspect_receipts(record):
    """Use the native product types without executing uploaded files or loading installation paths."""
    result = subprocess.run(['dotnet', 'run', '--project', str(Path(__file__).with_name('inspection'))],
                            input=json.dumps(record), text=True, env={k: v for k, v in os.environ.items()
                                                                    if k not in ('GH_TOKEN', 'GITHUB_TOKEN')})
    native.check(result.returncode == 0, 'typed receipt inspection')


def inspect_journey(record):
    """Run product and service checks at capture and again from the isolated controller checkout."""
    inspect_receipts(record)
    source = native.manifest_of(record['predecessor'], record['platform'])
    target = native.manifest_of(record['target'], record['platform'])
    native.installations(record, source, target, 'managed')
    if record['transition'] != 'planning':
        native.lifecycle(record, source, target)


def observations(directory, arch, inputs, replacement, planning):
    """Enforce each independently selected journey before producing a successful artifact."""
    def journey(pair, stem, normal):
        """Join the executed native files to this preparation, including historical fixtures."""
        path = directory / f'{stem}-{arch}.json'
        native.check(path.is_file(), 'missing ' + pair + ' journey')
        result = json.loads(path.read_text(), object_pairs_hook=native.unique)
        native.check(result['result'] == 'passed' and result['normal'] == inputs[normal]
                     and result['execution'] == inputs['execution'] and result['platform'] == inputs['platform']
                     and all(result[k] == inputs[pair][k] for k in ('predecessor', 'target')), pair + ' inputs')
        inspect_journey(result)
        proxy_evidence.outcomes(result)
        return result

    platform = inputs['platform']
    if planning:
        result = journey('planning', 'planning-promotion', 'planningNormal')
        prior = dict(tag=None, sourceRevision=native.PLANNING_SOURCE,
                     fingerprints={platform: result['predecessor']['fingerprint']})
        native.check(result['predecessor']['version'] == '1.9.23', 'Planning predecessor')
        revision = inputs['qualificationRevision'] if inputs['normal']['version'] == '1.9.24' else native.PLANNING_TARGET
        native.managed(result, platform, revision, '1.9.24', prior, 3)
    kind = inputs['transition']
    if replacement and kind != 'replacement':
        result = journey('regression', 'replacement-regression', 'normal')
        prior = dict(tag='v1.9.22', sourceRevision=caddy.POLICY['sourceRevision'], fingerprints=caddy.POLICY['sources'])
        native.managed(result, platform, inputs['qualificationRevision'], inputs['normal']['version'], prior)
    if kind in ('replacement', 'planning'):
        return journey('bridge', 'caddy-replacement', 'normal')
    native.check(kind == 'ordinary', 'missing substantive transition execution')
    return dict(inputs, predecessor=inputs['bridge']['predecessor'])


def seal(directory, arch, replacement=False, planning=False):
    """Produce one small successful artifact distinct from retained setup and fault diagnostics."""
    inputs = json.loads((directory / 'caddy-inputs/inputs.json').read_text(), object_pairs_hook=native.unique)
    record = observations(directory, arch, inputs, replacement, planning)
    tag = 'v' + version.read_version_state().version
    expected = context(image.run('git', 'rev-parse', 'HEAD'), tag, inputs['decision'], inputs['transition'])
    native.check(image.PLATFORM == 'linux/' + arch == record['platform'], 'native architecture')
    if os.getenv('GITHUB_EVENT_NAME') == 'workflow_dispatch':
        native.check((tag, inputs['decision']['tag'], inputs['transition']) ==
                     tuple(os.environ[key] for key in ('TARGET', 'PREDECESSOR', 'TRANSITION')), 'dispatch expectations')
    corroborate(record, expected)
    public_bundle.recheck(tag, inputs['decision'])
    if os.getenv('GITHUB_EVENT_NAME') == 'workflow_dispatch' and inputs['transition'] == 'replacement':
        record['imageArchiveSha256'] = recovery_materials.retain(directory, record)
    (directory / 'native.json').write_text(json.dumps(record, separators=(',', ':')))


def locator(value):
    """Reject missing or ambiguous selections before reading hosted evidence."""
    native.check(isinstance(value, str) and re.fullmatch(r'[1-9][0-9]{0,19}/[1-9][0-9]{0,19}', value),
                 'supply QUALIFICATION_RUN=id/attempt from an approved qualification.yml dispatch')
    return tuple(map(int, value.split('/')))


def evaluate(expected, approval, explicit, recovery=None):
    """Return original immutable evidence identities, preserving blocked component decisions."""
    run_id, attempt = locator(explicit)
    source, tag = expected['source'], expected['target']
    prior, kind = expected['predecessor'], expected['transition']
    native.check(approval, 'supply QUALIFICATION_APPROVAL from issue #1070')
    run = hosted.run_metadata(run_id, attempt)
    workflow = run['head_sha']
    tree = hosted.source_approval(approval, source, workflow, tag, prior['tag'], kind, run['created_at'])
    version.check(False, False)
    native.check(not image.run('git', 'status', '--porcelain', '--untracked-files=all')
                 and image.run('git', 'rev-parse', 'HEAD') == source
                 and image.run('git', 'rev-parse', 'HEAD^{tree}') == tree
                 and 'v' + version.read_version_state().version == tag, 'exact prepared checkout')
    records, facts = {}, {}
    for record, identity in hosted.pair(run, source, tree, workflow, approval):
        platform = record['platform']
        facts[platform] = dict(identity, **corroborate(record, expected))
        records[platform] = dict(record, materials=identity.get('materials'))
    native.check(set(records) == set(image.PLATFORMS) and len({f['image'] for f in facts.values()}) == 2,
                 'incomplete native pair')
    left, right = (json.loads(row['normal']['raw']) for row in records.values())
    native.check(left['Application'] == right['Application'] and left['Operator'] == right['Operator'],
                 'contradictory candidate contracts across platforms')
    return dict(context=expected, tree=tree, event=run['event'], workflow=workflow, approval=approval,
                run=explicit, material=qualification_scope.scope(), native=facts,
                recoveryApproval=recovery or None, recovery=recovery_evidence.evaluate(expected, records, recovery))


def behavior(approval, explicit):
    """Revalidate the original behavior without promoting it to an exact candidate claim."""
    reviewed, _ = hosted.approved(approval, 'qualification')
    source, workflow = reviewed['source'], reviewed['workflow']
    native.check(all(isinstance(sha, str) and re.fullmatch('[a-f0-9]{40}', sha)
                     for sha in (source, workflow)), 'producer identity')
    tag = 'v' + version.read_version_state().version
    prior, _ = public_bundle.resolve(tag)
    actual = image.run('git', 'rev-parse', 'HEAD')
    observed = dict(qualification_scope.scope(source), source=source)
    prepared = dict(qualification_scope.scope(), source=actual)
    status = qualification_scope.applicability(observed, prepared)
    native.check(image.run('git', 'rev-parse', '--verify', source + '^{commit}') == source, 'producer commit')
    native.check(status != 'refresh-required' and reviewed['transition'] == 'replacement'
                 and reviewed['target'] == tag, 'refresh required for the selected transition')
    run = hosted.run_metadata(*locator(explicit))
    native.check(run['head_sha'] == workflow, 'reviewed controller revision')
    tree = hosted.source_approval(approval, source, workflow, tag, prior['tag'], 'replacement', run['created_at'])
    native.check(tree == image.run('git', 'rev-parse', source + '^{tree}'), 'original producer tree')
    expected = context(source, tag, prior, 'replacement')
    results = {}
    for record, identity in hosted.pair(run, source, tree, workflow, approval):
        facts = corroborate(record, expected)
        results[record['platform']] = dict(identity, interrupted=facts['interrupted'], accepted=facts['accepted'])
    native.check(set(results) == set(image.PLATFORMS), 'behavioral pair')
    return dict(scope='behavior-only', original=expected, evaluated=actual, run=explicit, approval=approval,
                observations=results, pending='verify exact candidate and independent recovery separately')


def require(expected, bound=None):
    """Never substitute a different run, approval or recovery result on resume."""
    try:
        if bound is None:
            result = evaluate(expected, os.getenv('QUALIFICATION_APPROVAL'), os.getenv('QUALIFICATION_RUN'),
                              os.getenv('RECOVERY_APPROVAL'))
        else:
            result = evaluate(expected, bound['approval'], bound['run'], bound['recoveryApproval'])

        for claim, facts in result['recovery'].items():
            if 'blocked' in facts:
                raise version.ValidationError(claim + ' recovery blocked: ' + facts['blocked'])
        if bound is not None:
            native.check(result == bound, 'qualification changed, reconcile retained publication evidence')
        return result
    except (ValueError, KeyError, TypeError, AttributeError, IndexError, zipfile.BadZipFile) as error:
        raise version.ValidationError(f'malformed qualification evidence, reconcile before publication: {error}') from error


def revalidate(release):
    """Reacquire all mandatory claims before a dependent application operation."""
    prior = release['predecessor']
    if prior is None:
        native.check(version.parse_semver(release['tag'][1:]) <= public_bundle.MINIMUM_COMPOSE_VERSION,
                     'predecessor required for application qualification')
        return
    bound = release.get('qualificationEvidence')
    native.check(bound and isinstance(bound, dict), 'missing bound qualification')
    if os.getenv('GITHUB_ACTIONS') == 'true':
        decision = image.prepared(release['tag'], release['sourceRevision'])
        native.check(all(release.get(key) == value for key, value in decision.items()), 'trusted preparation')
    expected = context(release['sourceRevision'], release['tag'], prior, bound['context']['transition'])
    require(expected, bound)


def inspect_recovery(kind):
    """The separate recovery controller reads back the immutable upload before owner review."""
    env = os.environ
    native.check(image.run('git', 'rev-parse', 'HEAD') == env['GITHUB_WORKFLOW_SHA'] == env['GITHUB_SHA'],
                 'recovery controller checkout')
    run = hosted.number(env['GITHUB_RUN_ID'])
    attempt = hosted.number(env['GITHUB_RUN_ATTEMPT'])
    rows = hosted.listing(f'actions/runs/{run}/artifacts', 'artifacts')
    artifact = hosted.distinct(rows, f'recovery-{attempt}-{kind}')
    proof = hosted.download(artifact, kind + '.json')
    native.check(proof['platform'] == image.PLATFORM and proof['claim'] == kind, 'recovery platform or claim')
    inspect_receipts(proof)
    print(artifact['id'], artifact['digest'])


def inspect(arch):
    """Read candidate uploads as data on a clean controller host with no candidate execution."""
    env = os.environ
    workflow = env['GITHUB_WORKFLOW_SHA']
    native.check(image.run('git', 'rev-parse', 'HEAD') == workflow == env['GITHUB_SHA']
                 and image.PLATFORM == 'linux/' + arch, 'controller checkout or platform')
    run = hosted.api(f"actions/runs/{hosted.number(env['GITHUB_RUN_ID'])}/attempts/{hosted.number(env['GITHUB_RUN_ATTEMPT'])}")
    native.check(run['head_sha'] == workflow and run['path'] == '.github/workflows/qualification.yml'
                 and run['event'] == 'workflow_dispatch', 'controller execution')
    # In-progress run updated_at can predate completed dependencies.
    run['updated_at'] = datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')
    (record, identity), = hosted.pair(run, env['SOURCE'], env['TREE'], workflow,
                                      env['QUALIFICATION_APPROVAL'], inspecting=arch)
    native.check(record['transition'] == env['TRANSITION'] and record['decision']['tag'] == env['PREDECESSOR']
                 and record['qualificationRevision'] == env['SOURCE']
                 and 'v' + record['normal']['version'] == env['TARGET'], 'approved observation scope')
    native.manifest_of(record['normal'], record['platform'])
    if record['transition'] in ('replacement', 'planning'):
        inspect_journey(record)
    else:
        native.manifest_of(record['predecessor'], record['platform'])
    print(json.dumps(identity))


def main():
    """Run trusted source admission, native sealing or local non-publishing evaluation."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=('inspect-recovery', 'inspect', 'admit', 'seal', 'verify', 'public', 'behavior', 'acquire'))
    parser.add_argument('--path', type=Path)
    parser.add_argument('--arch')
    parser.add_argument('--replacement', action='store_true')
    parser.add_argument('--planning', action='store_true')
    parser.add_argument('--kind', choices=('external', 'b1'))
    args = parser.parse_args()
    if args.command == 'inspect-recovery':
        inspect_recovery(args.kind)
    elif args.command == 'inspect':
        inspect(args.arch)
    elif args.command == 'seal':
        seal(args.path, args.arch, args.replacement, args.planning)
    elif args.command == 'admit':
        env = os.environ
        native.check(env['GITHUB_REPOSITORY'] == hosted.REPOSITORY and env['GITHUB_REF'] == 'refs/heads/main'
                     and env['GITHUB_SHA'] == image.run('git', 'rev-parse', 'HEAD'), 'trusted workflow checkout')
        run = hosted.api(f"actions/runs/{hosted.number(env['GITHUB_RUN_ID'])}")
        tree = hosted.source_approval(env['QUALIFICATION_APPROVAL'], env['SOURCE'], env['GITHUB_SHA'],
                                      env['TARGET'], env['PREDECESSOR'], env['TRANSITION'],
                                      run['created_at'])
        with open(env['GITHUB_OUTPUT'], 'a') as output:
            print('tree=' + tree, file=output)
    elif args.command == 'behavior':
        native.check(not image.run('git', 'status', '--porcelain'), 'dirty candidate')
        print(json.dumps(behavior(os.environ['QUALIFICATION_APPROVAL'], os.environ['QUALIFICATION_RUN']), indent=2))
    elif args.command == 'public':
        receipt = json.loads(args.path.read_text(), object_pairs_hook=native.unique)
        decision = image.prepared(receipt['tag'], receipt['source'])
        native.check(all(receipt.get(k) == v for k, v in decision.items()), 'public preparation')
        public_bundle.admit(dict(decision, tag=receipt['tag'], sourceRevision=receipt['source']))
    else:
        release = image.identity(None, None)
        if args.command == 'acquire':
            prior, manifests = public_bundle.resolve(release['tag'])
            kind = caddy.requirements(release['version'], prior, manifests)
            expected = context(release['sourceRevision'], release['tag'], prior, kind)
            result = evaluate(expected, os.getenv('QUALIFICATION_APPROVAL'), os.getenv('QUALIFICATION_RUN'))
            public_bundle.recheck(release['tag'], prior)
            recovery_materials.acquire(result, args.path)
            return
        prior = caddy.preflight(release)
        image.require_vacant(release['tag'])
        public_bundle.recheck(release['tag'], prior)
        result = release['qualificationEvidence']
        print(json.dumps(result, indent=2))
        print(public_bundle.authorization(result))


if __name__ == '__main__':
    try:
        main()
    except (version.ValidationError, ValueError, TypeError, KeyError, zipfile.BadZipFile) as error:
        raise SystemExit(f'Qualification refused: {error}') from error
