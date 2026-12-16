"""Offline joins for canonical WayfarerCtl and WayfarerRecovery receipt representations."""
from datetime import datetime
import hashlib
import json
import re
import subprocess
from uuid import UUID

import version


def check(condition, claim):
    """Report the first broken evidence join."""
    if not condition:
        raise version.ValidationError('contradictory qualification evidence: ' + claim)


def unique(items):
    """Reject duplicate authorities before JSON decoding can discard them."""
    result = dict(items)
    check(len(result) == len(items), 'duplicate JSON key')
    return result


def instant(value):
    """Compare UTC events without truncating .NET ticks or Docker nanoseconds to microseconds."""
    match = re.fullmatch(r'([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2})(?:\.([0-9]{1,9}))?Z', value)
    check(match, 'UTC event time')
    return datetime.fromisoformat(match[1]), int((match[2] or '').ljust(9, '0'))


def archive_time(update, installation):
    """Decode only ArchiveContract.Name with canonical Guid D and seven UTC fraction digits."""
    prefix = f'wayfarer-recovery-v1_{UUID(installation)}_'
    suffix = f"_{UUID(update['RecoveryArchive'])}.tar"
    name = update['RecoveryName']
    stamp = name[len(prefix):-len(suffix)]
    check(name == prefix + stamp + suffix and re.fullmatch('[0-9]{8}T[0-9]{13}Z', stamp), 'held archive name')
    return datetime.strptime(stamp[:15], '%Y%m%dT%H%M%S'), int(stamp[15:-1]) * 100


def archives(record):
    """Join verified completion to the held name and keep the forward capture independently ordered."""
    plan = record['joinedRestoreReceipt']['Plan']
    installation = plan['SourceInstallation']
    first = archive_time(record['interruptedReceipt'], installation)
    retry = archive_time(record['acceptedReceipt'], installation)
    # System.Text.Json trims trailing fractional zeroes for DateTimeOffset.
    fraction = f'{first[1] // 100:07}'.rstrip('0')
    captured = first[0].isoformat() + ('.' + fraction if fraction else '') + '+00:00'
    check(plan['Captured'] == captured and first < retry, 'held capture or retry chronology')
    return first, retry


def effective_generation(joined):
    """RestoreReceipt.EffectivePlan derives storage without changing the authorized plan hash."""
    attempt = joined['CandidateAttempt']
    original = joined['Plan']['CandidateGeneration']
    check(type(attempt) is int and 0 <= attempt <= 100 and re.fullmatch('[a-f0-9]{32}', original),
          'restore candidate attempt or generation')
    if not attempt:
        return original
    return hashlib.sha256(f'{original}:{attempt}'.encode()).hexdigest()[:32]


def history_profile(revision):
    """Read the selected application's semantic IDs and reviewed environment literals."""
    def source(name):
        """Historical Planning qualification can target a different tree from the checkout."""
        path = f'Util/{name}.cs'
        if revision:
            return subprocess.check_output(['git', 'show', revision + ':' + path], cwd=version.REPO_ROOT, text=True)
        return (version.REPO_ROOT / path).read_text()

    derivation = source('LocationHistoryDerivation')
    profile = source('HistoryDerivationEnvironment')
    versions = unique(re.findall(r'(?m)^[ \t]*internal const string (Time|Text)Version = "([^"]+)";', derivation))
    artifacts = unique(re.findall(r'(GeoTimeZone|NodaTime|Tzdb|Parser) == "([^"]+)"', profile))
    runtime = re.search(r'Runtime.Major == (\d+) && Runtime >= new Version\((\d+), (\d+), (\d+)\)', profile)
    sort = re.search(r'SortVersion == (\d+) && SortId == new Guid\("([^"]+)"\) && IcuNormalization', profile)
    check(runtime and sort and set(versions) == {'Time', 'Text'}
          and set(artifacts) == {'GeoTimeZone', 'NodaTime', 'Tzdb', 'Parser'}, 'unknown target history profile')
    artifacts.update(SortVersion=int(sort[1]), SortId=sort[2])
    return versions, artifacts, tuple(map(int, runtime.groups()))


