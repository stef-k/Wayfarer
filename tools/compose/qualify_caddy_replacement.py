"""Disposable managed Caddy bridge and separate Planning promotion on native images.

Reuse the plain-host operator and managed TLS fixtures. The ACME endpoint is fixture
DNS/trust only; release payloads, command, mounts and named TLS stores stay intact.
No browser matrix, migration fault matrix, publication or production host is used.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import ssl
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from contextlib import contextmanager, ExitStack

import managed_evidence as evidence
from public_lifecycle_evidence import parse_plan
from managed_exclusion import controlled_refusal

from qualify_ctl import Journey, QUALIFICATION_PROXY_LABEL, run
from qualify import Stack, assert_tls_transition
from qualify_update import active_history, trip_dispatch_floor

from qualify_ingress_inputs import caddy, exact_pair, image, prepare
import qualify_web_lifecycle as lifecycle


class ManagedJourney(Journey):
    """The established plain root-host fixture with a real managed proxy and a private fixture ACME issuer."""
    def prepare_managed(self, old, target, client, promotion=False):
        """Mount both bundles and prepare the private CA for one independent managed project."""
        self.old = self.directory / 'old-input'
        self.target = self.directory / 'target-input'
        shutil.copytree(old, self.old)
        shutil.copytree(target, self.target)
        self.prepare_public(faults=True)
        # Preserve published ingress while preventing either fixture proxy from contacting public ACME.
        self.iptables = ([] if os.geteuid() == 0 else ['sudo', '-n']) + ['iptables']
        self.egress_rules = []
        for peer in ('172.30.69.3', '172.30.69.4'):
            rule = ['DOCKER-USER', '-s', peer, '!', '-d', '172.30.69.0/24', '-j', 'REJECT']
            run(*self.iptables, '-I', *rule)
            self.egress_rules.append(rule)
        self.port = 443
        self.ca = 'qualification-acme-' + self.project
        # Prepare the issuer outside the installation namespace; old setup must still prove a fresh target.
        self.issuer_network = self.ca + '-edge'
        run('docker', 'network', 'create', '--internal', '--label',
            QUALIFICATION_PROXY_LABEL + '=' + self.project, self.issuer_network)
        authority = self.directory / 'acme.Caddyfile'
        self.host('tee', str(authority), data='''{
 skip_install_trust
}
acme-v02.api.letsencrypt.org {
 log
 tls internal
 @directory path /directory
 rewrite @directory /acme/local/directory
 acme_server {
  lifetime 24h
  challenges tls-alpn-01
 }
}
''')
        stores = []
        for role in ('data', 'config'):
            name = self.ca + '-' + role
            run('docker', 'volume', 'create', '--label', QUALIFICATION_PROXY_LABEL + '=' + self.project, name)
            stores.extend(['-v', name + ':/' + role])
        run('docker', 'run', '-d', '--name', self.ca, '--network', self.issuer_network,
            '--network-alias', 'acme-v02.api.letsencrypt.org',
            '--label', QUALIFICATION_PROXY_LABEL + '=' + self.project,
            '-v', str(authority) + ':/etc/caddy/Caddyfile:ro', *stores, 'caddy@' + caddy.POLICY['targetCaddy'])
        for _ in range(60):
            if run('docker', 'cp', self.ca + ':/data/caddy/pki/authorities/local/root.crt', str(client / 'ca.crt'), check=False).returncode == 0:
                break
            time.sleep(0.5)
        root = (client / 'ca.crt').read_text()
        self.trusted_ca = self.directory / 'ca.crt'
        self.host('tee', str(self.trusted_ca), data=root)
        for kind in ('source', 'target'):
            digest = caddy.POLICY[kind + 'Caddy']
            run('docker', 'pull', 'caddy@' + digest)
            roots = run('docker', 'run', '--rm', '--entrypoint', 'cat', 'caddy@' + digest, '/etc/ssl/certs/ca-certificates.crt').stdout
            self.host('tee', str(self.directory / (kind + '-trust.pem')), data=roots + root)
        # Validate routing, directory URLs and trust before any release proxy can execute.
        directory = json.loads(run('docker', 'run', '--rm', '--network', self.issuer_network,
            '-v', str(self.directory / 'source-trust.pem') + ':/etc/ssl/certs/ca-certificates.crt:ro',
            '--entrypoint', 'wget', 'caddy@' + caddy.POLICY['sourceCaddy'], '-qO-',
            'https://acme-v02.api.letsencrypt.org/directory').stdout)
        for endpoint in ('newNonce', 'newAccount', 'newOrder'):
            assert directory[endpoint].startswith('https://acme-v02.api.letsencrypt.org/acme/local/')
        self.ingress = Stack(client, '', '', acme=True)
        self.ingress.port = 443
        # Only adapt the existing fixture's Compose return type; TLS evidence remains its established owner.
        self.ingress.compose = lambda *args: subprocess.CompletedProcess(args, 0, self.compose(*args))
        self.install_adapter(promotion)

    def install_adapter(self, promotion=False):
        """Inject fixture DNS/CA before Caddy starts and lose exactly one target-start acknowledgement."""
        directory, project, ca = map(shlex.quote, (str(self.directory), self.project, self.ca))
        target_proxy = f'test "$image" = "caddy@{caddy.POLICY["targetCaddy"]}"'
        if promotion:
            target_proxy += (
                ' && test "$(/usr/bin/docker exec "$proxy" wget -qO- '
                'https://wayfarer.example.org/.well-known/wayfarer-trip-dispatch)" = wayfarer-trip-dispatch-5-planning')
        self.helper_label = 'wayfarer.qualification-invocation=' + uuid.uuid4().hex
        wrapper = f'''#!/bin/sh
set -eu
fixture={directory}
project={project}
ca={ca}
# Retain fixed stages and outcomes only. Do not copy Docker operands or error streams.
umask 077
stage=
case " $* " in
 *" start wayfarer-release-restore-"*) stage=helper-start ;;
 *" wait wayfarer-release-restore-"*) stage=helper-wait ;;
 *" create caddy "|*" create "*" caddy "|*" up "*" caddy "|*" start "*) stage=docker-command ;;
esac
if test -n "$stage"; then
 trap 'result=$?; printf "exitCode=%s stage=%s\\n" "$result" "$stage" >> "$fixture/proxy-command.log" || :; exit "$result"' 0
fi
wait_proxy() {{
 stage=https-readiness
 count=0
 until /usr/bin/docker exec "$1" wget -O /dev/null https://wayfarer.example.org/health/ready >/dev/null 2>/dev/null; do
  count=$((count+1)); test "$count" -lt 60; sleep 0.5
 done
}}
# The old operator uses up, which would execute Caddy before injection. Create it stopped instead.
initial_up=false
case " $* " in
 *" up "*" caddy ")
  initial_up=true
  remaining=$#
  while test "$remaining" -gt 0; do
   argument=$1; shift; remaining=$((remaining-1))
   case "$argument" in
    up) argument=create ;;
    -d|--wait) continue ;;
    --wait-timeout) shift; remaining=$((remaining-1)); continue ;;
   esac
   set -- "$@" "$argument"
  done ;;
esac
# Installation mutations follow genuine fresh-target admission. Attach the ready issuer before any proxy executes.
case " $* " in
 *" compose "*" up "*|*" compose "*" create "*|*" compose "*" run "*)
  stage=fixture-edge
  network="${{project}}_edge"
  if ! /usr/bin/docker network inspect "$network" >/dev/null 2>&1; then
   /usr/bin/docker network create --subnet 172.30.69.0/24 --gateway 172.30.69.1 \
    --label "com.docker.compose.project=$project" --label com.docker.compose.network=edge "$network" >/dev/null
   /usr/bin/docker network connect --ip 172.30.69.4 --alias acme-v02.api.letsencrypt.org "$network" "$ca"
  fi
  stage=docker-command ;;
esac
# Bind only ephemeral release probes created through this invocation's adapter.
case "$*" in
 "--host unix:///var/run/docker.sock create --name wayfarer-release-restore-"*)
  shift 3
  set -- --host unix:///var/run/docker.sock create --label {self.helper_label} "$@" ;;
esac
# This adapter changes fixture trust and DNS, never release bytes or observed mounts.
/usr/bin/docker "$@"
case " $* " in
 *" create caddy "|*" create "*" caddy ")
  proxy=$(/usr/bin/docker ps -aq --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.service=caddy)
  test -n "$proxy"
  if ! test -e "$fixture/primed-$proxy"; then
   stage=fixture-dns
   network="${{project}}_edge"
   /usr/bin/docker network disconnect "$network" "$proxy"
   /usr/bin/docker network connect --ip 172.30.69.3 --alias wayfarer.example.org "$network" "$proxy"
   image=$(/usr/bin/docker inspect --format '{{{{.Config.Image}}}}' "$proxy")
   trust=source
   test "$image" != "caddy@{caddy.POLICY['targetCaddy']}" || trust=target
   stage=fixture-trust
   /usr/bin/docker cp "$fixture/$trust-trust.pem" "$proxy:/etc/ssl/certs/ca-certificates.crt"
   touch "$fixture/primed-$proxy"
  fi
  if "$initial_up"; then
   stage=initial-proxy-start
   /usr/bin/docker start "$proxy" >/dev/null
   wait_proxy "$proxy"
  fi ;;
esac
case " $* " in
 *" start "*)
  for proxy; do :; done
  image=$(/usr/bin/docker inspect --format '{{{{.Config.Image}}}}' "$proxy")
  case "$image" in caddy@*) wait_proxy "$proxy" ;; esac
  if test "$(cat "$fixture/failure" 2>/dev/null || true)" = target-proxy &&
     {target_proxy}; then
   touch "$fixture/failure.ready"
   stage=target-acknowledgement-fault
   while ! test -e "$fixture/failure.go"; do sleep 0.1; done
   exit 137
  fi ;;
esac
'''
        self.host('tee', str(self.directory / 'docker-test'), data=wrapper)

    def cleanup(self):
        """Remove only this fixture's forwarding rules, preserving a primary resource-cleanup failure."""
        failed = False
        if hasattr(self, 'helper_label'):
            try:
                helpers = run('docker', 'ps', '-aq', '--no-trunc', '--filter',
                              'label=' + self.helper_label, timeout=10).stdout.split()
                if helpers:
                    run('docker', 'rm', '-f', *helpers, timeout=60)
            except Exception:
                failed = True
        try:
            self.cleanup_project(self.project, timeout=60)
        except Exception:
            failed = True
        for rule in reversed(getattr(self, 'egress_rules', [])):
            try:
                run(*self.iptables, '-D', *rule, timeout=10)
            except Exception:
                failed = True
        self.host('sh', '-ec', f'chown -R {os.getuid()}:{os.getgid()} {self.directory}; chmod 700 {self.directory}',
                  timeout=30)
        if failed:
            raise RuntimeError('Fixture cleanup incomplete')

    def curl(self, path, *args):
        """Use the managed fixture CA and the existing real-login helper."""
        return self.ingress.curl(path, *args).stdout

    def receipt(self, kind, operation=None):
        """Read product intent or its terminal archive; no test writes receipt authority."""
        name = evidence.history(kind, operation) if operation is not None else kind + '.json'
        state, receipt = evidence.protected(self, name)
        if state != 'valid':
            raise RuntimeError('Required managed receipt unavailable')
        return receipt

    def bind_joined(self, joined):
        """Only the production RestorePlan hash can authorize the original joined plan."""
        inspector = Path(__file__).resolve().parents[1] / 'release/inspection'
        self.summary['joinedPlanVerified'] = False
        run('dotnet', 'run', '--project', str(inspector), '--', '--joined-plan-only',
            data=json.dumps(dict(joinedRestoreReceipt=joined)), timeout=120)
        self.plans['joined'] = evidence.Selection(joined['Plan'], joined['PlanHash'])
        self.summary['joinedPlanVerified'] = True

    def check_update(self, role, receipt):
        """Bind the first held archive and require the selected update at each earlier observation."""
        selected = self.plans[role]
        if selected.held is None:
            selected.held = evidence.recovery_identity(receipt)
        row = evidence.describe(('valid', receipt), 'update', role, self.plans)
        self.summary.setdefault('updateChecks', []).append(row)
        if row['state'] != 'valid':
            raise RuntimeError('Selected update receipt disagrees')

    def plan_transition(self, promotion):
        """Prepare exact owner-bound plans with the new executable, leaving the old installed operator untouched."""
        option = '--promote-planning' if promotion else '--replace-release'
        output = self.ctl('update', option, '--bundle', str(self.target), '--plan').stdout
        return parse_plan(output)

    def verify_predecessor_refusals(self, plan, digest, source_proxy):
        """The genuine v4 binary refuses promotion without changing managed ingress."""
        policy = str(self.install / 'trip-dispatch-v4.Caddyfile')
        assert any(mount['Type'] == 'bind' and mount['Source'] == policy and
                   mount['Destination'] == '/etc/caddy/Caddyfile' and not mount['RW']
                   for mount in source_proxy['mounts']), 'Managed v4 policy bind missing'
        floor = trip_dispatch_floor(self, 4, None)
        owner = self.executable
        self.executable = self.old / 'wayfarerctl'
        try:
            for expected, args in [(2, ('update', '--promote-planning', '--bundle', str(self.target), '--plan')),
                                   (2, ('dispatch', 'update', '--promote-planning', '--bundle', str(self.target), '--plan')),
                                   (1, ('update', '--accept-plan', digest))]:
                result = self.ctl(*args, check=False)
                assert result.returncode == expected, 'Unexpected predecessor result'
            self.host('test', '!', '-e', str(self.install / 'recovery-control/update.json'))
            assert plan['Current']['Release'] != plan['OperatorOwner']
            # The v4 well-known endpoint is only served by the external policy.
            observed = self.proxy_facts()
            changed = [key for key, value in source_proxy.items() if observed[key] != value]
            assert not changed, f'Refused promotion changed managed ingress ({", ".join(changed)})'
            assert trip_dispatch_floor(self, 4, None) == floor, 'Refused promotion changed the dispatch floor'
            assert self.curl('/health/ready') == 'ready', 'Managed predecessor lost HTTPS readiness'
        finally:
            self.executable = owner

    def verify_planning_mode(self, mode, owner):
        """Corroborate the durable owner and prove the live proxy still denies a legacy first send."""
        assert self.curl('/.well-known/wayfarer-trip-dispatch') == 'wayfarer-trip-dispatch-5-' + mode
        target = '00000000-0000-0000-0000-000000000000'
        response = self.curl(f'/api/trips/{target}/editor/planning/segment/{target}', '--no-fail',
                             '-X', 'PATCH', '-H', 'X-Wayfarer-Trip-Dispatch: 4',
                             '-H', 'X-Wayfarer-Verified-Trip-Ingress: 5', '-w', '\n%{http_code}')
        body, status = response.rsplit('\n', 1)
        assert status == '409' and json.loads(body) == dict(status=409, code='trip-write-upgrade-required')
        return trip_dispatch_floor(self, 5, owner)

    def interrupt_proxy_start(self, digest, planning_owner):
        """Observe the exposed ingress while the child process withholds its start acknowledgement."""
        self.host('tee', str(self.directory / 'failure'), data='target-proxy')
        with ThreadPoolExecutor(max_workers=1) as executor:
            pending = executor.submit(self.ctl, 'update', '--accept-plan', digest, check=False)
            try:
                self.host('timeout', '600', 'sh', '-ec', 'while ! test -e "$1"; do sleep 0.1; done',
                          'ready', str(self.directory / 'failure.ready'))
                self.summary['faultMs'] = self.elapsed()
                tls = self.ingress.tls_facts()
                proxy = self.proxy_facts()
                floor = self.verify_planning_mode('planning', planning_owner) if planning_owner else None
            finally:
                self.host('touch', str(self.directory / 'failure.go'))
            failed = pending.result(timeout=180)
        assert failed.returncode != 0
        return tls, proxy, floor

    def verify_persisted_leaf(self, before):
        """Compare the first persisted PEM certificate with the independently served DER leaf."""
        path = next(name for name in before['certificate'] if name.endswith('.crt'))
        chain = self.host('docker', 'exec', self.project + '-caddy-1', 'cat', path).stdout
        assert hashlib.sha256(chain.encode()).hexdigest() == before['certificate'][path]
        leaf = ssl.PEM_cert_to_DER_cert(chain.split('-----END CERTIFICATE-----')[0] + '-----END CERTIFICATE-----')
        assert hashlib.sha256(leaf).hexdigest() == before['leaf']['fingerprint']

    def proxy_facts(self):
        """Retain actual native payload, configuration and mounts without exposing TLS keys or credentials."""
        proxy = json.loads(self.host('docker', 'inspect', self.project + '-caddy-1').stdout)[0]
        image_facts = json.loads(self.host('docker', 'image', 'inspect', proxy['Config']['Image']).stdout)[0]
        assert proxy['Image'] == image_facts['Id']
        # Docker reports the mount map in an unspecified order across inspections.
        mounts = sorted(proxy['Mounts'], key=lambda mount: mount['Destination'])
        return dict(containerId=proxy['Id'], startedAt=proxy['State']['StartedAt'],
                    reference=proxy['Config']['Image'], imageId=proxy['Image'],
                    platform=image_facts['Os'] + '/' + image_facts['Architecture'],
                    version=self.host('docker', 'exec', self.project + '-caddy-1', 'caddy', 'version').stdout.strip(),
                    mounts=mounts, labels=proxy['Config']['Labels'], command=proxy['Config']['Cmd'],
                    restart=proxy['HostConfig']['RestartPolicy'],
                    autosaveSha256=self.host('docker', 'exec', self.project + '-caddy-1', 'sha256sum', '/config/caddy/autosave.json').stdout.split()[0])

    def elapsed(self):
        """Relative monotonic time only."""
        return int((time.monotonic() - self.origin) * 1000)

    def command_outcome(self, args, started, result):
        """Discard operands and streams before propagating a command failure."""
        finished = self.elapsed()
        command = next((arg for arg in args if arg in ('setup', '--plan', '--accept-plan', '--restore',
                        '--resume', 'start', 'status', 'doctor', 'configure')), 'other')
        facts = evidence.outcome(result)
        record = dict(command=command, startMs=int((started - self.origin) * 1000), endMs=finished, result=facts)
        if command not in ('status', 'doctor'):
            self.primary = record
        if any(row['cleanupOnly'] or row['secondaryCleanup'] for row in facts['admission']):
            self.summary['helperCleanupUncertain'] = True
            self.summary.setdefault('helperFailure', record)
        if len(self.summary['commands']) < 64:
            self.summary['commands'].append(record)
        if result.returncode and args[0] == 'setup':
            self.summary['failureNetwork'] = evidence.observe(lambda: evidence.listener_counts(self))
            self.summary['failurePublication'] = evidence.observe(lambda: evidence.publication(self))

    def authenticate(self, cookie):
        """Measure the real authenticated round trip without retaining a cookie or response."""
        record = dict(startMs=self.elapsed(), passed=False)
        self.summary['authentication'].append(record)
        try:
            super().authenticate(cookie)
            record['passed'] = True
        finally:
            record['endMs'] = self.elapsed()

    def witnesses(self, checkpoint, delayed):
        """Reread the original bytes and Trip from the currently active generation."""
        comparison = self.summary[checkpoint] = {}
        comparison['upload'] = self.compose('exec', '-T', 'wayfarer', 'cat',
            '/var/lib/wayfarer/uploads/imports/caddy-qualification') == 'durable'
        if delayed:
            comparison['trip'] = lifecycle.trip_count(self, delayed[0]) == 1
        assert all(comparison.values()), 'Original fixture data differs'

    def setup_bundle(self, bundle):
        """Exercise managed setup with the selected exact operator and bundle."""
        self.summary['entryNetwork'] = evidence.observe(lambda: evidence.listener_counts(self))
        self.summary['entryPublication'] = evidence.observe(lambda: evidence.publication(self))
        self.setup_result = self.ctl('setup', '--bundle', str(bundle), '--hostname', 'wayfarer.example.org', '--project', self.project,
                                     '--edge-prefix', '172.30.69', '--mode', 'managed', '--password-stdin', data=self.password + '\n', check=False)
        if self.setup_result.returncode:
            raise RuntimeError('Exact bundle setup failed; see retained operator, proxy and fixture diagnostics.')

    def fresh(self):
        """Prove protected Create and receipt recovery after a fresh target setup."""
        self.executable = self.target / 'wayfarerctl'
        self.setup_bundle(self.target)
        installed = json.loads(self.host('cat', str(self.install / 'installation.json')).stdout)
        floor = self.verify_planning_mode('planning', installed['Release'])
        return dict(**lifecycle.fresh_create(self), floor=floor, proxy=self.proxy_facts(),
                    refusedPaths=lifecycle.proxy_refusals(self))

    def transition(self, promotion=False, delayed_cookie=None):
        """Exercise one lost target-start acknowledgement, exact-owner restore and forward acceptance."""
        self.setup_bundle(self.old)
        delayed = lifecycle.delayed_delete(self, delayed_cookie) if delayed_cookie else None
        # Reuse the recovery fixture's tiny uploads witness before inspecting its durable layout.
        self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
                     'mkdir -p /var/lib/wayfarer/uploads/imports; printf durable > /var/lib/wayfarer/uploads/imports/caddy-qualification')
        self.ctl('backup', 'configure', '--destination', str(self.directory / 'destination'),
                 '--payload', str(self.old / 'wayfarer-recovery'), '--retention', '4')
        before = self.ingress.tls_facts()
        self.verify_persisted_leaf(before)
        source_proxy = self.proxy_facts()
        registration = json.loads(self.host('docker', 'exec', self.project + '-caddy-1', 'cat',
            next(path for path in before['account'] if path.endswith('.json'))).stdout)
        assert registration['location'].startswith('https://acme-v02.api.letsencrypt.org/acme/local/account/')
        protocol = 3 if promotion else 2
        self.executable = self.target / 'wayfarerctl'
        plan, digest = self.plan_transition(promotion)
        self.plans['initial'] = evidence.Selection(plan, digest)
        assert plan['UpdateProtocol'] == protocol and plan['OperatorOwner'] == plan['Target']['Release']
        if promotion:
            self.verify_predecessor_refusals(plan, digest, source_proxy)
        after_target, target_proxy, floor = self.interrupt_proxy_start(digest, plan['OperatorOwner'] if promotion else None)
        interrupted = self.receipt('update')
        self.check_update('initial', interrupted)
        assert not interrupted['Resolved'] and interrupted.get('RestoreOperation') is None
        assert interrupted['Phase'] == 8 and interrupted['Plan']['OperatorOwner'] == plan['OperatorOwner']
        stopped = json.loads(self.host('docker', 'inspect', self.project + '-caddy-1').stdout)[0]
        assert not stopped['State']['Running'] and stopped['HostConfig']['RestartPolicy']['Name'] == 'no'
        assert_tls_transition(before, after_target)
        assert target_proxy['version'].startswith('v2.11.7')
        self.host('tee', str(self.directory / 'failure'), data='')
        self.executable = self.old / 'wayfarerctl'
        assert self.ctl('update', '--restore', plan['Operation'], check=False).returncode != 0
        if promotion:
            assert self.ctl('update', '--resume', plan['Operation'], check=False).returncode != 0
            assert self.receipt('update') == interrupted
        assert self.ctl('start', check=False).returncode != 0
        self.executable = self.target / 'wayfarerctl'
        self.ctl('dispatch', 'update', '--restore', plan['Operation'])
        restored = self.receipt('update', plan['Operation'])
        self.check_update('initial', restored)
        assert restored['RestoreAccepted'] and restored['Plan']['OperatorOwner'] == plan['OperatorOwner']
        joined = self.receipt('restore', restored['RestoreOperation'])
        self.bind_joined(joined)
        assert evidence.describe(('valid', joined), 'restore', 'joined', self.plans)['state'] == 'valid'
        assert joined['Plan']['Operation'] == restored['RestoreOperation'] and joined['Plan']['FromUpdate'] == plan['Operation']
        assert joined['Phase'] == 8 and restored['Phase'] == 8
        assert joined['Schema'] == protocol and joined['Plan']['OperatorOwner'] == plan['OperatorOwner']
        assert_tls_transition(after_target, self.ingress.tls_facts())
        recovered_proxy = self.proxy_facts()
        assert recovered_proxy['restart'] == source_proxy['restart']
        assert recovered_proxy['version'].startswith('v2.11.7' if promotion else 'v2.11.4')
        if promotion:
            assert self.verify_planning_mode('segment-only', plan['OperatorOwner']) == floor
        elif delayed:
            floor = self.verify_planning_mode('closed', plan['OperatorOwner'])
            delayed_result = lifecycle.restored_delete(self, delayed)
        replacement = caddy.REPLACEMENT in plan['TargetMigrations']
        if replacement:
            fallback = lifecycle.fallback_refusals(self)
        self.witnesses('afterRestore', delayed)
        self.ctl('dispatch', 'restore', '--resume', joined['Plan']['Operation'])
        self.ctl('dispatch', 'start')
        with tempfile.NamedTemporaryFile() as cookie:
            self.authenticate(cookie.name)
            next_plan, next_hash = self.plan_transition(promotion)
            self.plans['forward'] = evidence.Selection(next_plan, next_hash)
            assert next_plan['Operation'] != plan['Operation'] and next_plan['UpdateProtocol'] == protocol
            assert next_plan['OperatorOwner'] == plan['OperatorOwner']
            if self.probe:
                controlled_refusal(self, next_hash, self.probe)
            result = self.ctl('dispatch', 'update', '--accept-plan', next_hash)
            if self.probe:
                assert any(row['role'] == 'owner' and row['stage'] == 'accepted'
                           and row['authorization'] == 'completed' and row['lock'] == 'acquired'
                           for row in evidence.outcome(result)['admission'])
            accepted = self.receipt('update', next_plan['Operation'])
            self.check_update('forward', accepted)
            assert accepted.get('RestoreOperation') is None
            assert accepted['Phase'] == 9 and accepted['Plan'] == next_plan
            self.witnesses('afterForward', delayed)
            if self.probe:
                scheduler = run('docker', 'inspect', '--format', '{{.State.Running}}',
                                self.project + '-backup-scheduler-1', timeout=8)
                assert scheduler.stdout.strip() == 'true'
                self.summary['controlled'].update(acceptedPhase=9, schedulerRunning=True)
            assert_tls_transition(before, self.ingress.tls_facts())
            assert self.curl('/Admin/Users', '-b', cookie.name, '-o', '/dev/null', '-w', '%{http_code}') == '200'
            self.authenticate(cookie.name)
        accepted_proxy = self.proxy_facts()
        assert accepted_proxy['restart'] == source_proxy['restart']
        receipt = dict(targetOwner=plan['OperatorOwner'], recoveredOwner=joined['Plan']['OperatorOwner'],
                    interruptedOperation=plan['Operation'], acceptedOperation=next_plan['Operation'],
                    localAccount=registration['location'],
                    interruptedReceipt=interrupted, restoredReceipt=restored, joinedRestoreReceipt=joined, acceptedReceipt=accepted,
                    activeHistory=active_history(self), tls=before, sourceProxy=source_proxy,
                    targetProxy=target_proxy, recoveredProxy=recovered_proxy, acceptedProxy=accepted_proxy, result='passed')
        if replacement:
            receipt.update(fallbackWrites=fallback, **lifecycle.fresh_create(self))
        if promotion:
            assert self.verify_planning_mode('planning', plan['OperatorOwner']) == floor
            receipt.update(tripDispatchFloor=floor, observedModes=['planning', 'segment-only', 'planning'],
                           predecessorRefused=['plan', 'dispatch-plan', 'accept', 'resume', 'restore'])
        else:
            receipt.update(sourceCaddy=caddy.POLICY['sourceCaddy'], targetCaddy=caddy.POLICY['targetCaddy'],
                           tlsStateReadable=['2.11.4', '2.11.7'], tripDispatchFloor=floor,
                           delayedDelete=delayed_result,
                           refusedPaths=lifecycle.proxy_refusals(self))
        return receipt


