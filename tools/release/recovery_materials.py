"""One disposable native image and its exercised deployment inventory for independent recovery."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile

import bundle
import image
import version
from receipt_evidence import check

# Bounds apply before upload, download and extraction on disposable native runners.
LIMIT = 4 * 1024**3
FILES = (*bundle.PAYLOADS, 'release.json')


def verify_files(directory, target):
    """Compare every byte to native measurements before invoking any transferred executable."""
    check((directory / 'release.json').read_bytes() == target['raw'].encode()
          and all(bundle.digest(directory / name) == target['files'][name] for name in bundle.PAYLOADS),
          'substituted recovery deployment')


def retain(root, record):
    """Export only the single candidate tag and the allowlisted bridge, never runtime storage."""
    source = root / 'caddy-inputs/caddy-bridge'
    directory = root / 'recovery-materials'
    directory.mkdir()
    target = record['target']
    for name in FILES:
        path = directory / name
        path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source / name, path)
    verify_files(directory, target)
    tag = image.IMAGE + ':candidate-caddy-' + target['revision']
    digest = json.loads(target['raw'])['Images']['PlatformDigest']
    inspected = json.loads(image.run('docker', 'image', 'inspect', tag))[0]
    check(image.IMAGE + '@' + digest in inspected['RepoDigests'], 'candidate tag changed before export')
    archive = directory / 'image.tar'
    subprocess.run(['docker', 'image', 'save', '--output', archive, tag], check=True, timeout=600)
    check(sum((directory / name).stat().st_size for name in (*FILES, 'image.tar')) <= LIMIT, 'oversized materials')
    return bundle.digest(archive)


def unpack(path, directory, transfer, target):
    """Stream exact regular files into a new private directory with release-owned modes."""
    check(path.stat().st_size == transfer['size'] <= LIMIT and 'sha256:' + bundle.digest(path) == transfer['digest'],
          'recovery material archive size or digest')
    candidate = directory / 'candidate'
    with zipfile.ZipFile(path) as archive:
        check(sorted(archive.namelist()) == sorted((*FILES, 'image.tar'))
              and sum(item.file_size for item in archive.infolist()) <= LIMIT, 'recovery material inventory')
        for name in archive.namelist():
            output = (directory if name == 'image.tar' else candidate) / name
            output.parent.mkdir(exist_ok=True, parents=True)
            with archive.open(name) as source, output.open('xb') as stream:
                shutil.copyfileobj(source, stream)
            output.chmod(0o600 if name == 'image.tar' else bundle.mode(name))
    check(bundle.digest(directory / 'image.tar') == transfer['imageSha256'], 'substituted recovery image')
    verify_files(candidate, target)


def acquire(result, destination):
    """Load on a fresh native Docker engine only after reviewed pair and immutable ZIP validation."""
    import hosted
    facts = result['native'][image.PLATFORM]
    transfer = facts.get('materials')
    check(destination and transfer and result['context']['transition'] == 'replacement',
          'supply a new --path and regenerate replacement materials via qualification.yml')
    metadata = hosted.api(f"actions/artifacts/{hosted.number(facts['artifact'])}")
    check(metadata['id'] == facts['artifact'] and metadata['size_in_bytes'] == facts['size']
          and metadata['digest'] == facts['digest'], 'native evidence changed before acquisition')
    target = hosted.download(metadata, 'native.json')['target']
    destination = destination.resolve()
    check(not destination.exists(), 'recovery output must be new')
    with tempfile.TemporaryDirectory(dir=destination.parent) as temp:
        root = Path(temp)
        path = root / 'materials.zip'
        locator = f"repos/{hosted.REPOSITORY}/actions/artifacts/{hosted.number(transfer['id'])}/zip"
        try:
            with path.open('xb') as output:
                subprocess.run(['prlimit', f'--fsize={LIMIT}', 'gh', 'api', locator],
                               stdout=output, check=True, timeout=600)
        except (OSError, subprocess.SubprocessError) as error:
            raise version.ValidationError('recovery download unavailable, check Actions access and retention') from error
        unpack(path, root, transfer, target)
        subprocess.run(['docker', 'image', 'load', '--input', root / 'image.tar'], check=True, timeout=600)
        reference = image.IMAGE + '@' + facts['image']
        release = dict(sourceRevision=target['revision'], version=target['version'])
        check(reference in image.inspect_image(release, reference)['RepoDigests'], 'loaded candidate identity')
        candidate = root / 'candidate'
        ctl = str(candidate / 'wayfarerctl')
        check(json.loads(image.run(ctl, 'release', 'inspect', str(candidate))) == target['inspected']
              and json.loads(image.run(ctl, 'release', 'protocol')) == target['protocol'], 'loaded recovery operator')
        (root / 'materials.json').write_text(json.dumps(transfer))
        path.unlink()
        (root / 'image.tar').unlink()
        root.rename(destination)
