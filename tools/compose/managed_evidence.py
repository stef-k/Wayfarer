"""Bounded observations for disposable managed journeys. No observation authorizes mutation."""
from collections import Counter
import json
import os
import re
import time
import sys
from uuid import UUID

from qualify_ctl import run

STAGES = set("""selection launch wait child-result setup setup-lock installation docker unresolved-update
unresolved-restore plan plan-owner executable-owner stale-inputs source backup image-contract image-inspect
image-compare helper-create helper-start helper-wait helper-exit helper-logs helper-compare helper-cleanup
runtime bundle receipt recovery-lock reservation archive initial-save execution revalidate fencing writers
capacity capture capture-binding held-recovery migration activation accepted""".split())
LOCKS = {'unobserved', 'unavailable', 'acquired', 'unsafe-parent', 'unsafe-identity', 'open-denied',
         'open-failed', 'contention', 'fcntl-failed'}


def observe(action):
    """Observation failure is distinct from an absent product file."""
    try:
        return action()
    except Exception:
        return {'state': 'unobserved'}


def outcome(result):
    """Project complete fixed operator lines before a checked command can throw."""
    facts = dict(exit=result.returncode, admission=[], completion=getattr(result, 'completion', 'completed'),
                 truncated=getattr(result, 'truncated', False))
    for line in result.stderr.splitlines():
        match = re.search(r'Listener (construct|bind|dispose) (TCP|UDP) IPv4 (wildcard|loopback) '
                          r'port=(\d{1,5}) code=(-?\d{1,10}) (conflict|denied|resources|unsupported|unknown)\.', line)
        if match and 'listener' not in facts:
            operation, transport, scope, port, code, category = match.groups()
            facts['listener'] = dict(operation=operation, transport=transport, family=4, scope=scope,
                                     port=int(port), code=int(code), category=category)
        match = re.fullmatch(r'Update admission role=(parent|owner) stage=([a-z-]+) '
                             r'authorization=(before-save|unconfirmed|completed|unknown) lock=([a-z-]+) '
                             r'errno=(\d{1,5}) helperExit=(unknown|-?\d{1,10}) secondaryCleanup=(True|False)'
                             r'(?: cleanupOnly=(True|False))? exit=(-?\d{1,10})', line)
        if match and len(facts['admission']) < 4:
            role, stage, auth, lock, errno, helper, cleanup, only, code = match.groups()
            facts['admission'].append(dict(role=role, stage=stage if stage in STAGES else 'unknown',
                authorization=auth, lock=lock if lock in LOCKS else 'unknown', secondaryCleanup=cleanup == 'True',
                cleanupOnly=only == 'True', errno=int(errno), helperExit=None if helper == "unknown" else int(helper), exit=int(code)))
    return facts


def listener_counts(journey):
    """Runner and operator share host networking. Include non-listening and IPv6 wildcard overlaps."""
    counts = Counter()
    for table in ('tcp', 'udp', 'tcp6', 'udp6'):
        with open('/proc/net/' + table) as stream:
            next(stream)
            for index, row in enumerate(stream):
                if index >= 65536:
                    raise ValueError()
                fields = row.split()
                address, port = fields[1].split(':')
                port = int(port, 16)
                if port in (80, 443) and re.fullmatch('[0-9A-F]{2}', fields[3]):
                    scope = 'wildcard' if int(address, 16) == 0 else 'specific'
                    counts[f'{table}-{port}-{scope}-{fields[3]}'] += 1
    # Same image, flags, namespace and credentials as the operator container.
    status = journey.host('sh', '-ec', "grep '^CapEff:' /proc/self/status; cat /proc/sys/net/ipv4/ip_unprivileged_port_start",
                          timeout=8).stdout.split()
    return dict(counts=dict(counts), bindService=bool(int(status[1], 16) & 1024), threshold=int(status[2]))


def unique(pairs):
    """Duplicate JSON keys cannot supply unambiguous evidence."""
    data = dict(pairs)
    if len(data) != len(pairs):
        raise ValueError()
    return data