def readiness(history, revision):
    """Check LocationHistoryPreparation's exported diagnostics, including qualified unresolved time rows."""
    rows = history['Generations']
    check(history['Ready'] is True and sorted(row['Kind'] for row in rows) == ['text', 'time'],
          'history generations')
    versions, artifacts, (major, *minimum) = history_profile(revision)
    for row in rows:
        env = row['Environment']
        check(env == rows[0]['Environment'] and all(env[key] == value for key, value in artifacts.items())
              and env['IcuNormalization'] is env['TimeQualified'] is env['TextQualified'] is True
              and re.fullmatch(r'[0-9]+(?:\.[0-9]+){2,3}', env['Runtime']), 'history environment')
        runtime = list(map(int, env['Runtime'].split('.')))
        check(runtime[0] == major and runtime >= minimum and all(n <= 2147483647 for n in runtime),
              'history runtime')
        check(row['Ready'] is row['Qualified'] is row['IndexesReady'] is True
              and row['QualificationFailure'] is row['LastFailure'] is None
              and row['TargetVersion'] == row['ActiveVersion'] == versions[row['Kind'].title()],
              'history readiness')
        check(all(bounded(row[k], 0, (1 << 63)-1) for k in
                  ('Total', 'Pending', 'Resolved', 'Unresolved', 'Examined', 'Prepared'))
              and row['Pending'] == 0 and row['Resolved'] + row['Unresolved'] == row['Total']
              and row['Total'] == rows[0]['Total'] and row['Prepared'] == row['Examined']
              and (row['Kind'] == 'time' or not row['Unresolved']), 'history counts')


def maintenance(update, resume):
    """Bind explicit resume to the retained MigrationStarted operation and final stopped helper facts."""
    plan = update['Plan']
    prefix = plan['Current']['Project'] + '-update-'
    operation = UUID(plan['Operation']).hex
    migration = update['MigrationContainerId']
    exit_code = update['MigrationExit']
    check(update['MigrationContainer'] == prefix + 'migrate-' + operation
          and (migration is None or re.fullmatch('[a-f0-9]{64}', migration))
          and (exit_code is None or migration and bounded(exit_code, -(1 << 31), (1 << 31)-1)), 'migration intent')
    if resume is not None or exit_code != 0 or update['HistoryContainer'] is not None:
        check(isinstance(resume, dict) and resume['command'] == ['update', '--resume', plan['Operation']]
              and resume['planHash'] == update['PlanHash'] and resume['phase'] == 3
              and resume['migrationId'] == migration and resume['migrationExit'] == exit_code, 'migration resume')
    attempts, helper = update['HistoryAttempts'], update['HistoryContainerId']
    check(bounded(attempts, 0, 2147483647), 'history attempts')
    if update['HistoryContainer'] is None:
        check(attempts == 0 and helper is update['HistoryExit'] is None
              and (resume is None or resume.get('history') is None), 'unexpected history helper')
        return
    check(update['HistoryContainer'] == prefix + 'history-' + operation and helper != migration
          and re.fullmatch('[a-f0-9]{64}', helper or '') and bounded(update['HistoryExit'], 0, 0),
          'history helper identity or exit')
    # Docker reports exit zero even for a created container. The counter precedes start.
    state = resume and resume.get('history')
    check(state and state['id'] == helper and (state['status'] == 'created'
          or state['status'] == 'exited' and attempts > 0), 'history helper observation')


def reconciliation(update, app, resume=None, revision=None):
    """Require independent target schema and history inspections after helper reconciliation."""
    check(update['Plan']['Postflight'] == 'exact-EF-Quartz-DB-DP-Identity-credentials-Uploads;private-before-ingress',
          'update postflight')
    maintenance(update, resume)
    readiness(json.loads(update['HistoryReconciliation'], object_pairs_hook=unique), revision)
    facts = json.loads(update['Reconciliation'], object_pairs_hook=unique)
    check(facts['Schema'] == 2 and facts['ApplicationVersion'] == app['CompiledVersion']
          and facts['ExpectedMigrations'] == app['Migrations'] and facts['ApplicationName'] == app['DataProtectionName']
          and facts['QuartzCompatibilityContract'] == app['QuartzCompatibilityContract']
          and facts['Uploads'] == app['Uploads'] and facts['Ring'] == app['Ring']
          and facts['ProtectedCredentials'] in ('none present', 'readable'), 'activation reconciliation')


