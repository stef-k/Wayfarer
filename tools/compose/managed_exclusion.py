"""One independent disposable replacement with a controlled recovery lock holder."""
from datetime import datetime, timezone
import json
import re
import selectors
import subprocess

from qualify_ctl import HOST, QUALIFICATION_PROXY_LABEL, run
from managed_evidence import outcome, recovery


def snapshot(journey):
    """Compare exact state in memory only. An unreadable observation cannot prove non-mutation."""
    control = journey.install / 'recovery-control'
    inode = journey.host('stat', '-c', '%d:%i', str(control / 'recovery.lock'), timeout=8).stdout
    installed = journey.host('cat', str(journey.install / 'installation.json'), timeout=8).stdout
    assert json.loads(installed)['Backup']['Enabled']
    facts = recovery(journey)
    assert all(facts[key]['state'] == 'missing' for key in ('update', 'restore', 'forward', 'updateMarker', 'restoreMarker'))
    assert facts['reservation'] == 'missing'
    assert facts['initial']['restoreAccepted'] and facts['initial']['phase'] == 8
    assert facts['joined']['phase'] == 8 and facts['links']
    assert all(all(link.values()) for link in facts['links'])
    services = []
    for service in ('wayfarer', 'db', 'caddy', 'backup-scheduler'):
        state = run('docker', 'inspect', '--format',
                    '{{.State.Running}} {{.Id}} {{.State.StartedAt}} {{.HostConfig.RestartPolicy.Name}}',
                    journey.project + '-' + service + '-1', timeout=8).stdout
        assert state.startswith('true ')
        services.append(state)
    return inode, installed, facts, services


def scheduler_refusal(journey, probe, installed):
    """Call the scheduler owner under the controlled holder with no database or destination access."""
    generation = json.loads(installed)['Backup']['Generation']
    assert re.fullmatch('[a-f0-9]{64}', generation)
    config = journey.install / 'recovery-generations' / generation / 'worker.json'
    control = journey.install / 'recovery-control'
    tick = run('docker', 'run', '--rm', '--network', 'none', '--user', '1654:1654',
               '--label', QUALIFICATION_PROXY_LABEL + '=' + journey.project,
               '-v', str(config) + ':/config/worker.json:ro', '-v', str(control) + ':/control:ro',
               '-v', str(control / 'recovery.lock') + ':/control/recovery.lock',
               '-v', str(probe) + ':/lock-probe:ro', HOST, '/lock-probe',
               'scheduler-tick', datetime.now(timezone.utc).isoformat(), check=False, timeout=20)
    assert tick.returncode == 1 and re.match(r'Recovery lock contention code=(11|13)\.', tick.stdout)
    return journey.elapsed()


def controlled_refusal(journey, digest, probe):
    """Hold byte zero through one explicit refusal, then require acknowledged process exit."""
    control = journey.install / 'recovery-control'
    owner = journey.project + '-lock-owner'
    evidence = journey.summary['controlled'] = {}
    args = ['docker', 'run', '--rm', '-i', '--name', owner, '--network', 'none',
            '--label', QUALIFICATION_PROXY_LABEL + '=' + journey.project,
            '-v', str(control) + ':/control', '-v', str(probe) + ':/lock-probe:ro',
            HOST, '/lock-probe', '/control/recovery.lock']
    process = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    try:
        with selectors.DefaultSelector() as selector:
            selector.register(process.stdout, selectors.EVENT_READ)
            assert selector.select(10) and process.stdout.readline(128) == b'acquired\n'
        evidence['acquiredMs'] = journey.elapsed()
        before = snapshot(journey)
        assert before[0] == run('docker', 'exec', owner, 'stat', '-c', '%d:%i',
                               '/control/recovery.lock', timeout=8).stdout
        other = run('docker', 'exec', owner, '/lock-probe', 'readonly-byte', '/control/recovery.lock',
                    check=False, timeout=8)
        assert other.returncode == 1 and other.stdout.startswith('Recovery lock fcntl-failed code=9.')
        evidence['readOnlyDescriptorErrno'] = 9
        evidence['schedulerProbeContendedMs'] = scheduler_refusal(journey, probe, before[1])
        result = journey.ctl('dispatch', 'update', '--accept-plan', digest, check=False)
        assert result.returncode == 1
        assert any(row['role'] == 'owner' and row['stage'] == 'recovery-lock'
                   and row['lock'] == 'contention' and row['errno'] in (11, 13) and row['authorization'] == 'before-save'
                   for row in outcome(result)['admission'])
        evidence['acceptanceContendedMs'] = journey.elapsed()
        assert process.poll() is None and snapshot(journey) == before
        evidence.update(unchanged=True, schedulingEnabled=True, joinedPreserved=True, contention=True)
    finally:
        try:
            process.communicate(b'release\n', timeout=15)
            assert process.returncode == 0
            evidence['releasedMs'] = journey.elapsed()
        except Exception:
            evidence['releaseUncertain'] = True
            if process.poll() is None:
                process.terminate()
            if 'contention' in evidence:
                raise RuntimeError('Controlled release unconfirmed') from None