def protected(journey, name):
    """Read only expected root-owned regular fixture files through the plain host."""
    if not name:
        return 'unobserved', None
    limit = 2048 if name == 'host-operation.json' else 1048576
    if name.startswith(('restore-history/', 'restore.json')):
        limit = 262144
    script = '''
        export LC_ALL=C
        attributes() {
            info=$(stat -c '%u:%g:%a:%h' "$1" 2>&1) || {
                case "$info" in *"No such file or directory") exit 2 ;; *) exit 4 ;; esac
            }
        }
        test ! -L "${1%/*}" && test ! -L "$1" || exit 3
        cd "$1" || exit 4
        attributes .
        test "${info%:*}" = 0:0:755 || exit 3
        case "$2" in
          */*) parent=${2%/*}
               attributes "$parent"
               test ! -L "$parent" && test -d "$parent" && test "${info%:*}" = 0:0:700 || exit 3 ;;
        esac
        attributes "$2"
        test ! -L "$2" && test -f "$2" && test "$info" = "$3" || exit 3
        bytes=$(stat -c %s "$2") || exit 4
        test "$bytes" -lt "$4" || exit 3
        head -c "$4" "$2" || exit 4
    '''
    mode = '0:1654:640:1' if name == 'host-operation.json' else '0:0:600:1'
    result = journey.host('sh', '-c', script, 'read', str(journey.install / 'recovery-control'),
                          name, mode, str(limit + 1), check=False, timeout=8)
    if result.returncode:
        return {2: 'missing', 3: 'invalid'}.get(result.returncode, 'unreadable'), None
    try:
        if getattr(result, 'invalid_stdout', False) or len(result.stdout.encode()) > limit:
            raise ValueError()
        if name.endswith('-in-progress'):
            return 'valid', str(UUID(result.stdout))
        value = json.loads(result.stdout, object_pairs_hook=unique)
        if not isinstance(value, dict):
            raise ValueError()
        if name == 'host-operation.json':
            if value['Schema'] != 1 or type(value['Quiesced']) is not bool or not all(
                    isinstance(value[key], str) and value[key] for key in ('Token', 'Container')):
                raise ValueError()
        return 'valid', value
    except (ValueError, KeyError, TypeError, RecursionError):
        return 'invalid', None


def read(journey, name):
    """Bound a failed host invocation independently from the other evidence reads."""
    try:
        return protected(journey, name)
    except Exception:
        return 'unreadable', None


def history(kind, operation):
    """Only UUIDs can select a history file."""
    try:
        return f'{kind}-history/{UUID(operation).hex}.json' if operation else None
    except (ValueError, TypeError, AttributeError):
        return None


def describe(value, kind, expected, plans):
    """Keep local comparisons only, including terminal and restored dispositions."""
    state, data = value
    if state != 'valid':
        return dict(state=state)
    try:
        plan, phase, schema = data['Plan'], data['Phase'], data['Schema']
        update = kind == 'update'
        final = 9 if update else 8
        operation = str(UUID(plan['Operation']))
        owner = plan['OperatorOwner']
        if not isinstance(owner, dict) or not all(isinstance(owner[key], str) and owner[key]
                for key in ('Name', 'Fingerprint', 'OperatorVersion', 'OperatorSha256')):
            raise ValueError()
        if type(phase) != int or not 0 <= phase <= final + 1 or type(schema) != int or schema not in (1, 2, 3):
            raise ValueError()
        link = data.get('RestoreOperation') if update else plan.get('FromUpdate')
        if link is not None:
            UUID(link)
        role = next((key for key, item in plans.items() if operation == item['Operation']), 'other')
        reference = plans.get(expected or role, plans.get('initial'))
        restored = data['RestoreAccepted'] if update else False
        if type(restored) != bool or type(data['WritesPossible']) != bool:
            raise ValueError()
        resolved = phase >= final or restored
        consistent = data['WritesPossible'] == (7 <= phase <= final)
        if expected and reference:
            consistent &= operation == reference['Operation'] and owner == reference['OperatorOwner']
        plan_match = plan == reference if reference and (update or 'FromUpdate' in reference) else None
        if expected and plan_match is False:
            consistent = False
        if update:
            consistent &= schema == plan['UpdateProtocol'] and data['Resolved'] is resolved
            consistent &= not restored or (link is not None and 3 <= phase < final)
        return dict(state='valid' if consistent else 'contradictory', role=role,
                    operationMatch=operation == reference['Operation'] if reference else None,
                    ownerMatch=owner == reference['OperatorOwner'] if reference else None,
                    planMatch=plan_match, linked=link is not None,
                    protocol=schema, phase=phase, writesPossible=data['WritesPossible'], resolved=resolved,
                    restoreAccepted=restored if update else None)
    except (TypeError, AttributeError, ValueError, KeyError):
        return dict(state='invalid')