@contextmanager
def temporary_fixture(prefix):
    """Propagate cleanup-only errors while retaining the first failure through directory disposal."""
    owned = tempfile.TemporaryDirectory(prefix=prefix)
    try:
        yield owned.name
    finally:
        failed = sys.exc_info()[0] is not None
        try:
            owned.cleanup()
        except Exception:
            if not failed:
                raise RuntimeError('Managed directory cleanup failed') from None


def qualify_journey(old, target, output, promotion=False, fresh=False, probe=None):
    """Separate the positive journey and controlled holder, including their retained summaries."""
    with ExitStack() as fixtures:
        directory = fixtures.enter_context(temporary_fixture('wayfarer-533-caddy-'))
        client = fixtures.enter_context(temporary_fixture('wayfarer-caddy-client-'))
        journey = ManagedJourney(directory, old / 'wayfarerctl', '')
        journey.started, journey.origin = int(time.time()), time.monotonic()
        journey.plans, journey.probe = {}, probe
        journey.primary = None
        journey.role = 'fresh' if fresh else 'controlled' if probe else 'planning' if promotion else 'replacement'
        journey.summary = dict(commands=[], authentication=[], holder='unknown')
        try:
            (Path(directory) / 'destination').mkdir()
            journey.prepare_managed(old, target, Path(client), promotion)
            if fresh:
                return journey.fresh()
            with tempfile.NamedTemporaryFile() as cookie:
                return journey.transition(promotion, None if promotion else cookie.name)
        finally:
            failed = sys.exc_info()[0] is not None
            try:
                evidence.finish(journey, output.parent / (output.stem + '-operations'),
                                'controlled.json' if probe else 'summary.json', failed, fixtures.close)
            except Exception:
                if not failed:
                    raise


