"""Read-only, bounded GitHub authority for native qualification and retained evidence."""
from datetime import datetime
import hashlib
import io
import json
import re
import subprocess
import zipfile

from receipt_evidence import archives, check, instant as timestamp, unique
from public_bundle import REPOSITORY
import version
import recovery_materials
import proxy_evidence

WORKFLOW = 'qualification.yml'
LIMIT = 4 * 1024 * 1024


def number(value):
    """Only numeric immutable GitHub locators enter API paths."""
    check(re.fullmatch('[1-9][0-9]{0,19}', str(value)), 'missing or malformed evidence locator')
    return int(value)


def api(path, binary=False):
    """Distinguish absent or inaccessible evidence from a substantive negative result."""
    try:
        process = subprocess.Popen(['gh', 'api', f'repos/{REPOSITORY}/{path}'],
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        with process:
            try:
                data, error = process.communicate(timeout=90)
            except subprocess.TimeoutExpired:
                process.kill()
                process.communicate()
                raise version.ValidationError('GitHub unavailable, retry read-only verification')
    except OSError as error:
        raise version.ValidationError('gh unavailable, restore read access') from error
    if process.returncode:
        reason = 'access denied' if re.search(rb'40[13]', error) else 'missing' if b'404' in error else 'unavailable'
        raise version.ValidationError(f'{path}: {reason}, verify Actions access and retention')
    check(len(data) <= LIMIT, 'oversized hosted response')
    return data if binary else json.loads(data, object_pairs_hook=unique)


def approved(identifier, purpose):
    """An unedited, independently retrievable repository-owner decision, never candidate YAML."""
    comment = api(f'issues/comments/{number(identifier)}')
    check(comment['id'] == number(identifier) and comment['author_association'] == 'OWNER'
          and comment['user']['login'] == 'stef-k' and comment['created_at'] == comment['updated_at']
          and comment['issue_url'] == f'https://api.github.com/repos/{REPOSITORY}/issues/1070',
          'independent maintainer approval')
    body = json.loads(comment['body'], object_pairs_hook=unique)
    check(body['purpose'] == purpose, 'approval purpose')
    return body, comment['created_at']


def source_approval(identifier, source, workflow, target, predecessor, transition, created):
    """Require prior review of the prepared source and the dispatch controller on main."""
    check(all(re.fullmatch('[a-f0-9]{40}', sha) for sha in (source, workflow)), 'source SHA')
    body, when = approved(identifier, 'qualification')
    commit = api('commits/' + source)
    tree = commit['commit']['tree']['sha']
    expected = dict(purpose='qualification', source=source, tree=tree, workflow=workflow, event='workflow_dispatch',
                    target=target, predecessor=predecessor, transition=transition)
    check(re.fullmatch('[a-f0-9]{40}', tree) and commit['sha'] == source and body == expected, 'approval scope or changed producer')
    comparison = api('compare/' + workflow + '...main?per_page=1')
    check(comparison['status'] in ('ahead', 'identical') and instant(when) < instant(created),
          'manual workflow outside reviewed main or approval too late')
    return tree


def download(metadata, filename):
    """Download only by immutable ID and parse exactly one bounded JSON member in memory."""
    check(metadata['expired'] is False, 'expired evidence, regenerate a complete pair')
    check(0 < metadata['size_in_bytes'] <= LIMIT, 'artifact size')
    raw = api(f"actions/artifacts/{number(metadata['id'])}/zip", binary=True)
    check(len(raw) == metadata['size_in_bytes'] and 'sha256:' + hashlib.sha256(raw).hexdigest() == metadata['digest'],
          'artifact digest')
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        check(archive.namelist() == [filename] and archive.getinfo(filename).file_size <= LIMIT, 'artifact inventory')
        return json.loads(archive.read(filename), object_pairs_hook=unique)


def distinct(rows, name):
    """Never prefer a newer duplicate or diagnostics with a matching prefix."""
    found = [row for row in rows if row['name'] == name]
    check(len(found) == 1, ('duplicate ' if found else 'missing or skipped ') + name)
    return found[0]


def listing(path, key):
    """Refuse truncated listings before using absence or uniqueness."""
    data = api(path + '?per_page=100')
    check(data['total_count'] == len(data[key]) <= 100, 'lookup exhausted: ' + key)
    return data[key]


def run_metadata(run_id, attempt):
    """Bind the official event to its exact attempt, workflow and independently approved checkout."""
    path = f'actions/runs/{number(run_id)}/attempts/{number(attempt)}'
    run = api(path)
    name = '.github/workflows/' + WORKFLOW
    check(run['id'] == run_id and run['run_attempt'] == attempt and run['conclusion'] == 'success'
          and run['repository']['full_name'] == run['head_repository']['full_name'] == REPOSITORY
          and run['path'] == name and run['event'] == 'workflow_dispatch'
          and run['workflow_id'] == api('actions/workflows/' + WORKFLOW)['id'], 'producer workflow or conclusion')
    check(run['head_branch'] == 'main', 'dispatch workflow')
    return run


def instant(value):
    """Compare UTC observations, including subsecond producer timestamps."""
    check(isinstance(value, str) and value.endswith('Z'), 'expected UTC timestamp')
    return datetime.fromisoformat(value)


def execution(run, job, artifact, upload):
    """Inherited IDs can change. Require a real runner interval and upload within this attempt."""
    step = distinct(job['steps'], upload)
    check(job['run_id'] == run['id'] and job['run_attempt'] == run['run_attempt']
          and job['conclusion'] == step['conclusion'] == 'success' and job['runner_id'] and job['runner_name']
          and artifact['workflow_run']['id'] == run['id'] and artifact['workflow_run']['head_sha'] == run['head_sha'],
          'producer job or artifact run')
    start, end = instant(job['started_at']), instant(job['completed_at'])
    check(instant(run['run_started_at']) <= start < end <= instant(run['updated_at'])
          and start <= instant(step['started_at']) <= instant(artifact['created_at'])
          <= instant(step['completed_at']) <= end, 'inherited execution or artifact outside upload interval')


def inspection(jobs, earlier, run, label, artifact):
    """The reviewed controller must inspect this attempt after the candidate upload."""
    job = distinct(jobs, 'Inspect ' + label)
    check(job['id'] not in earlier and job['run_id'] == run['id'] and job['run_attempt'] == run['run_attempt']
          and job['conclusion'] == 'success' and job['runner_id'] and job['runner_name']
          and instant(run['run_started_at']) <= instant(job['started_at']) < instant(job['completed_at'])
          <= instant(run['updated_at']), 'controller inspection attempt')
    for name in ('Verify controller checkout', 'Inspect immutable receipts'):
        step = distinct(job['steps'], name)
        check(step['conclusion'] == 'success' and instant(artifact['created_at']) <= instant(step['started_at'])
              <= instant(step['completed_at']) <= instant(job['completed_at']), name)
    return job['id']


def require_live(job):
    """Do not promote candidate-host assertions to independent observations."""
    # A clean reader can reject contradictions, but cannot witness a privileged
    # candidate host. Keep release admission closed until the live boundary exists.
    live = distinct(job['steps'], 'Observe isolated native execution')
    check(live['conclusion'] == 'success', 'independent live observation missing')


def pair(run, source, tree, workflow, approval, inspecting=None):
    """Join both successful executing jobs, attempt-specific uploads and measured runtime identity."""
    run_id, attempt = run['id'], run['run_attempt']
    root = f'actions/runs/{run_id}'
    jobs = listing(f'{root}/attempts/{attempt}/jobs', 'jobs')
    earlier = set()
    if attempt > 1:
        earlier = {job['id'] for job in listing(f'{root}/attempts/{attempt-1}/jobs', 'jobs')}
    artifacts = listing(root + '/artifacts', 'artifacts')
    for arch, runner in (('amd64', 'X64'), ('arm64', 'ARM64')):
        if inspecting and arch != inspecting:
            continue
        job = distinct(jobs, 'Managed ' + arch)
        check(job['id'] not in earlier, 'inherited native job')
        for step in ('Verify the approved checkout before running repository code',
                     'Prepare exact disposable release pairs', 'Require actual native observations'):
            check(distinct(job['steps'], step)['conclusion'] == 'success', step + ' skipped')
        check(('ubuntu-24.04' if arch == 'amd64' else 'ubuntu-24.04-arm') in job['labels'],
              'native runner label')
        artifact = distinct(artifacts, f'qualification-{attempt}-{arch}')
        execution(run, job, artifact, 'Upload native qualification')
        record = download(artifact, 'native.json')
        if record.get('transition') in ('replacement', 'planning'):
            first, retry = archives(record)
            check(timestamp(job['started_at']) <= first < retry <= timestamp(artifact['created_at']),
                  'native recovery outside execution')
            bridge = distinct(job['steps'], 'Qualify fresh Web lifecycle writes and the published Caddy bridge')
            start, end = timestamp(bridge['started_at']), timestamp(bridge['completed_at'])
            check(bridge['conclusion'] == 'success' and timestamp(job['started_at']) <= start <= end
                  <= timestamp(artifact['created_at']), 'managed journey skipped or outside execution')
            # GitHub reports step completion in whole seconds. Preserve the final fractional second.
            limit = min((end[0], 999999999), timestamp(artifact['created_at']))
            proxy_evidence.outcomes(record, start, limit)
        facts = record['execution']
        check(facts['GITHUB_WORKFLOW_REF'] == f"{REPOSITORY}/{run['path']}@refs/heads/main"
              and facts['GITHUB_REPOSITORY'] == REPOSITORY and facts['approval'] == str(approval)
              and facts['GITHUB_EVENT_NAME'] == 'workflow_dispatch' and facts['GITHUB_WORKFLOW_SHA'] == workflow
              and facts['GITHUB_RUN_ID'] == str(run_id) and facts['GITHUB_RUN_ATTEMPT'] == str(attempt)
              and facts['GITHUB_JOB'] == 'caddy-replacement' and facts['RUNNER_ARCH'] == runner
              and facts['source'] == source and facts['tree'] == tree and record['platform'] == 'linux/' + arch,
              'actual checkout, runner or mixed attempt')
        identity = dict(job=job['id'], artifact=artifact['id'], digest=artifact['digest'], size=artifact['size_in_bytes'])
        if record['transition'] == 'replacement':
            material = distinct(artifacts, f'recovery-materials-{attempt}-{arch}')
            execution(run, job, material, 'Upload recovery materials')
            check(material['expired'] is False and 0 < material['size_in_bytes'] <= recovery_materials.LIMIT
                  and re.fullmatch('sha256:[a-f0-9]{64}', material['digest'])
                  and re.fullmatch('[a-f0-9]{64}', record['imageArchiveSha256']),
                  'expired or invalid recovery materials, regenerate both native jobs')
            identity['materials'] = dict(run=run_id, attempt=attempt, job=job['id'], platform=record['platform'],
                                         id=number(material['id']), size=material['size_in_bytes'], digest=material['digest'],
                                         createdAt=material['created_at'], imageSha256=record['imageArchiveSha256'])
        if not inspecting:
            identity['inspection'] = inspection(jobs, earlier, run, arch, artifact)
            require_live(distinct(jobs, 'Inspect ' + arch))
        yield record, identity