def recovery(journey):
    """Preserve both copies and link each observed restore to its original update independently."""
    plans = journey.plans.copy()
    files = {kind: read(journey, kind + '.json') for kind in ('update', 'restore')}
    for role in ('initial', 'forward'):
        files[role] = read(journey, history('update', plans.get(role, {}).get('Operation')))
    result = {}
    for key in ('update', 'initial', 'forward'):
        result[key] = describe(files[key], 'update', None if key == 'update' else key, plans)
    # A new active forward operation must never hide the prior join.
    for source in ('initial', 'update'):
        if result[source].get('role') == 'initial' and files[source][1].get('RestoreOperation'):
            plans.setdefault('joined', dict(Operation=files[source][1]['RestoreOperation'],
                                            OperatorOwner=plans['initial']['OperatorOwner']))
    files['joined'] = read(journey, history('restore', plans.get('joined', {}).get('Operation')))
    for key in ('restore', 'joined'):
        result[key] = describe(files[key], 'restore', 'joined', plans)
    for role in ('initial', 'forward', 'joined'):
        active = 'restore' if role == 'joined' else 'update'
        if result[active].get('role') == role and files[role][1]:
            result[role]['activeAgrees'] = files[role][1] == files[active][1]
    result['links'] = []
    for source in ('initial', 'update'):
        if result[source].get('role') != 'initial':
            continue
        update = files[source][1]
        for target in ('joined', 'restore'):
            if 'phase' not in result[target]:
                continue
            restore = files[target][1]
            plan = restore['Plan']
            result['links'].append(dict(source=source, target=target,
                toRestore=update.get('RestoreOperation') == plan['Operation'],
                fromUpdate=plan.get('FromUpdate') == update['Plan']['Operation'],
                owner=plan['OperatorOwner'] == update['Plan']['OperatorOwner'],
                protocol=restore['Schema'] == update['Schema'],
                terminal=update['RestoreAccepted'] == (restore['Phase'] == 8),
                archive=bool(plan.get('Archive')) and plan['Archive'] == update.get('RecoveryArchive')
                        and bool(plan.get('ArchiveSha256')) and plan['ArchiveSha256'] == update.get('RecoverySha256'),
                deployment=bool(plan.get('Target')) and plan['Target'] == update['Plan'].get('Current')))
    for kind in ('update', 'restore'):
        state, marker = read(journey, kind + '-in-progress')
        result[kind + 'Marker'] = dict(state=state, activeMatch=marker == files[kind][1]['Plan']['Operation']
            if marker and 'phase' in result[kind] else None)
    result['reservation'] = read(journey, 'host-operation.json')[0]
    return result


def terminal(facts, plans, *, before_forward=False):
    """Both snapshots and completion require the selected journey, including an empty control plane."""
    absent = ('update', 'restore', 'updateMarker', 'restoreMarker')
    if any(facts.get(key, {}).get('state') != 'missing' for key in absent) or facts.get('reservation') != 'missing':
        return False
    protocol = plans['initial']['UpdateProtocol']
    if protocol not in (2, 3) or plans['forward']['UpdateProtocol'] != protocol:
        return False
    expected = {'initial': 8, 'joined': 8}
    if before_forward:
        if facts['forward']['state'] != 'missing':
            return False
    else:
        expected['forward'] = 9
    for role, phase in expected.items():
        row = facts[role]
        if row.get('state') != 'valid' or row['role'] != role or row['phase'] != phase:
            return False
        if not (row['planMatch'] and row['operationMatch'] and row['ownerMatch'] and row['resolved']
                and row['writesPossible'] and row['protocol'] == protocol and row['linked'] == (role != 'forward')):
            return False
    return (facts['initial']['restoreAccepted'] and len(facts['links']) == 1
            and all(facts['links'][0].values()))


def docker_events(journey, label):
    """Docker retains a finite event window. Absence of events cannot identify a lock holder."""
    events = run('docker', 'events', '--since', str(journey.started), '--until', str(int(time.time())),
                 '--filter', 'type=container', '--filter', 'label=' + label, '--format',
                 '{{.TimeNano}} {{.Action}} {{index .Actor.Attributes "exitCode"}} {{index .Actor.Attributes "com.docker.compose.service"}}',
                 timeout=8)
    rows = []
    for line in events.stdout.splitlines()[-256:]:
        match = re.fullmatch(r'(\d{19}) (start|die|oom|health_status: (?:unhealthy|healthy|starting)) (\d{0,3}) (.*)', line)
        if match:
            timestamp, event, code, service = match.groups()
            rows.append(dict(ms=int(timestamp) // 1000000 - journey.started * 1000, event=event,
                             exit=int(code) if code else None,
                             service=service if service in ('wayfarer', 'db', 'caddy', 'backup-scheduler') else 'other'))
    return rows


