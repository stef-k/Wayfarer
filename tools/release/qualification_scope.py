"""Offline material ownership shared by exact-diff CI and candidate evaluation."""
import hashlib
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]


def material(path):
    """Classify before consulting disk so deletions and both sides of renames participate."""
    # The Web SDK removes test/tool Compile and Content but still embeds resources.
    if path.lower().endswith('.resx'):
        return 'payload'
    if path == 'Version.props':
        return 'identity'
    if path.startswith(('tests/', 'tools/tests/', 'tools/ci/tests/',
                        'tools/compose/tests/', 'tools/release/tests/')):
        return None
    if path.endswith('.md') and ('/' not in path or path.startswith(('docs/', 'deployment/'))):
        return None
    # Project-root prose is an unshipped SDK None item. Docker allowlists only
    # helper build inputs here. Keep nested helper sources and shipped INSTALL.md.
    if path.endswith('.md') and path.rpartition('/')[0] in (
            'tools/WayfarerCtl', 'tools/WayfarerRecovery', 'tools/WayfarerRecoverySource', 'tools/image-helper'):
        return None
    if path.startswith('tools/'):
        # Ancestor imports, SDK selection and restore inputs apply to native builds.
        if path.count('/') == 1 and path.lower().endswith(('.props', '.targets', '.config', '.json', '.rsp',
                                                            '.editorconfig', '.globalconfig')):
            return 'payload'
        if path.startswith(('tools/WayfarerCtl/', 'tools/WayfarerRecovery/', 'tools/WayfarerRecoverySource/',
                            'tools/image-helper/', 'tools/release/', 'tools/compose/', 'tools/ci/', 'tools/build-')):
            return 'producer' if path.startswith(('tools/compose/', 'tools/ci/')) else 'payload'
        return None
    if path.startswith(('.github/workflows/', '.github/actions/', 'deployment/')):
        return 'producer'
    return 'payload'


def build_declaration(revision):
    """Mask only the literal version value. Preserve all imported behavior and file mode."""
    raw = subprocess.check_output(['git', 'show', revision + ':Version.props'], cwd=ROOT)
    pattern = rb'(<WayfarerVersion>)[0-9]+[.][0-9]+[.][0-9]+(</WayfarerVersion>)'
    masked, count = re.subn(pattern, rb'\1#\2', raw)
    return masked if count == 1 else raw


def scope(revision='HEAD'):
    """Hash tracked path, mode and Git blob identity, including removal and addition."""
    inventory = subprocess.check_output(['git', 'ls-tree', '-rz', revision], cwd=ROOT)
    hashes = {key: hashlib.sha256() for key in ('identity', 'payload', 'producer')}
    for entry in inventory.split(b'\0')[:-1]:
        path = entry.split(b'\t', 1)[1].decode(errors='surrogateescape')
        claim = material(path)
        if claim == 'identity':
            hashes['payload'].update(entry.split(b' ')[0] + b' Version.props\0' + build_declaration(revision) + b'\0')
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