def qualify(inputs, pair, output):
    """Bind fresh and bridge observations to the exact native candidate and predecessor identities."""
    old, target, boundaries = exact_pair(inputs, pair)
    promotion = pair == 'planning' or (pair == 'bridge' and inputs['transition'] == 'planning')
    if not promotion:
        fresh_output = output.with_stem('lifecycle-fresh')
        fresh = qualify_journey(target, target, fresh_output, fresh=True)
        fresh_output.write_text(json.dumps(dict(fresh, target=boundaries['target']), indent=2) + '\n')
    receipt = qualify_journey(old, target, output, promotion)
    assert receipt['targetOwner']['Fingerprint'] == boundaries['target']['fingerprint']
    assert receipt['targetOwner']['OperatorSha256'] == boundaries['target']['operatorSha256']
    receipt.update(normal=inputs['planningNormal' if pair == 'planning' else 'normal'], decision=inputs['decision'],
                   transition='planning' if promotion else inputs['transition'], execution=inputs['execution'],
                   platform=image.PLATFORM, sourceRevision=boundaries['target']['revision'],
                   qualification='disposable', predecessor=boundaries['predecessor'], target=boundaries['target'],
                   sourceFingerprint=boundaries['predecessor']['fingerprint'])
    if not promotion:
        receipt['fresh'] = fresh
    output.write_text(json.dumps(receipt, indent=2) + '\n')
    if not promotion:
        with temporary_fixture('wayfarer-lock-probe-') as directory:
            run('dotnet', 'publish', 'tools/compose/lock-probe', '-c', 'Release', '-r', image.RID,
                '--self-contained', 'true', '-o', directory)
            probe = Path(directory) / 'LockProbe'
            probe.chmod(0o555)
            qualify_journey(old, target, output, probe=probe)
    print(f'PASS disposable {pair} {boundaries["predecessor"]["version"]} -> {boundaries["target"]["version"]}', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=('prepare', 'qualify'))
    parser.add_argument('--replacement', action='store_true')
    parser.add_argument('--planning', action='store_true')
    parser.add_argument('--inputs', type=Path)
    parser.add_argument('--pair', choices=('bridge', 'planning', 'regression'), default='bridge')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if args.command == 'prepare':
        prepare(args.output.resolve(), args.planning, args.replacement)
    else:
        try:
            qualify(json.loads(args.inputs.read_text()), args.pair, args.output.resolve())
        except Exception:
            raise SystemExit('Managed qualification failed. Preserve available evidence and reconcile with the retained owner.') from None