def publication(journey):
    """Count only fixture-owned published host bindings, never collect their addresses."""
    counts = Counter()
    for name in (journey.ca, journey.project + '-caddy-1'):
        result = run('docker', 'inspect', '--format',
                     '{{range $port,$bindings := .HostConfig.PortBindings}}{{range $bindings}}{{println $port .HostPort}}{{end}}{{end}}',
                     name, timeout=8, check=False)
        if result.returncode:
            counts['unavailable'] += 1
        for line in result.stdout.splitlines()[:128]:
            if re.fullmatch(r'(80/tcp|443/tcp|443/udp) (80|443)', line):
                counts[line] += 1
    return dict(counts)


def write_summary(directory, name, summary):
    """Create one private bounded artifact, refusing to follow or overwrite an earlier observation."""
    content = json.dumps(summary, allow_nan=False).encode()
    if len(content) > 262144:
        raise ValueError()
    directory.mkdir(mode=0o700, exist_ok=True)
    if directory.is_symlink() or directory.stat().st_mode & 0o077:
        raise ValueError()
    with os.fdopen(os.open(directory / name, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), 'wb') as stream:
        stream.write(content)


def adapter(journey):
    """A successful Docker start is separate from the wait command and actual container exit."""
    log = journey.host('tail', '-c', '16384', str(journey.directory / 'proxy-command.log'), timeout=8)
    stages = []
    for line in log.stdout.splitlines()[-256:]:
        match = re.fullmatch(r'exitCode=(\d{1,3}) stage=(helper-start|helper-wait|docker-command|'
                             'fixture-edge|fixture-dns|fixture-trust|initial-proxy-start|https-readiness|'
                             'target-acknowledgement-fault)', line)
        if match:
            stages.append(dict(stage=match[2], exit=int(match[1])))
    return stages


def finish(journey, directory, name, failed, close_fixtures=None):
    """Collect before removal. Neither a fallback nor cleanup can supersede an earlier failure."""
    summary = journey.summary
    summary['fixture'] = getattr(journey, 'role', 'unknown')
    primary = getattr(journey, 'primary', None)
    try:
        summary['recovery'] = observe(lambda: recovery(journey))
        summary['adapter'] = observe(lambda: adapter(journey))
        summary['publication'] = observe(lambda: publication(journey))
        summary['services'] = observe(lambda: docker_events(journey, 'com.docker.compose.project=' + journey.project))
        summary['helpers'] = observe(lambda: docker_events(journey, journey.helper_label))
        if failed:
            for command in ('status', 'doctor'):
                summary[command] = observe(lambda: outcome(journey.ctl(command, check=False, timeout=12)))
    finally:
        try:
            journey.cleanup()
            summary['cleanup'] = 'completed'
        except Exception:
            summary['cleanup'] = 'failed'
        if close_fixtures:
            try:
                close_fixtures()
            except Exception:
                summary['cleanup'] = 'failed'
    valid = not journey.plans or observe(lambda: terminal(summary['recovery'], journey.plans)) is True
    summary['terminalVerified'] = valid if journey.plans else None
    unresolved = summary.get('helperCleanupUncertain', False)
    summary['journeyFailed'] = failed or unresolved or not valid or summary['cleanup'] == 'failed'
    try:
        write_summary(directory, name, summary)
    except Exception:
        summary['journeyFailed'] = True
        fallback = dict(state='unavailable', fixture=summary['fixture'], journeyFailed=True,
                        primary=primary, cleanup=summary['cleanup'], helperFailure=summary.get('helperFailure'),
                        terminalVerified=summary['terminalVerified'],
                        statusObserved='exit' in summary.get('status', {}),
                        doctorObserved='exit' in summary.get('doctor', {}),
                        recoveryObserved='initial' in summary['recovery'],
                        adapterObserved=isinstance(summary['adapter'], list))
        controlled = summary.get('controlled', {})
        if controlled:
            fallback.update(acquired='acquiredMs' in controlled, released='releasedMs' in controlled,
                            releaseUncertain=controlled.get('releaseUncertain', False))
        try:
            write_summary(directory, 'unavailable-' + name, fallback)
            retained = True
        except Exception:
            retained = False
        observe(lambda: print('Managed summary unavailable', fallback, 'fallbackRetained', retained, file=sys.stderr))
        if not failed and summary['cleanup'] != 'failed':
            raise RuntimeError('Required managed observations unavailable') from None
    if not failed and summary['cleanup'] == 'failed':
        raise RuntimeError('Managed fixture cleanup failed')
    if not failed and unresolved:
        raise RuntimeError('Helper cleanup unconfirmed')
    if not failed and not valid:
        raise RuntimeError('Required terminal history unavailable')
