"""Offline joins for canonical WayfarerCtl and WayfarerRecovery receipt representations."""
from datetime import datetime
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


def readiness(history):
    """Compare reported outcomes. The running application owns profile and storage qualification."""
    rows = history['Generations']
    check(history['Ready'] is True and sorted(row['Kind'] for row in rows) == ['text', 'time'],
          'history generations')
    for row in rows:
        env = row['Environment']
        check(env == rows[0]['Environment'] and env['IcuNormalization'] is env['TimeQualified']
              is env['TextQualified'] is True, 'history environment')
        check(row['Ready'] is row['Qualified'] is row['IndexesReady'] is True
              and row['QualificationFailure'] is row['LastFailure'] is None
              and row['TargetVersion'] and row['TargetVersion'] == row['ActiveVersion'],
              'history readiness')
        check(all(bounded(row[k], 0, (1 << 63)-1) for k in
                  ('Total', 'Pending', 'Resolved', 'Unresolved', 'Examined', 'Prepared'))
              and row['Pending'] == 0 and row['Resolved'] + row['Unresolved'] == row['Total']
              and row['Total'] == rows[0]['Total'] and row['Prepared'] == row['Examined']
              and (row['Kind'] == 'time' or not row['Unresolved']), 'history counts')


def maintenance(update, resume):
    """Bind explicit resume to the retained MigrationStarted operation and final stopped helper facts."""
    plan = update['Plan']
    migration = update['MigrationContainerId']
    exit_code = update['MigrationExit']
    # UpdateReceipt.Validate binds helper names to the plan. Match actual Docker IDs here.
    check((migration is None or re.fullmatch('[a-f0-9]{64}', migration))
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
    check(helper != migration
          and re.fullmatch('[a-f0-9]{64}', helper or '') and bounded(update['HistoryExit'], 0, 0),
          'history helper identity or exit')
    # Docker reports exit zero even for a created container. The counter precedes start.
    state = resume and resume.get('history')
    check(state and state['id'] == helper and state['status'] == 'exited' and attempts > 0, 'history helper observation')


def reconciliation(update, app, resume, active):
    """Require independent target schema and history inspections after helper reconciliation."""
    maintenance(update, resume)
    inspected = json.loads(update['HistoryReconciliation'], object_pairs_hook=unique)
    readiness(inspected)
    check({row['Kind']: row['ActiveVersion'] for row in inspected['Generations']}
          == {row['Kind']: row['ActiveVersion'] for row in active['Generations']}
          and inspected['Generations'][0]['Environment'] == active['Generations'][0]['Environment'],
          'history differs from activated application')
    facts = json.loads(update['Reconciliation'], object_pairs_hook=unique)
    check(facts['Schema'] == 2 and facts['ApplicationVersion'] == app['CompiledVersion']
          and facts['ExpectedMigrations'] == app['Migrations'] and facts['ApplicationName'] == app['DataProtectionName']
          and facts['QuartzCompatibilityContract'] == app['QuartzCompatibilityContract']
          and facts['Uploads'] == app['Uploads'] and facts['Ring'] == app['Ring']
          and facts['ProtectedCredentials'] in ('none present', 'readable'), 'activation reconciliation')


def bounded(value, low, high):
    """JSON booleans and floating-point numbers are not product integers."""
    return type(value) is int and low <= value <= high


def joined_authorization(joined):
    """Joined recovery explicitly selects the held archive and waives emergency capture."""
    plan = joined['Plan']
    # A derived retry ID cannot establish the shape of the originally authorized generation.
    check(re.fullmatch('[a-f0-9]{32}', plan['CandidateGeneration']) and type(joined.get('CandidateAttempt')) is int,
          'original restore generation or missing attempt')
    check(plan['NewInstall'] is False and plan['ForeignAcknowledged'] is True
          and plan['WithoutEmergencyBackup'] is True and joined['EmergencyArchive'] is None,
          'joined restore authorization')
