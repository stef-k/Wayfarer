"""Offline joins for canonical WayfarerCtl and WayfarerRecovery receipt representations."""
from datetime import datetime
import hashlib
import json
import re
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


def reconciliation(update, app):
    """Corroborate UpdateReceipt intent and UpdatePreparation.InspectAsync after private activation."""
    plan = update['Plan']
    prefix = plan['Current']['Project'] + '-update-'
    operation = UUID(plan['Operation']).hex
    check(plan['Postflight'] == 'exact-EF-Quartz-DB-DP-Identity-credentials-Uploads;private-before-ingress'
          and update['MigrationContainer'] == prefix + 'migrate-' + operation
          and re.fullmatch('[a-f0-9]{64}', update['MigrationContainerId']), 'migration intent')
    check(isinstance(update['HistoryReconciliation'], str) and isinstance(update['Reconciliation'], str),
          'missing update reconciliation')
    history = json.loads(update['HistoryReconciliation'], object_pairs_hook=unique)
    rows = history['Generations']
    check(history['Ready'] is True and sorted(row['Kind'] for row in rows) == ['text', 'time']
          and all(row['Ready'] is True for row in rows), 'history reconciliation')
    if update['HistoryContainer'] is None:
        check(update['HistoryAttempts'] == 0 and update['HistoryContainerId'] is update['HistoryExit'] is None,
              'unexpected history helper')
    else:
        check(update['HistoryAttempts'] >= 0 and update['HistoryContainer'] == prefix + 'history-' + operation,
              'history helper intent')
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
