"""Focused negative proof for #749's ACME identities and joined browser observations."""
import copy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import time
from uuid import uuid4
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import managed_evidence as evidence
import managed_exclusion as exclusion
import qualify_ctl
from qualify import BUNDLE, Stack, managed_config, assert_tls_transition
from qualify_caddy_replacement import ManagedJourney, caddy


def tls_facts():
    """Only non-secret storage hashes and validated leaf identities are evidence."""
    return {'account': {'/data/caddy/acme/ca/users/default/default.json': 'a' * 64,
                        '/data/caddy/acme/ca/users/default/default.key': 'b' * 64},
            'certificate': {'/data/caddy/certificates/ca/wayfarer.example.org.crt': 'c' * 64},
            'volumes': {'/data': 'project_caddy-data', '/config': 'project_caddy-config'},
            'leaf': {'fingerprint': 'd' * 64, 'serial': '01', 'notAfter': 'Oct  3 15:00:00 2026 GMT'}}


class ManagedIngressTests(unittest.TestCase):
    """Prove failure-closed joins without repeating issuer or product endpoint matrices."""
    def test_disposable_bridge_and_planning_substitution(self):
        """Intercept compilation and native CLI output while measuring actual before/after files."""
        import hashlib
        import qualify_ingress_inputs as inputs
        from native_evidence import bundle

        def publish(command, **kwargs):
            """Supply only the disposable build output."""
            if command[0] == 'dotnet':
                operator = Path(command[-1])
                operator.mkdir()
                (operator / 'wayfarerctl').write_bytes(b'disposable')

        def cli(*command):
            """Identify which executable was inspected after the manifest write."""
            if command[0] == 'git':
                return
            return Mock(stdout=json.dumps(dict(Fingerprint=Path(command[0]).read_text())))

        for prior in ('1.9.22', '1.9.23'):
            with self.subTest(prior=prior), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                old, target = root / 'old', root / 'target'
                for path, number in ((old, prior), (target, '1.9.24')):
                    path.mkdir()
                    for name in bundle.PAYLOADS:
                        (path / name).parent.mkdir(exist_ok=True, parents=True)
                        (path / name).write_bytes(b'normal')
                    manifest = dict(SourceRevision='head', Status='candidate', Version=number, Platform='linux/amd64',
                                    Sources=[], Operator=dict(Fingerprint='disposable'),
                                    Files=[dict(Path='wayfarerctl', Sha256=bundle.digest(path / 'wayfarerctl'))])
                    (path / 'release.json').write_text(json.dumps(manifest))
                with patch.object(inputs, 'run', cli), patch.object(subprocess, 'run', publish), \
                        patch.object(inputs.public_bundle, 'boundary', return_value=dict(Version=prior)):
                    normal = inputs.bundle_facts(target)
                    result = inputs.bind_candidate(old, target, 'head', root / 'retained')
                self.assertEqual(normal['fingerprint'], 'normal')
                self.assertEqual(json.loads(normal['raw'])['Sources'], [])
                self.assertEqual(result['fingerprint'], 'disposable')
                self.assertEqual(result['raw'], (root / 'retained').read_text())
                self.assertEqual(result['operatorSha256'], hashlib.sha256(b'disposable').hexdigest())
                self.assertEqual(json.loads(result['raw'])['Files'][0]['Sha256'], result['operatorSha256'])
                self.assertEqual(json.loads(result['raw'])['Sources'], [dict(Version=prior)])

    def test_failed_proxy_command_retains_only_stage_and_exact_exit(self):
        """The missing hosted setup failure must remain diagnosable after disposable cleanup."""
        with tempfile.TemporaryDirectory() as directory:
            journey = ManagedJourney.__new__(ManagedJourney)
            journey.directory, journey.project, journey.ca = Path(directory), 'fixture-project', 'fixture-acme'
            journey.host = Mock()
            journey.install_adapter()
            wrapper = journey.host.call_args.kwargs['data']
            docker = Path(directory) / 'docker'
            docker.write_text('#!/bin/sh\ncase "$1" in network) echo true; exit 0 ;; esac\necho "synthetic Docker failure" >&2\nexit 42\n')
            docker.chmod(0o755)
            script = Path(directory) / 'adapter'
            script.write_text(wrapper.replace('/usr/bin/docker', str(docker)))
            command = ['--host', 'unix:///var/run/docker.sock', 'compose', '--project-name', journey.project,
                       'up', '-d', '--wait', '--wait-timeout', '180', 'caddy']
            result = subprocess.run(['sh', str(script), *command], input='protected-stdin-MUST-NOT-APPEAR',
                                    text=True, capture_output=True)
            self.assertEqual(result.returncode, 42)
            log = (Path(directory) / 'proxy-command.log').read_text()
            self.assertNotIn(journey.project, log)
            self.assertIn('exitCode=42 stage=docker-command', log)
            self.assertNotIn('synthetic Docker failure', log)
            self.assertNotIn('protected-stdin', log)

    def test_initial_up_primes_stopped_proxy_before_first_execution(self):
        """Execute the old operator's command and retain create, DNS/trust, start and verified HTTPS order."""
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory)
            journey = ManagedJourney.__new__(ManagedJourney)
            journey.directory, journey.project, journey.ca = fixture, 'fixture-project', 'fixture-acme'
            journey.host = Mock()
            journey.install_adapter()
            docker = fixture / 'docker'
            docker.write_text(f'''#!/bin/sh
printf '%s\\n' "$*" >> '{fixture}/calls'
case "$1" in
 network)
  case "$2" in
   inspect) test -e '{fixture}/network' || exit 1; echo true ;;
   create) touch '{fixture}/network' ;;
  esac ;;
 ps) echo proxy ;;
 inspect) echo caddy@source ;;
 start) test -e '{fixture}/primed-proxy' ;;
esac
''')
            docker.chmod(0o755)
            script = fixture / 'adapter'
            script.write_text(journey.host.call_args.kwargs['data'].replace('/usr/bin/docker', str(docker)))
            result = subprocess.run(['sh', str(script), 'compose', '--project-name', journey.project,
                                     'up', '-d', '--wait', '--wait-timeout', '180', 'caddy'], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            calls = (fixture / 'calls').read_text().splitlines()
            self.assertIn('compose --project-name fixture-project create caddy', calls)
            self.assertLess(next(i for i, call in enumerate(calls) if call.startswith('network create --subnet ')),
                            calls.index('compose --project-name fixture-project create caddy'))
            self.assertIn('network connect --ip 172.30.69.4 --alias acme-v02.api.letsencrypt.org fixture-project_edge fixture-acme', calls)
            self.assertLess(next(i for i, call in enumerate(calls) if call.startswith('network connect ')),
                            next(i for i, call in enumerate(calls) if call.startswith('cp ')))
            self.assertLess(next(i for i, call in enumerate(calls) if call.startswith('cp ')), calls.index('start proxy'))
            self.assertIn('exec proxy wget -O /dev/null https://wayfarer.example.org/health/ready', calls)
            self.assertFalse(any(call.startswith('restart ') or ' up ' in call for call in calls))

    def test_bounded_operator_streams_and_lost_completion(self):
        """Saturate both pipes and retain the actual exit despite bad encoding and a late diagnostic."""
        script = """
import sys
for _ in range(40):
    sys.stdout.buffer.write(b'x' * 65536)
    sys.stderr.buffer.write(b'y' * 65536)
sys.stderr.buffer.write(b'\\xff\\nListener bind TCP IPv4 wildcard port=80 code=98 conflict.')
sys.exit(17)
"""
        result = qualify_ctl.run(sys.executable, '-c', script, timeout=5, check=False)
        self.assertEqual(17, result.returncode)
        self.assertTrue(result.truncated)
        self.assertEqual('conflict', evidence.outcome(result)['listener']['category'])
        with self.assertRaises(qualify_ctl.CommandUnavailable) as timeout:
            qualify_ctl.run(sys.executable, '-c', 'import signal; signal.pause()', timeout=.2)
        self.assertIsNone(timeout.exception.result.returncode)
        self.assertEqual('timeout', timeout.exception.result.completion)

    def test_admission_at_stderr_boundary(self):
        """Keep contiguous lines but never combine fragments separated by discarded bytes."""
        line = ('Update admission role=owner stage=helper-wait authorization=before-save '
                'lock=unobserved errno=0 helperExit=unknown secondaryCleanup=True exit=17')
        # Align the second fragment with byte zero of the disjoint tail.
        for offset, gap in ((0, 0), (40, 0), (40, 3)):
            with self.subTest(offset=offset, gap=gap):
                padding = qualify_ctl.STDERR_TAIL_LIMIT - len(line[offset:]) - 1 if gap else 0
                script = (f'import sys; line={line!r}; '
                          f'print("x"*{qualify_ctl.STREAM_LIMIT - offset}, file=sys.stderr); '
                          f'print(line[:{offset}]+"x"*{gap}+line[{offset}:], file=sys.stderr); '
                          f'sys.stderr.write("y"*{padding}); sys.exit(17)')
                result = qualify_ctl.run(sys.executable, '-c', script, timeout=5, check=False)
                facts = evidence.outcome(result)
                self.assertEqual(17, facts['exit'])
                self.assertTrue(facts['truncated'])
                self.assertEqual([] if gap else ['helper-wait'], [row['stage'] for row in facts['admission']])

    def test_partial_holder_response_cannot_block_release(self):
        """A child waiting for release after an incomplete line cannot extend acquisition."""
        with subprocess.Popen([sys.executable, '-c', 'print("acq",end="",flush=True);input()'],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
            try:
                with self.assertRaises(TimeoutError):
                    exclusion.acknowledge(process.stdout, .25)
            finally:
                facts = {}
                with patch.object(exclusion, 'owner_stopped', return_value=True):
                    self.assertFalse(exclusion.release(process, Mock(), 'fixture', facts))
                self.assertTrue(facts['clientReaped'])
                self.assertNotIn('releasedMs', facts)

    def test_checked_failure_preserves_exit_and_only_private_bounded_projections(self):
        """Pass hostile streams, Docker data and malformed receipts through real collection and file writing."""
        secret = 'fixture-private-value'
        with tempfile.TemporaryDirectory() as directory:
            journey = ManagedJourney.__new__(ManagedJourney)
            journey.directory = journey.install = journey.executable = journey.plugin = Path(directory)
            journey.trusted_ca = journey.directory
            journey.socket = journey.docker_volumes = journey.password = secret
            journey.project = journey.ca = journey.helper_label = secret
            journey.plans, journey.summary = {}, dict(commands=[])
            journey.origin, journey.started = time.monotonic(), int(time.time())
            journey.cleanup = Mock(side_effect=RuntimeError(secret))

            def hostile(args, **kwargs):
                """Replace only the child process, leaving the checked wrapper and evidence owners intact."""
                if 'events' in args:
                    return subprocess.CompletedProcess(args, 0, '1700000000000000000 oom  ' + secret, secret)
                if '--accept-plan' in args:
                    line = 'Update admission role=owner stage=helper-wait authorization=before-save '
                    line += 'lock=unobserved errno=0 helperExit=unknown secondaryCleanup=True exit=17'
                    return subprocess.CompletedProcess(args, 17, secret, secret + '\n' + line)
                return subprocess.CompletedProcess(args, 0, secret, secret)

            def fail():
                try:
                    journey.ctl('dispatch', 'update', '--accept-plan', secret)
                finally:
                    evidence.finish(journey, Path(directory), 'summary.json', True)

            with patch('qualify_ctl.capture', side_effect=hostile):
                with self.assertRaisesRegex(RuntimeError, 'exit=17') as raised:
                    fail()
                path = Path(directory) / 'summary.json'
                self.assertEqual(path.stat().st_mode & 0o777, 0o600)
                facts = json.loads(path.read_text())
                self.assertEqual(facts['cleanup'], 'failed')
                self.assertEqual(facts['commands'][0]['result']['admission'][0]['stage'], 'helper-wait')
                self.assertEqual(facts['recovery']['update']['state'], 'invalid')
                self.assertEqual(facts['services'][0]['service'], 'other')
                with patch.object(evidence, 'write_summary', side_effect=OSError(secret)), \
                     patch.object(evidence, 'protected', side_effect=OSError(secret)):
                    with self.assertRaisesRegex(RuntimeError, 'exit=17'):
                        fail()
                with self.assertRaisesRegex(RuntimeError, 'cleanup failed'):
                    evidence.finish(journey, Path(directory), 'other.json', False)
                self.assertEqual(journey.cleanup.call_count, 3)
                journey.cleanup = Mock()
                journey.summary = dict(commands=[])
                line = ('Update admission role=owner stage=accepted authorization=completed lock=acquired '
                        'errno=0 helperExit=0 secondaryCleanup=False cleanupOnly=True exit=0')
                journey.command_outcome(('update', '--accept-plan'), time.monotonic(),
                                        subprocess.CompletedProcess([], 0, '', line))
                with self.assertRaisesRegex(RuntimeError, 'Helper cleanup unconfirmed'):
                    evidence.finish(journey, Path(directory), 'helper.json', False)
                self.assertTrue(json.loads((Path(directory) / 'helper.json').read_text())['journeyFailed'])
                retained = ''.join(item.read_text() for item in Path(directory).iterdir())
                self.assertNotIn(secret, retained + str(raised.exception))

    def test_joined_history_coexists_with_distinct_forward_and_unreadable_copy(self):
        """Do not resolve the forward update from prior history, or infer absence on a failed read."""
        owner = dict(Name='fixture', OperatorVersion='1.9.24', Fingerprint='fixture', OperatorSha256='fixture')
        initial, joined, forward = [str(uuid4()) for _ in range(3)]
        plan = dict(Operation=initial, OperatorOwner=owner, UpdateProtocol=2, Current={'deployment': True})
        next_plan = dict(plan, Operation=forward)
        restore = dict(Operation=joined, FromUpdate=initial, OperatorOwner=owner, Target=plan['Current'],
                       Archive=str(uuid4()), ArchiveSha256='d' * 64)
        prior = dict(Schema=2, Plan=plan, Phase=8, WritesPossible=True, Resolved=True, RestoreAccepted=True,
                     RestoreOperation=joined, RecoveryArchive=restore['Archive'], RecoverySha256=restore['ArchiveSha256'],
                     RecoveryName='prior', MigrationPossible=True, PlanHash='a' * 64,
                     NewConfiguration=json.dumps(dict(Backup=dict(Generation='a' * 64))))
        current = dict(Schema=2, Plan=next_plan, Phase=0, WritesPossible=False, Resolved=False,
                       MigrationPossible=False, RestoreAccepted=False, PlanHash='b' * 64)
        files = {'update.json': current, evidence.history('update', initial): prior,
                 evidence.history('restore', joined): dict(Schema=2, Plan=restore, Phase=8, WritesPossible=True, PlanHash='c' * 64)}
        journey = Mock(plans=dict(initial=evidence.Selection(copy.deepcopy(plan), 'a' * 64, evidence.recovery_identity(prior)),
                                  forward=evidence.Selection(copy.deepcopy(next_plan), 'b' * 64)))

        def read(_, name):
            if name == 'restore.json':
                raise PermissionError()
            return ('valid', files[name]) if name in files else ('missing', None)

        with patch.object(evidence, 'protected', side_effect=read):
            facts = evidence.recovery(journey)
            self.assertTrue(facts['initial']['restoreAccepted'])
            self.assertTrue(all(facts['links'][0].values()))
            self.assertEqual(facts['update']['role'], 'forward')
            self.assertFalse(facts['update']['resolved'])
            self.assertEqual(facts['restore']['state'], 'unreadable')
            accepted = dict(current, Phase=9, Resolved=True, WritesPossible=True, MigrationPossible=True,
                            RecoveryArchive=str(uuid4()), RecoverySha256='e' * 64, RecoveryName='forward',
                            NewConfiguration=json.dumps(dict(Backup=dict(Generation='b' * 64))))
            files[evidence.history('update', forward)] = accepted
            restore['FromUpdate'] = forward
            facts = evidence.recovery(journey)
            self.assertFalse(facts['links'][0]['fromUpdate'])
            self.assertFalse(facts['forward']['activeAgrees'])

            # Compare a fresh final observation to the independently selected plans.
            del files['update.json']
            restore['FromUpdate'] = initial
            journey.plans['joined'] = evidence.Selection(copy.deepcopy(restore), 'c' * 64)
            journey.plans['forward'].held = evidence.recovery_identity(accepted)
            joined_receipt = files[evidence.history('restore', joined)]
            with patch.object(evidence, 'read', side_effect=lambda _, name:
                    ('valid', files[name]) if name in files else ('missing', None)):
                self.assertTrue(evidence.terminal(evidence.recovery(journey), journey.plans))
                for receipt, key, wrong in ((accepted, 'PlanHash', prior['PlanHash']), (prior, 'PlanHash', None),
                                            (plan, 'UpdateProtocol', 2.0), (accepted, 'RecoveryArchive', None),
                                            (joined_receipt, 'PlanHash', accepted['PlanHash'])):
                    with self.subTest(key=key), patch.dict(receipt, {key: wrong}):
                        self.assertFalse(evidence.terminal(evidence.recovery(journey), journey.plans))
                accepted.update(Phase=10, WritesPossible=False, MigrationPossible=False)
                self.assertFalse(evidence.terminal(evidence.recovery(journey), journey.plans))
                del files[evidence.history('update', forward)]
                self.assertTrue(evidence.terminal(evidence.recovery(journey), journey.plans, before_forward=True))
                del joined_receipt['PlanHash']
                self.assertFalse(evidence.terminal(evidence.recovery(journey), journey.plans, before_forward=True))
                joined_receipt['PlanHash'] = 'c' * 64
                prior['Schema'] = plan['UpdateProtocol'] = files[evidence.history('restore', joined)]['Schema'] = 3
                self.assertFalse(evidence.terminal(evidence.recovery(journey), journey.plans, before_forward=True))

    def test_both_checkpoints_reject_changed_trip_or_upload(self):
        """Fresh creation must never stand in for the original witnesses."""
        journey = ManagedJourney.__new__(ManagedJourney)
        journey.summary = {}
        journey.compose = Mock(return_value='durable')
        with patch('qualify_web_lifecycle.trip_count', return_value=1) as count:
            journey.witnesses('afterRestore', ('original',))
            journey.witnesses('afterForward', ('original',))
            count.assert_called_with(journey, 'original')
            self.assertEqual(count.call_count, 2)
            journey.compose.return_value = 'changed'
            with self.assertRaises(AssertionError):
                journey.witnesses('afterForward', ('original',))
            journey.compose.return_value = 'durable'
            count.return_value = 0
            with self.assertRaises(AssertionError):
                journey.witnesses('afterRestore', ('original',))

    def test_planning_fault_requires_the_capable_proxy_on_the_shared_image(self):
        """The v4 source and restored fallback share the target image and keep their acknowledgements."""
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory)
            journey = ManagedJourney.__new__(ManagedJourney)
            journey.directory, journey.project, journey.ca = fixture, 'fixture-project', 'fixture-acme'
            journey.host = Mock()
            journey.install_adapter(promotion=True)
            docker = fixture / 'docker'
            docker.write_text(f'''#!/bin/sh
case "$1" in
 inspect)
  case "$4" in migration) echo wayfarer@helper ;; *) echo caddy@{caddy.POLICY['targetCaddy']} ;; esac ;;
 exec)
  printf '%s\n' "$*" >> '{fixture}/requests'
  case "$*" in
   *wayfarer-trip-dispatch)
    case "$2" in
     planning) echo wayfarer-trip-dispatch-5-planning ;;
     fallback) echo wayfarer-trip-dispatch-5-segment-only ;;
     *) echo wayfarer-trip-dispatch-v4 ;;
    esac ;;
  esac ;;
esac
''')
            docker.chmod(0o755)
            script = fixture / 'adapter'
            script.write_text(journey.host.call_args.kwargs['data'].replace('/usr/bin/docker', str(docker)))
            (fixture / 'failure').write_text('target-proxy')
            (fixture / 'failure.go').touch()
            for container, expected in [('migration', 0), ('v4', 0), ('fallback', 0), ('planning', 137)]:
                with self.subTest(container=container):
                    result = subprocess.run(['sh', str(script), 'start', container], capture_output=True, text=True)
                    self.assertEqual(result.returncode, expected, result.stderr)
                    self.assertEqual((fixture / 'failure.ready').exists(), container == 'planning')
            self.assertNotIn('migration', (fixture / 'requests').read_text())

    def test_automatic_acme_retains_shipped_site(self):
        """Only a global fixture preamble changes the client certificate issuer seam."""
        site = (BUNDLE / 'caddy/Caddyfile').read_text()
        config = managed_config(site)
        self.assertTrue(config.endswith(site))
        self.assertIn('acme_ca https://acme.example.org/acme/local/directory', config)
        self.assertIn('acme_ca_root /etc/caddy/fixture-root.crt', config)
        self.assertNotIn('tls internal', config)
        self.assertNotIn('tls ', config)
        self.assertNotIn('local_certs', config)

    def test_replacement_requires_unchanged_account_certificate_and_volumes(self):
        """Changing any persisted owner or the served leaf must reject replacement proof."""
        before = tls_facts()
        assert_tls_transition(before, copy.deepcopy(before))
        for key in ('account', 'certificate', 'volumes', 'leaf'):
            with self.subTest(key=key):
                changed = copy.deepcopy(before)
                changed[key][next(iter(changed[key]))] = 'changed'
                with self.assertRaises(AssertionError):
                    assert_tls_transition(before, changed)

    def test_renewal_requires_new_served_and_persisted_leaf_with_same_owner(self):
        """A restarted server, unchanged leaf or new account cannot count as renewal."""
        before = tls_facts()
        after = copy.deepcopy(before)
        after['leaf'].update(fingerprint='e' * 64, serial='02', notAfter='Oct  3 15:01:00 2026 GMT')
        after['certificate'][next(iter(after['certificate']))] = 'f' * 64
        # Storage can be sampled just before renewal and the live handshake just after it.
        stack = Stack('/tmp/unused', 'app', 'db')
        stack.tls_facts = Mock(side_effect=[{**before, 'leaf': after['leaf']}, after])
        with patch('qualify.time.sleep'):
            self.assertEqual(stack.renewal(before), after)
        for key in ('account', 'volumes', 'certificate', 'leaf'):
            with self.subTest(key=key):
                invalid = copy.deepcopy(after)
                invalid[key] = copy.deepcopy(before[key]) if key in ('certificate', 'leaf') else {}
                with self.assertRaises(AssertionError):
                    assert_tls_transition(before, invalid, renewal=True)
        for key in ('fingerprint', 'serial', 'notAfter'):
            with self.subTest(key=key):
                invalid = copy.deepcopy(after)
                invalid['leaf'][key] = before['leaf'][key]
                with self.assertRaises(AssertionError):
                    assert_tls_transition(before, invalid, renewal=True)

    def test_bearer_is_stdin_only_and_result_does_not_retain_it(self):
        """Even a response carrying unexpected secret fields is projected to the location ID."""
        secret = 'synthetic-bearer-MUST-NOT-APPEAR'
        stack = Stack('/tmp/unused', 'app', 'db')
        stack.sql = Mock(side_effect=['0', '42', '1'])
        stack.container = Mock(return_value='fixture-container')
        response = Mock(returncode=0, stdout=json.dumps({'location': {'id': 42}, 'token': secret}))
        stack.curl = Mock(return_value=response)
        with patch('qualify.run', return_value=Mock(stdout='', stderr='')):
            result = stack.check_in(secret, 1)
        self.assertEqual(result, {'locationId': 42, 'status': 200})
        args, kwargs = stack.curl.call_args
        self.assertNotIn(secret, json.dumps(args))
        self.assertEqual(kwargs['data'], f'Authorization: Bearer {secret}\n')
        self.assertNotIn(secret, json.dumps(result))

    def test_joined_browser_evidence_requires_canonical_routes_and_reconnect_update(self):
        """Run the browser helper's real projection, including negative joins, without Chromium."""
        helper = Path(__file__).resolve().parents[1] / 'managed_ingress.mjs'
        script = """
            import { validateObservation } from './tools/compose/managed_ingress.mjs';
            const facts = JSON.parse(await new Promise(resolve => {
                let text = ''; process.stdin.on('data', data => text += data);
                process.stdin.on('end', () => resolve(text));
            }));
            const result = facts.map(value => {
                try { return validateObservation(value, 'https://wayfarer.example.org', 'compose-admin'); }
                catch { return null; }
            });
            console.log(JSON.stringify(result));
        """
        good = {'embedUrl': 'https://wayfarer.example.org/Public/Users/Timeline/compose-admin/embed',
                'fullViewPath': '/Public/Users/Timeline/compose-admin', 'leaflet': True,
                'tile': {'path': '/Public/tiles/2/1/1.png', 'status': 200}, 'connections': 2,
                'first': {'connection': 1, 'locationId': 42, 'sse': True, 'refresh': True},
                'second': {'connection': 2, 'locationId': 43, 'sse': True, 'refresh': True},
                'token': 'not-retained'}
        cases = [good]
        for key, value in [('embedUrl', 'https://wayfarer.example.org/fixture'),
                           ('fullViewPath', '/fixture'), ('leaflet', False),
                           ('tile', {'path': '/fixture.png', 'status': 200}), ('connections', 1)]:
            cases.append({**copy.deepcopy(good), key: value})
        for value in [{'connection': 1}, {'sse': False}, {'refresh': False}, {'locationId': 42}]:
            invalid = copy.deepcopy(good)
            invalid['second'].update(value)
            cases.append(invalid)
        result = subprocess.run(['node', '--input-type=module', '-e', script],
                                cwd=helper.parents[2], input=json.dumps(cases),
                                capture_output=True, text=True, check=True)
        observations = json.loads(result.stdout)
        self.assertIsNotNone(observations[0])
        self.assertNotIn('token', observations[0])
        self.assertTrue(all(value is None for value in observations[1:]))


if __name__ == '__main__':
    unittest.main()
