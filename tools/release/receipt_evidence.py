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
