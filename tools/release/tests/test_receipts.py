"""Offline recovery boundaries from WayfarerCtl and run 49152590748."""
from pathlib import Path
import sys

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import receipt_evidence as evidence
import version


def test_explicit_resume_and_preparation():
    """A retained intent may be created but never started, even after persisting an attempt."""
    operation = '6ba2a751-0140-4dba-859c-142c10ef0f8a'
    suffix = operation.replace('-', '')
    update = dict(Plan=dict(Current=dict(Project='wayfarer'), Operation=operation), PlanHash='a'*64,
                  MigrationContainer='wayfarer-update-migrate-' + suffix, MigrationContainerId='b'*64,
                  MigrationExit=0, HistoryAttempts=0, HistoryContainer=None, HistoryContainerId=None, HistoryExit=None)
    evidence.maintenance(update, None)
    update['MigrationExit'] = 130
    with pytest.raises(version.ValidationError, match='resume'):
        evidence.maintenance(update, None)
    resume = dict(command=['update', '--resume', operation], phase=3, planHash=update['PlanHash'],
                  migrationId=update['MigrationContainerId'], migrationExit=130)
    evidence.maintenance(update, resume)
    evidence.maintenance(dict(update, MigrationContainerId=None, MigrationExit=None),
                         dict(resume, migrationId=None, migrationExit=None))
    update.update(HistoryContainer='wayfarer-update-history-' + suffix, HistoryContainerId='c'*64, HistoryExit=0)
    resume['history'] = dict(id='c'*64, status='created')
    with pytest.raises(version.ValidationError, match='observation'):
        evidence.maintenance(dict(update, HistoryAttempts=1), resume)
    resume['history']['status'] = 'exited'
    with pytest.raises(version.ValidationError, match='observation'):
        evidence.maintenance(update, resume)
    update['HistoryAttempts'] = 2
    evidence.maintenance(update, resume)
    with pytest.raises(version.ValidationError, match='exit'):
        evidence.maintenance(dict(update, HistoryExit=17), resume)


def test_target_readiness():
    """Preserve qualified unresolved time rows while rejecting contradictory diagnostics."""
    env = dict(TimeQualified=True, TextQualified=True, IcuNormalization=True)
    time = dict(Kind='time', TargetVersion='time', ActiveVersion='time', Ready=True,
                Total=1, Pending=0, Resolved=0, Unresolved=1, Examined=1, Prepared=1, Qualified=True,
                IndexesReady=True, LastFailure=None, QualificationFailure=None, Environment=env)
    text = dict(time, Kind='text', TargetVersion='text', ActiveVersion='text',
                Resolved=1, Unresolved=0)
    evidence.readiness(dict(Ready=True, Generations=[time, text]))
    for change in (dict(IndexesReady=False), dict(Pending=1), dict(Qualified=False),
                   dict(TargetVersion='stale', ActiveVersion='time'), dict(QualificationFailure='unqualified')):
        with pytest.raises(version.ValidationError):
            evidence.readiness(dict(Ready=True, Generations=[dict(time, **change), text]))
    env['IcuNormalization'] = False
    with pytest.raises(version.ValidationError, match='environment'):
        evidence.readiness(dict(Ready=True, Generations=[time, text]))


def test_joined_archive_authorization():
    """Neither an implicit selection nor an emergency capture matches this handoff."""
    plan = dict(NewInstall=False, ForeignAcknowledged=True, WithoutEmergencyBackup=True)
    joined = dict(Plan=plan, EmergencyArchive=None)
    evidence.joined_authorization(joined)
    for change in (dict(Plan=dict(plan, ForeignAcknowledged=False)), dict(Plan=dict(plan, WithoutEmergencyBackup=False)),
                   dict(EmergencyArchive='6ba2a751-0140-4dba-859c-142c10ef0f8a')):
        with pytest.raises(version.ValidationError):
            evidence.joined_authorization(dict(joined, **change))
