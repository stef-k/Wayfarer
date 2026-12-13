"""Offline material ownership shared by exact-diff CI and candidate evaluation."""
import hashlib
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[2]


def material(path):
    """Classify before consulting disk so deletions and both sides of renames participate."""
    if path == 'Version.props':
        return 'identity'
    if path.startswith(('tests/', 'docs/', 'tools/tests/', 'tools/ci/tests/',
                        'tools/compose/tests/', 'tools/release/tests/')):
        return None
    if path.startswith('tools/'):
        if path.startswith(('tools/WayfarerCtl/', 'tools/WayfarerRecovery/', 'tools/WayfarerRecoverySource/',
                            'tools/image-helper/', 'tools/release/', 'tools/compose/', 'tools/ci/', 'tools/build-')):
            return 'producer' if path.startswith(('tools/compose/', 'tools/ci/')) else 'payload'
        return None
    if path.startswith(('.github/workflows/', '.github/actions/', 'deployment/')):
        return 'producer'
    if '/' not in path and path.endswith('.md'):
        return None
    return 'payload'


def scope(revision='HEAD'):
    """Hash tracked path, mode and Git blob identity, including removal and addition."""
    inventory = subprocess.check_output(['git', 'ls-tree', '-rz', revision], cwd=ROOT)
    hashes = {key: hashlib.sha256() for key in ('identity', 'payload', 'producer')}
    for entry in inventory.split(b'\0')[:-1]:
        path = entry.split(b'\t', 1)[1].decode(errors='surrogateescape')
        claim = material(path)
        if claim:
            hashes[claim].update(entry + b'\0')
    return {key: digest.hexdigest() for key, digest in hashes.items()}


def applicability(observed, expected):
    """Behavior equivalence never transfers revision-bearing candidate observations."""
    if any(observed[key] != expected[key] for key in ('producer', 'payload')):
        return 'refresh-required'
    if observed['identity'] != expected['identity'] or observed['source'] != expected['source']:
        return 'behavior-only'
    return 'exact'
