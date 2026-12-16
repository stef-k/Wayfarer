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
