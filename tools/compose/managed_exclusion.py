"""One independent disposable replacement with a controlled recovery lock holder."""
from datetime import datetime, timezone
import json
import re
import os
import selectors
import time
import subprocess

from qualify_ctl import HOST, QUALIFICATION_PROXY_LABEL, run
from managed_evidence import outcome, recovery, terminal


def snapshot(journey):
    """Compare exact state in memory only. An unreadable observation cannot prove non-mutation."""
    control = journey.install / 'recovery-control'
    inode = journey.host('stat', '-c', '%d:%i', str(control / 'recovery.lock'), timeout=8).stdout
    installed = journey.host('cat', str(journey.install / 'installation.json'), timeout=8).stdout
    assert json.loads(installed)['Backup']['Enabled']
    facts = recovery(journey)
    assert terminal(facts, journey.plans, before_forward=True)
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


def acknowledge(stream, timeout=10):
    """Read exactly one short acknowledgement under a single monotonic deadline."""
    deadline = time.monotonic() + timeout
    expected = b'acquired\n'
    received = b''
    os.set_blocking(stream.fileno(), False)
    with selectors.DefaultSelector() as selector:
        selector.register(stream, selectors.EVENT_READ)
        while received != expected:
            remaining = deadline - time.monotonic()
            if remaining <= 0 or not selector.select(remaining):
                raise TimeoutError('Lock acknowledgement expired')
            chunk = os.read(stream.fileno(), len(expected) + 1)
            received += chunk
            if not chunk or not expected.startswith(received):
                raise RuntimeError('Invalid lock acknowledgement')


def owner_stopped(journey, owner, terminate):
    """Corroborate daemon state by exact name and fixture label even after client loss."""
    args = ('docker', 'ps', '-a', '--no-trunc', '--filter', 'name=^/' + owner + '$',
            '--filter', 'label=' + QUALIFICATION_PROXY_LABEL + '=' + journey.project,
            '--format', '{{.ID}} {{.State}}')
    state = run(*args, timeout=8).stdout.strip()
    if not state or re.fullmatch('[a-f0-9]{64} exited', state):
        return True
    if terminate and re.fullmatch('[a-f0-9]{64} [a-z]+', state):
        run('docker', 'rm', '-f', state.split()[0], timeout=8, check=False)
        return not run(*args, timeout=8).stdout.strip()
    return False


def release(process, journey, owner, evidence, timeout=15):
    """Never infer deliberate release from EOF, a dead client or a subsequent fixture sweep."""
    try:
        if 'acquiredMs' in evidence:
            process.stdin.write(b'release\n')
            process.stdin.flush()
            evidence['releaseRequestedMs'] = journey.elapsed()
            process.stdin.close()
            if process.wait(timeout=timeout) == 0 and owner_stopped(journey, owner, False):
                evidence.update(releasedMs=journey.elapsed(), clientReaped=True, ownerStopped=True)
                return True
    except Exception:
        pass
    finally:
        process.stdout.close()
    evidence['releaseUncertain'] = True
    for action in (process.terminate, process.kill):
        try:
            if process.poll() is None:
                action()
            process.wait(timeout=2)
            break
        except Exception:
            evidence['terminationFailed'] = True
    evidence['clientReaped'] = process.returncode is not None
    try:
        process.stdin.close()
    except OSError:
        evidence['disconnectFailed'] = True
    try:
        evidence['ownerStopped'] = owner_stopped(journey, owner, True)
    except Exception:
        evidence['ownerStopped'] = None
    return False


def controlled_refusal(journey, digest, probe):
    """Hold byte zero through one explicit refusal, then require acknowledged process exit."""
    control = journey.install / 'recovery-control'
    owner = journey.project + '-lock-owner'
    evidence = journey.summary['controlled'] = {}
    args = ['docker', 'run', '--rm', '-i', '--name', owner, '--network', 'none',
            '--label', QUALIFICATION_PROXY_LABEL + '=' + journey.project,
            '-v', str(control) + ':/control', '-v', str(probe) + ':/lock-probe:ro',
            HOST, '/lock-probe', 'controlled', '/control/recovery.lock']
    evidence['acquisition'] = 'launch'
    process = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    try:
        evidence['acquisition'] = 'unconfirmed'
        acknowledge(process.stdout)
        evidence['acquisition'] = 'confirmed'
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
            confirmed = release(process, journey, owner, evidence)
        except Exception:
            confirmed = False
            evidence['releaseUncertain'] = True
        if not confirmed and 'contention' in evidence:
            raise RuntimeError('Controlled release unconfirmed') from None
