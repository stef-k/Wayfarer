"""Corroborate managed Caddy service, durable mounts and fixture TLS observations."""
from datetime import timezone
import re
import ssl
from uuid import UUID

from receipt_evidence import archives, check, instant


def service(proxy, manifest, project, directory, config, version):
    """Match CaddyReplacement.VerifyProxy and VerifyImageAsync against retained inspect output."""
    labels = proxy['labels']
    digest = manifest['Images']['CaddyDigest']
    check(proxy['version'].startswith(version + ' ') and proxy['reference'] == 'caddy@' + digest
          and proxy['platform'] == manifest['Platform'] and re.fullmatch('[a-f0-9]{64}', proxy['containerId'])
          and labels['com.docker.compose.service'] == 'caddy' and labels['com.docker.compose.project'] == project
          and labels['com.docker.compose.project.working_dir'] == directory
          and labels['com.docker.compose.image'] == proxy['imageId'] == digest
          and proxy['command'] == ['caddy', 'run', '--config', '/etc/caddy/Caddyfile', '--adapter', 'caddyfile'],
          'proxy service or payload')
    mounts = {row['Destination']: row for row in proxy['mounts']}
    path = '/etc/caddy/Caddyfile'
    check(len(proxy['mounts']) == 3 and set(mounts) == {'/data', '/config', path}
          and mounts[path]['Type'] == 'bind' and mounts[path]['RW'] is False
          and mounts[path]['Source'] == config, 'proxy configuration mount')
    stores = {}
    for role in ('data', 'config'):
        volume = mounts['/' + role]
        check(volume['Type'] == 'volume' and volume['Name'] == project + '_caddy-' + role and volume['RW'] is True,
              'proxy storage mount')
        stores['/' + role] = (volume['Name'], volume['Source'])
    return stores


def tls_state(record, stores, host):
    """Validate fixture inventories. The producer compares the PEM leaf with the served DER at capture."""
    tls = record['tls']
    check(all(isinstance(tls[key], dict) for key in ('account', 'certificate', 'volumes', 'leaf')), 'TLS observations')
    issuer = 'acme-v02.api.letsencrypt.org'
    account = f'/data/caddy/acme/{issuer}-directory/users/default/default'
    cert = f'/data/caddy/certificates/{issuer}-directory/{host}/{host}'
    check(record['localAccount'].startswith(f'https://{issuer}/acme/local/account/')
          and set(tls['account']) == {account + '.json', account + '.key'}
          and set(tls['certificate']) == {cert + ext for ext in ('.crt', '.json', '.key')}
          and all(re.fullmatch('[a-f0-9]{64}', value) for group in ('account', 'certificate')
                  for value in tls[group].values()), 'ACME account or certificate inventory')
    volumes = tls['volumes']
    check(set(volumes) == set(stores) and all(volumes[path]['name'] == name and
          instant(volumes[path]['createdAt']) <= instant(record['sourceProxy']['startedAt'])
          for path, (name, _) in stores.items()), 'TLS volume identity')
    leaf = tls['leaf']
    check(['DNS', host] in leaf['san'] and re.fullmatch('[a-f0-9]{64}', leaf['fingerprint'])
          and re.fullmatch('[A-Fa-f0-9]+', leaf['serial'])
          and ssl.cert_time_to_seconds(leaf['notBefore']) < ssl.cert_time_to_seconds(leaf['notAfter']),
          'served certificate')