def bounded(value, low, high):
    """JSON booleans and floating-point numbers are not product integers."""
    return type(value) is int and low <= value <= high


def literal_path(path):
    """BackupPolicy.LiteralPath on the supported Linux hosts, including the UTF-16 limit."""
    check(path.startswith('/') and len(path.encode('utf-16-le')) <= 2048
          and not re.search(r"""[\x00-\x1f\x7f-\x9f$\\"'`]""", path)
          and all(part not in ('', '.', '..') for part in path[1:].split('/')), 'literal backup path')


def deployment(config):
    """Validate retained Deployment, ActiveStorage and BackupPolicy values without touching the host."""
    host = config['Hostname']
    labels = host.split('.')
    reserved = ('.localhost', '.local', '.internal', '.home.arpa', '.test', '.invalid', '.example', '.onion', '.alt')
    check(len(host) <= 253 and len(labels) > 1 and not host.lower().endswith(reserved)
          and re.search('[a-zA-Z]', labels[-1])
          and all(re.fullmatch('[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?', label) for label in labels),
          'deployment hostname')
    edge = config['EdgePrefix']
    check(re.fullmatch('[a-z0-9][a-z0-9_-]{0,62}', config['Project'])
          and re.fullmatch(r'172\.(?:1[6-9]|2[0-9]|3[01])\.(?:0|[1-9][0-9]{0,2})', edge)
          and int(edge.split('.')[-1]) <= 255 and bounded(config['LoopbackPort'], 1, 65535)
          and config['Bundle'].startswith('/') and not re.search(r"""[\n\r$"'`]""", config['Bundle'])
          and (config.get('StorageGeneration') is None or re.fullmatch('[a-f0-9]{32}', config['StorageGeneration'])),
          'deployment topology or storage')
    backup = config['Backup']
    literal_path(backup['Destination'])
    literal_path(backup['Payload'])
    check(backup['Enabled'] is True and backup['Kind'] in ('local', 'mounted')
          and bounded(backup['Retention'], 1, 100) and bounded(backup['DailyMinute'], 0, 1439)
          and bounded(backup['JitterMinutes'], 0, 15) and bounded(backup['Attempts'], 1, 3)
          and bounded(backup['DeadlineSeconds'], 30, 3600), 'backup policy')


def environment(config, root):
    """Reconstruct Deployment.EnvironmentFile, including the optional platform and terminal LF."""
    edge = config['EdgePrefix']
    lines = [f"PUBLIC_HOST={config['Hostname']}", f"WAYFARER_DIGEST={config['AppDigest']}",
             f"DB_DIGEST={config['DbDigest']}", f"PROXY_MODE={config['Mode']}", f'EDGE_PREFIX={edge}',
             f'DB_PASSWORD_FILE={root}/secrets/db-password', f'DB_APP_PASSWORD_FILE={root}/secrets/db-app-password',
             f'APP_PASSWORD_FILE={root}/secrets/app-password', f'EXTERNAL_PROXY_ADDRESS={edge}.1',
             'LOOPBACK_ADDRESS=127.0.0.1', f"LOOPBACK_PORT={config['LoopbackPort']}"]
    if config.get('Platform') is not None:
        lines.append('WAYFARER_PLATFORM=' + config['Platform'])
    return '\n'.join(lines) + '\n'


def capacity(facts):
    """All terms are nonnegative, so bounding the final sum also checks every intermediate."""
    reserve = 1 << 30
    maximum = (1 << 63) - 1
    database, application = facts['DatabaseBytes'], facts['ApplicationBytes']
    check(bounded(database, 1, maximum) and bounded(application, 0, maximum), 'update sizes')
    required = 4 * database + 3 * application + 2 * reserve
    check(bounded(facts['RequiredBytes'], required, required)
          and all(bounded(facts[key], required + reserve, maximum)
                  for key in ('RootAvailableBytes', 'DestinationAvailableBytes', 'DockerAvailableBytes')),
          'update capacity or operating reserve')


def joined_authorization(joined):
    """Joined recovery explicitly selects the held archive and waives emergency capture."""
    plan = joined['Plan']
    check(plan['NewInstall'] is False and plan['ForeignAcknowledged'] is True
          and plan['WithoutEmergencyBackup'] is True and joined['EmergencyArchive'] is None,
          'joined restore authorization')
