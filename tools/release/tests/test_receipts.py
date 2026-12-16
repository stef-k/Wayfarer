"""Offline recovery boundaries from WayfarerCtl and run 49152590748."""
from pathlib import Path
import sys

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import receipt_evidence as evidence
import version


def test_retained_deployment():
    """Exercise literal paths, nullable storage and both Deployment.EnvironmentFile endings."""
    backup = dict(Enabled=True, Destination='/mnt/archive', Payload='/opt/operator', Kind='mounted',
                  Retention=100, DailyMinute=1439, JitterMinutes=15, Attempts=3, DeadlineSeconds=30)
    config = dict(Project='wayfarer', Hostname='wayfarer.example.org', EdgePrefix='172.30.69',
                  LoopbackPort=8080, Mode='external', AppDigest='app', DbDigest='db', Bundle='/opt/bundle',
                  Backup=backup)
    evidence.deployment(config)
    expected = ('PUBLIC_HOST=wayfarer.example.org\nWAYFARER_DIGEST=app\nDB_DIGEST=db\nPROXY_MODE=external\n'
                'EDGE_PREFIX=172.30.69\nDB_PASSWORD_FILE=/srv/secrets/db-password\n'
                'DB_APP_PASSWORD_FILE=/srv/secrets/db-app-password\nAPP_PASSWORD_FILE=/srv/secrets/app-password\n'
                'EXTERNAL_PROXY_ADDRESS=172.30.69.1\nLOOPBACK_ADDRESS=127.0.0.1\nLOOPBACK_PORT=8080\n')
    assert evidence.environment(config, '/srv') == expected
    config.update(Platform='linux/arm64', StorageGeneration='a'*32)
    evidence.deployment(config)
    assert evidence.environment(config, '/srv') == expected + 'WAYFARER_PLATFORM=linux/arm64\n'
    for change in (dict(Hostname='host.local'), dict(StorageGeneration='bad'), dict(EdgePrefix='172.32.0'),
                   dict(LoopbackPort=True), dict(Backup=dict(backup, Retention=0)),
                   dict(Backup=dict(backup, Destination='/mnt/../escape')), dict(Backup=dict(backup, Payload='/$var'))):
        with pytest.raises(version.ValidationError):
            evidence.deployment(dict(config, **change))


def test_checked_capacity():
    """Use the native AMD64 plan sizes at the exact additional reserve boundary."""
    minimum = 2224192252 + (1 << 30)
    facts = dict(DatabaseBytes=19158719, ApplicationBytes=24576, RequiredBytes=2224192252,
                 RootAvailableBytes=minimum, DockerAvailableBytes=minimum, DestinationAvailableBytes=minimum)
    evidence.capacity(facts)
    for key in ('RootAvailableBytes', 'DestinationAvailableBytes', 'DockerAvailableBytes', 'RequiredBytes'):
        with pytest.raises(version.ValidationError):
            evidence.capacity(dict(facts, **{key: facts[key]-1}))
    enormous = dict(facts, DatabaseBytes=1 << 61, ApplicationBytes=0, RequiredBytes=(1 << 63) + (2 << 30))
    with pytest.raises(version.ValidationError):
        evidence.capacity({key: (1 << 64) if 'Available' in key else value for key, value in enormous.items()})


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
    versions, artifacts, (_, *minimum) = evidence.history_profile(None)
    env = dict(artifacts, Runtime='.'.join(map(str, minimum)), TimeQualified=True, TextQualified=True,
               IcuNormalization=True)
    time = dict(Kind='time', TargetVersion=versions['Time'], ActiveVersion=versions['Time'], Ready=True,
                Total=1, Pending=0, Resolved=0, Unresolved=1, Examined=1, Prepared=1, Qualified=True,
                IndexesReady=True, LastFailure=None, QualificationFailure=None, Environment=env)
    text = dict(time, Kind='text', TargetVersion=versions['Text'], ActiveVersion=versions['Text'],
                Resolved=1, Unresolved=0)
    evidence.readiness(dict(Ready=True, Generations=[time, text]), None)
    for change in (dict(IndexesReady=False), dict(Pending=1), dict(Qualified=False),
                   dict(TargetVersion='stale', ActiveVersion='stale'), dict(QualificationFailure='unqualified')):
        with pytest.raises(version.ValidationError):
            evidence.readiness(dict(Ready=True, Generations=[dict(time, **change), text]), None)
    env['IcuNormalization'] = False
    with pytest.raises(version.ValidationError, match='environment'):
        evidence.readiness(dict(Ready=True, Generations=[time, text]), None)


def test_joined_archive_authorization():
    """Neither an implicit selection nor an emergency capture matches this handoff."""
    plan = dict(NewInstall=False, ForeignAcknowledged=True, WithoutEmergencyBackup=True)
    joined = dict(Plan=plan, EmergencyArchive=None)
    evidence.joined_authorization(joined)
    for change in (dict(Plan=dict(plan, ForeignAcknowledged=False)), dict(Plan=dict(plan, WithoutEmergencyBackup=False)),
                   dict(EmergencyArchive='6ba2a751-0140-4dba-859c-142c10ef0f8a')):
        with pytest.raises(version.ValidationError):
            evidence.joined_authorization(dict(joined, **change))


def test_plan_string_encoding():
    """System.Text.Json vector with a nested configuration and non-BMP destination."""
    from native_evidence import plan_identity
    plan = dict(Destination='/mnt/é+😀',
                OldConfiguration=r'{"Destination":"/mnt/\u00E9\u002B\uD83D\uDE00"}')
    receipt = dict(Plan=plan, PlanHash='52a0e0253e3265c80b894f50efa270882c724de8a965a8c59de01e78d96de560')
    plan_identity(receipt)
    plan['Destination'] += 'x'
    with pytest.raises(version.ValidationError, match='plan hash'):
        plan_identity(receipt)
