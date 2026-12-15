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

EVENTS = {'pull_request': 'tests.yml', 'workflow_dispatch': 'qualification.yml'}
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


def source_approval(identifier, source, workflow, event, target, predecessor, transition, created=None):
    """Both event types require review of source, producer tree and actual workflow revision."""
    check(event in EVENTS and all(re.fullmatch('[a-f0-9]{40}', sha) for sha in (source, workflow)), 'source SHA')
    body, when = approved(identifier, 'qualification')
    commit = api('commits/' + source)
    tree = commit['commit']['tree']['sha']
    expected = dict(purpose='qualification', source=source, tree=tree, workflow=workflow, event=event,
                    target=target, predecessor=predecessor, transition=transition)
    check(re.fullmatch('[a-f0-9]{40}', tree) and commit['sha'] == source and body == expected, 'approval scope or changed producer')
    if event == 'workflow_dispatch':
        comparison = api('compare/' + workflow + '...main?per_page=1')
        check(comparison['status'] in ('ahead', 'identical') and (created is None or when < created),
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


def run_metadata(run_id, attempt, source, workflow, event):
    """Bind the official event to its exact attempt, workflow and independently approved checkout."""
    path = f'actions/runs/{number(run_id)}/attempts/{number(attempt)}'
    run = api(path)
    name = '.github/workflows/' + EVENTS[event]
    check(run['id'] == run_id and run['run_attempt'] == attempt and run['conclusion'] == 'success'
          and run['repository']['full_name'] == run['head_repository']['full_name'] == REPOSITORY
          and run['path'] == name and run['event'] == event
          and run['workflow_id'] == api('actions/workflows/' + EVENTS[event])['id'], 'producer workflow or conclusion')
    if event == 'pull_request':
        check(run['head_sha'] == source, 'PR source')
        # A local reusable workflow is resolved by Actions at the caller's exact commit.
        references = run['referenced_workflows']
        prefix = REPOSITORY + '/.github/workflows/managed.yml'
        check(len(references) == 1 and references[0]['sha'] == workflow
              and references[0]['path'].split('@')[0] == prefix, 'missing or unrelated PR workflow revision')
        merge = api('commits/' + workflow)
        check(merge['sha'] == workflow and len(merge['parents']) == 2 and merge['parents'][1]['sha'] == source
              and instant(merge['commit']['committer']['date']) <= instant(run['created_at']), 'PR workflow revision')
    else:
        check(run['head_sha'] == workflow and run['head_branch'] == 'main', 'dispatch workflow')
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


def pair(run, source, tree, workflow, approval):
    """Join both successful executing jobs, attempt-specific uploads and measured runtime identity."""
    run_id, attempt = run['id'], run['run_attempt']
    root = f'actions/runs/{run_id}'
    jobs = listing(f'{root}/attempts/{attempt}/jobs', 'jobs')
    earlier = set()
    if attempt > 1:
        earlier = {job['id'] for job in listing(f'{root}/attempts/{attempt-1}/jobs', 'jobs')}
    artifacts = listing(root + '/artifacts', 'artifacts')
    for arch, runner in (('amd64', 'X64'), ('arm64', 'ARM64')):
        prefix = 'Native / ' if run['event'] == 'pull_request' else ''
        job = distinct(jobs, prefix + 'Managed ' + arch)
        check(job['id'] not in earlier, 'inherited native job')
        check(distinct(job['steps'], 'Require actual native observations')['conclusion'] == 'success',
              'native observations skipped')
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
            check(bridge['conclusion'] == 'success', 'managed journey skipped')
        if run['event'] == 'pull_request' and record['transition'] != 'replacement':
            regression = distinct(job['steps'], 'Qualify independently required published replacement')
            check(regression['conclusion'] == 'success', 'replacement regression skipped')
        facts = record['execution']
        event = run['event']
        ref = facts['GITHUB_WORKFLOW_REF']
        if event == 'pull_request':
            check(re.fullmatch(re.escape(f"{REPOSITORY}/{run['path']}") + r'@refs/pull/[1-9][0-9]*/merge', ref),
                  'PR workflow ref')
        check(ref.startswith(f"{REPOSITORY}/{run['path']}@") and facts['GITHUB_REPOSITORY'] == REPOSITORY
              and facts['GITHUB_EVENT_NAME'] == event and facts['GITHUB_WORKFLOW_SHA'] == workflow
              and facts['GITHUB_RUN_ID'] == str(run_id) and facts['GITHUB_RUN_ATTEMPT'] == str(attempt)
              and facts['GITHUB_JOB'] == 'caddy-replacement' and facts['RUNNER_ARCH'] == runner
              and facts['source'] == source and facts['tree'] == tree and record['platform'] == 'linux/' + arch,
              'actual checkout, runner or mixed attempt')
        if event == 'workflow_dispatch':
            check(ref.endswith('@refs/heads/main') and facts['approval'] == str(approval), 'manual admission')
        identity = dict(job=job['id'], artifact=artifact['id'], digest=artifact['digest'], size=artifact['size_in_bytes'])
        if event == 'workflow_dispatch' and record['transition'] == 'replacement':
            material = distinct(artifacts, f'recovery-materials-{attempt}-{arch}')
            execution(run, job, material, 'Upload recovery materials')
            check(material['expired'] is False and 0 < material['size_in_bytes'] <= recovery_materials.LIMIT
                  and re.fullmatch('sha256:[a-f0-9]{64}', material['digest'])
                  and re.fullmatch('[a-f0-9]{64}', record['imageArchiveSha256']),
                  'expired or invalid recovery materials, regenerate both native jobs')
            identity['materials'] = dict(run=run_id, attempt=attempt, job=job['id'], platform=record['platform'],
                                         id=number(material['id']), size=material['size_in_bytes'], digest=material['digest'],
                                         createdAt=material['created_at'], imageSha256=record['imageArchiveSha256'])
        yield record, identity
