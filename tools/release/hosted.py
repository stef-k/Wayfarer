"""Read-only, bounded GitHub authority for native qualification and retained evidence."""
import hashlib
import io
import json
import re
import subprocess
import zipfile

from native_evidence import check, unique
from public_bundle import REPOSITORY
import version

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
        merge = api('commits/' + workflow)
        check(merge['sha'] == workflow and merge['parents'][-1]['sha'] == source, 'PR workflow revision')
    else:
        check(run['head_sha'] == workflow and run['head_branch'] == 'main', 'dispatch workflow')
    return run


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
        job = distinct(jobs, 'Managed ' + arch)
        check(job['id'] not in earlier and job['conclusion'] == 'success' and job['run_id'] == run_id
              and job['run_attempt'] == attempt and job['runner_id'] and job['runner_name'], 'inherited native job')
        for name in ('Require actual native observations', 'Upload native qualification'):
            check(distinct(job['steps'], name)['conclusion'] == 'success', name)
        check(('ubuntu-24.04' if arch == 'amd64' else 'ubuntu-24.04-arm') in job['labels'],
              'native runner label')
        artifact = distinct(artifacts, f'qualification-{attempt}-{arch}')
        check(artifact['workflow_run']['id'] == run_id and artifact['workflow_run']['head_sha'] == run['head_sha'],
              'artifact run')
        record = download(artifact, 'native.json')
        if record.get('transition') == 'replacement':
            bridge = distinct(job['steps'], 'Qualify fresh Web lifecycle writes and the published Caddy bridge')
            check(bridge['conclusion'] == 'success', 'managed journey skipped')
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
        yield record, dict(job=job['id'], artifact=artifact['id'], digest=artifact['digest'], size=artifact['size_in_bytes'])