def outcomes(record, start=None, end=None):
    """Compare database, proxy and handshake observations inside their own journey intervals."""
    first, retry = archives(record)
    accepted = record['acceptedProxy']
    exposed = instant(accepted['startedAt'])
    observed = instant(record['tls']['observedAt'])
    check(instant(record['sourceProxy']['startedAt']) <= observed <= first < retry <= exposed,
          'TLS or proxy outside service lifetime')
    leaf = record['tls']['leaf']
    when = observed[0].replace(tzinfo=timezone.utc).timestamp()
    check(ssl.cert_time_to_seconds(leaf['notBefore']) <= when < ssl.cert_time_to_seconds(leaf['notAfter']),
          'certificate invalid at handshake')
    policy = accepted['restart']
    intended = record['acceptedReceipt']['ServiceRestartPolicies']['caddy']
    actual = policy['Name']
    if actual == 'on-failure':
        actual += ':' + str(policy['MaximumRetryCount'])
    check(actual == intended, 'accepted proxy restart policy')
    if start is not None:
        check(start <= instant(record['sourceProxy']['startedAt']) <= exposed <= end, 'proxy outside execution')
    if record.get('transition') == 'planning':
        return
    for journey, proxy in ((record, accepted), (record['fresh'], record['fresh']['proxy'])):
        write = journey['create']
        receipt = write['receipt']
        region = UUID(write['regionId'])
        check(region.int and region == UUID(receipt['result']['fallbackRegionId']), 'persisted Region')
        before, after = instant(write['startedAt']), instant(write['acknowledgedAt'])
        service_start = instant(proxy['startedAt'])
        check(service_start <= before <= instant(receipt['completedAtUtc']) <= after
              and before <= instant(receipt['result']['updatedAtUtc']) <= after, 'create outside exposure')
        if start is not None:
            check(start <= service_start and after <= end, 'write outside execution')


def replacement(record, source, target):
    """Join the two held captures to the interrupted, restored and accepted managed services."""
    first, retry = archives(record)
    interrupted, accepted = record['interruptedReceipt'], record['acceptedReceipt']
    plan = interrupted['Plan']
    project = plan['Current']['Project']
    root = plan['Root']
    before, during, restored, after = (record[key + 'Proxy'] for key in ('source', 'target', 'recovered', 'accepted'))
    check(instant(before['startedAt']) <= first <= instant(during['startedAt']) <= instant(restored['startedAt'])
          <= retry <= instant(after['startedAt']) and before['containerId'] in interrupted['RestartPolicies']
          and during['containerId'] in interrupted['Containers'] and restored['containerId'] in accepted['RestartPolicies']
          and after['containerId'] in accepted['Containers'] and before['restart'] == restored['restart'] == after['restart'],
          'proxy activation or restore continuity')
    old, new = plan['Current']['Bundle'], plan['Target']['Bundle']
    stores = service(before, source, project, old, old + '/caddy/Caddyfile', 'v2.11.4')
    tls_state(record, stores, plan['Current']['Hostname'])
    for proxy, mode, operation, kind in (
            (during, 'planning', record['interruptedOperation'], 'update'),
            (restored, 'closed', record['restoredReceipt']['RestoreOperation'], 'restore'),
            (after, 'planning', record['acceptedOperation'], 'update')):
        config = root + '/wayfarer-trip-dispatch-5-' + mode + '.Caddyfile'
        manifest, directory, version = (source, old, 'v2.11.4') if mode == 'closed' else (target, new, 'v2.11.7')
        files = [directory + '/compose.yaml']
        if proxy is not during:
            files.append(root + '/storage-generations/' + accepted['Plan']['Current']['StorageGeneration'] + '/compose.json')
        files.append(f'{root}/{kind}-plans/{UUID(operation).hex}/exposure.yaml')
        check(service(proxy, manifest, project, directory, config, version) == stores
              and proxy['labels']['com.docker.compose.project.config_files'].split(',') == files, 'proxy continuity')
    fresh = record['fresh']['proxy']
    labels = fresh['labels']
    directory = labels['com.docker.compose.project.working_dir']
    suffix = '/releases/' + record['targetOwner']['Name']
    check(directory.endswith(suffix) and labels['com.docker.compose.project'] != project, 'fresh installation')
    service(fresh, target, labels['com.docker.compose.project'], directory,
            directory.removesuffix(suffix) + '/wayfarer-trip-dispatch-5-planning.Caddyfile', 'v2.11.7')
