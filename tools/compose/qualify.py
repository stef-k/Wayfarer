"""Disposable integration of the real Compose substrate; requires Docker, Python3 and curl."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import platform
from pathlib import Path
import re
import secrets
import socket
import ssl
import subprocess
import tempfile
import time
import uuid
from urllib.parse import urlencode

ROOT = Path(__file__).resolve().parents[2]
BUNDLE = ROOT / 'deploy/compose'
TRIP = '64400000-0000-0000-0000-000000000001'


def run(*args, data=None, check=True):
    """Capture diagnostics without echoing protected stdin or secret contents."""
    result = subprocess.run(args, input=data, capture_output=True, text=True)
    if check and result.returncode:
        detail = '' if data is not None else result.stderr[-3000:]
        raise RuntimeError(f'{args[0]} failed ({result.returncode}): {detail}')
    return result


def managed_config(site):
    """Override only the ACME authority and maintenance timing, preserving the shipped site verbatim."""
    return ('{\n skip_install_trust\n acme_ca https://acme.example.org/acme/local/directory\n'
            ' acme_ca_root /etc/caddy/fixture-root.crt\n renew_interval 2s\n'
            ' renewal_window_ratio 0.5\n}\n' + site)


def assert_tls_owner(before, after):
    """Reject account or volume changes even during a split renewal observation."""
    for key in ('account', 'volumes'):
        assert before[key] and before[key] == after[key], f'ACME {key} changed'


def persisted_leaf(facts):
    """Only the certificate file demonstrates leaf rotation, independent of key and metadata writes."""
    return {path: digest for path, digest in facts['certificate'].items() if path.endswith('.crt')}


def assert_tls_transition(before, after, renewal=False):
    """Fail closed on lost owners/storage or conflated issuance, replacement and renewal."""
    assert_tls_owner(before, after)
    if renewal:
        assert persisted_leaf(before) != persisted_leaf(after), 'Persisted leaf did not renew'
        for key in ('fingerprint', 'serial'):
            assert before['leaf'][key] != after['leaf'][key], f'Served leaf {key} did not renew'
        assert ssl.cert_time_to_seconds(after['leaf']['notAfter']) > ssl.cert_time_to_seconds(before['leaf']['notAfter'])
    else:
        assert before['certificate'] == after['certificate'], 'Issued certificate changed on replacement'
        assert before['leaf'] == after['leaf'], 'Served leaf changed on replacement'


class Stack:
    """Own exactly one random Compose project and its temporary qualification files."""
    def __init__(self, directory, image, db_image, acme=False):
        self.directory = Path(directory)
        self.project = 'wayfarer-644-' + uuid.uuid4().hex[:10]
        self.image = image
        self.db_image = db_image
        self.env = self.directory / 'deployment.env'
        self.override = self.directory / 'test.yaml'
        self.password = secrets.token_hex(24) + '!aA9'
        self.mode = 'managed'
        self.port = None
        self.acme = acme

    def compose(self, *args, data=None, check=True):
        """Use production preflight; only tests override image identity and public TLS/ports."""
        return run(str(BUNDLE / 'compose.sh'), str(self.env), '-p', self.project,
                   '-f', str(self.override), *args, data=data, check=check)

    def sql(self, sql, database='wayfarer'):
        """Administer only the task-owned DB over its local Unix socket."""
        return self.compose('exec', '-T', 'db', 'psql', '-U', 'postgres', '-d', database,
                            '-At', '-v', 'ON_ERROR_STOP=1', data=sql).stdout.strip()

    def prepare(self):
        """Create disposable secrets, map the local built image, and retain production networking."""
        app_password = secrets.token_hex(32)
        for name, value in [('db-password', secrets.token_hex(32)), ('app-password', app_password),
                            ('db-app-password', app_password)]:
            path = self.directory / name
            path.write_text(value)
            path.chmod(0o600)
        # Ownership is real, not Compose uid/gid metadata (which cannot remap bind mounts).
        run('docker', 'run', '--rm', '--user', '0', '--network', 'none', '--entrypoint', 'sh',
            '-v', f'{self.directory}:/qualification', self.image, '-ec',
            'chown 1654:1654 /qualification/app-password; chown 999:999 /qualification/db-app-password')
        self.write_env()
        caddy = self.directory / 'Caddyfile'
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            self.port = listener.getsockname()[1]
        site = (BUNDLE / 'caddy/Caddyfile').read_text()
        caddy.write_text(managed_config(site) if self.acme else
            '{\n skip_install_trust\n https_port ' + str(self.port) + '\n}\n' +
            site.replace('{$PUBLIC_HOST} {', '{$PUBLIC_HOST} {\n\ttls internal'))
        # !override replaces production listeners rather than appending public test ports.
        self.override.write_text('services:\n  wayfarer:\n    image: ' + self.image +
            '\n    pull_policy: never\n  db:\n    image: ' + self.db_image +
            '\n    pull_policy: never\n  caddy:\n    ports: !override\n'
            f'      - "127.0.0.1:{self.port}:{443 if self.acme else self.port}"\n'
            '    networks:\n      edge:\n        aliases: [wayfarer.example.org]\n'
            f'    volumes:\n      - {caddy}:/etc/caddy/Caddyfile:ro\n')
        if self.acme:
            self.prepare_acme()

    def prepare_acme(self):
        """Use the pinned image as a local ACME CA; internal PKI belongs only to this fixture server."""
        image = re.search(r'image: (caddy@sha256:[a-f0-9]+)', (BUNDLE / 'compose.yaml').read_text()).group(1)
        authority = self.directory / 'acme.Caddyfile'
        authority.write_text('{\n skip_install_trust\n}\nacme.example.org {\n tls internal\n'
            ' acme_server {\n  lifetime 10m\n  challenges tls-alpn-01\n }\n}\n')
        (self.directory / 'ca.crt').touch()
        with self.override.open('a') as stream:
            stream.write(f'      - {self.directory}/ca.crt:/etc/caddy/fixture-root.crt:ro\n'
                f'  acme:\n    image: {image}\n    networks:\n      edge:\n'
                '        ipv4_address: 172.30.65.4\n        aliases: [acme.example.org]\n'
                f'    volumes:\n      - {authority}:/etc/caddy/Caddyfile:ro\n'
                '      - acme-data:/data\n      - acme-config:/config\n'
                'volumes:\n  acme-data:\n  acme-config:\n')

    def write_env(self):
        """Keep secrets outside interpolation and select a bounded host loopback endpoint."""
        native = {'x86_64': 'linux/amd64', 'aarch64': 'linux/arm64'}[platform.machine()]
        self.env.write_text(f'WAYFARER_PLATFORM={native}\nPUBLIC_HOST=wayfarer.example.org\nWAYFARER_DIGEST=sha256:{"0" * 64}\n'
            f'DB_DIGEST=sha256:{"0" * 64}\nPROXY_MODE={self.mode}\nEDGE_PREFIX=172.30.65\n'
            f'DB_PASSWORD_FILE={self.directory}/db-password\n'
            f'APP_PASSWORD_FILE={self.directory}/app-password\n'
            f'DB_APP_PASSWORD_FILE={self.directory}/db-app-password\n'
            'EXTERNAL_PROXY_ADDRESS=172.30.65.1\nLOOPBACK_ADDRESS=127.0.0.1\nLOOPBACK_PORT=18464\n')

    def config_checks(self):
        """Check both production topologies and reject malformed deployment inputs before launch."""
        original = self.env.read_text()
        for mode in ['managed', 'external']:
            self.mode = mode
            self.write_env()
            config = json.loads(run(str(BUNDLE / 'compose.sh'), str(self.env), 'config', '--format', 'json').stdout)
            services = config['services']
            assert not services['db'].get('ports')
            assert set(services['db']['networks']) == {'backend'}
            assert services['wayfarer']['read_only']
            if mode == 'managed':
                assert not services['wayfarer'].get('ports')
                assert set(services['caddy']['networks']) == {'edge'}
                assert not services['caddy'].get('secrets')
            else:
                assert 'caddy' not in services
                assert services['wayfarer']['ports'][0]['host_ip'] == '127.0.0.1'
        for old, new in [('WAYFARER_DIGEST=sha256:' + '0' * 64, 'WAYFARER_DIGEST=latest'),
                         ('DB_DIGEST=sha256:' + '0' * 64, 'DB_DIGEST=latest'),
                         ('DB_DIGEST=sha256:' + '0' * 64 + '\n', ''),
                         ('wayfarer.example.org', 'https://bad/path'), ('DB_PASSWORD_FILE=', 'UNKNOWN=')]:
            self.env.write_text(original.replace(old, new))
            assert run(str(BUNDLE / 'compose.sh'), str(self.env), 'config', check=False).returncode != 0
        self.mode = 'managed'
        self.env.write_text(original)

    def initialize(self):
        """Explicitly prepare writable volumes, then migrate, seed and protected bootstrap."""
        if self.acme:
            self.compose('up', '-d', 'acme')
            self.connect('acme')
        self.compose('up', '-d', '--wait', '--wait-timeout', '120', 'db')
        self.compose('run', '--rm', '--no-deps', '--user', '0', '--entrypoint', 'sh', 'wayfarer', '-ec',
            'chown 1654:1654 /var/lib/wayfarer /var/cache/wayfarer /var/log/wayfarer; '
            'chmod 700 /var/lib/wayfarer; chmod 750 /var/cache/wayfarer /var/log/wayfarer')
        assert self.sql("SELECT current_setting('server_version'), postgis_lib_version();") == '18.6 (Debian 18.6-1.pgdg12+2)|3.6.4'
        self.database_semantics()
        self.sql("""CREATE TABLE compose_db_probe (label citext UNIQUE, point geometry(Point,4326));
            INSERT INTO compose_db_probe VALUES ('Άλφα', ST_SetSRID(ST_MakePoint(23.7,37.9),4326));""")
        assert self.sql("SELECT rolsuper FROM pg_roles WHERE rolname='wayfarer';") == 'f'
        for command in [('database', 'migrate'), ('database', 'seed'), ('database', 'seed')]:
            self.compose('run', '--rm', '-T', 'wayfarer', *command)
        self.compose('run', '--rm', '-T', 'wayfarer', 'admin', 'bootstrap', 'compose-admin', '--stdin',
                     data=self.password + '\n')
        self.sql(f'''INSERT INTO "Trips" ("Id","UserId","Name","IsPublic","ShareProgressEnabled","UpdatedAt","CenterLat","CenterLon","Zoom","ContributionPolicy")
            SELECT '{TRIP}',"Id",'Compose qualification',true,false,now(),37.9,23.7,3,'CC-BY-4.0' FROM "AspNetUsers" WHERE "UserName"='compose-admin';''')
        # Private capture uses the existing User-area page; the synthetic owner needs that product role too.
        self.sql('''INSERT INTO "AspNetUserRoles" ("UserId","RoleId")
            SELECT u."Id",r."Id" FROM "AspNetUsers" u CROSS JOIN "AspNetRoles" r
            WHERE u."UserName"='compose-admin' AND r."Name"='User' ON CONFLICT DO NOTHING;''')
        self.sql('UPDATE "ApplicationSettings" SET "ProxyImageRateLimitEnabled"=true, "ProxyImageRateLimitPerMinute"=1, "UploadSizeLimitMB"=1;')
        self.compose('up', '-d', '--wait', '--wait-timeout', '180')
        self.connect()
        # Match the corrected immutable Caddy selected by the production substrate.
        assert self.compose('exec', '-T', 'caddy', 'caddy', 'version').stdout.startswith('v2.11.7 ')
        for service in ['db', 'caddy']:
            info = json.loads(run('docker', 'inspect', self.container(service)).stdout)[0]
            image_info = json.loads(run('docker', 'image', 'inspect', info['Image']).stdout)[0]
            assert image_info['Os'] == 'linux' and image_info['Architecture'] == {'x86_64': 'amd64', 'aarch64': 'arm64'}[platform.machine()]
            print(service + ': ' + info['Config']['Image'], flush=True)

    def database_semantics(self, database='wayfarer'):
        """Prove the selected locale, case semantics and spatial/extension contract, also after restore."""
        assert self.sql("SELECT datcollate, datctype FROM pg_database WHERE datname=current_database();",
                        database) == 'C.UTF-8|C.UTF-8'
        assert self.sql("SELECT 'Α'::citext = 'α'::citext, 'Ά'::citext = 'ά'::citext, "
                        "'É'::citext = 'é'::citext, 'E'::citext = 'É'::citext;", database) == 't|t|t|f'
        assert self.sql("SELECT string_agg(v, ',' ORDER BY v) "
                        "FROM (VALUES ('α'),('é'),('Α'),('E'),('É')) AS sample(v);", database) == 'E,É,é,Α,α'
        assert self.sql("SELECT extname || ':' || extversion FROM pg_extension "
                        "WHERE extname IN ('postgis','citext') ORDER BY extname;", database) == 'citext:1.8\npostgis:3.6.4'

    def container(self, service):
        """Resolve by Compose service identity; never depend on generated names."""
        return self.compose('ps', '-q', service).stdout.strip()

    def connect(self, authority=None):
        """Trust only the fixture root: the ACME server on AMD64, existing internal issuer otherwise."""
        container = self.container(authority or ('acme' if self.acme else 'caddy'))
        inspected = json.loads(run('docker', 'inspect', container).stdout)[0]
        if authority is None:
            client = json.loads(run('docker', 'inspect', self.container('caddy')).stdout)[0]
            self.port = next(binding[0]['HostPort'] for binding in client['NetworkSettings']['Ports'].values() if binding)
        for _ in range(30):
            copied = run('docker', 'cp', f'{container}:/data/caddy/pki/authorities/local/root.crt',
                         str(self.directory / 'ca.crt'), check=False)
            if copied.returncode == 0:
                if authority is not None or not self.acme:
                    return
                ready = self.curl('/health/ready', timeout=5, check=False)
                if ready.returncode == 0 and ready.stdout == 'ready':
                    return
            time.sleep(1)
        raise RuntimeError('Caddy fixture root or validated HTTPS readiness did not become available')

    def curl(self, path, *args, timeout=120, check=True, data=None):
        """Exercise the real TLS endpoint with CA validation and explicit disposable DNS."""
        return run('curl', '--silent', '--show-error', '--fail', '--noproxy', '*',
                   '--cacert', str(self.directory / 'ca.crt'), '--resolve',
                   f'wayfarer.example.org:{self.port}:127.0.0.1', '--max-time', str(timeout),
                   *args, f'https://wayfarer.example.org:{self.port}{path}', check=check, data=data)

    def tls_facts(self):
        """Read only validated leaf facts, selected file hashes and named-volume identities, never keys."""
        client = self.container('caddy')
        hashes = run('docker', 'exec', client, 'sh', '-ec',
            r'find /data/caddy/acme /data/caddy/certificates -type f -exec sha256sum {} \; | sort').stdout
        files = {path: digest for digest, path in (line.split(maxsplit=1) for line in hashes.splitlines())}
        account = {path: digest for path, digest in files.items() if '/users/' in path}
        certificate = {path: digest for path, digest in files.items() if '/certificates/' in path and
                       Path(path).name in {'wayfarer.example.org.crt', 'wayfarer.example.org.json', 'wayfarer.example.org.key'}}
        assert {Path(path).suffix for path in account} == {'.json', '.key'}, 'ACME account missing'
        assert {Path(path).suffix for path in certificate} == {'.json', '.crt', '.key'}, 'ACME certificate missing'
        inspected = json.loads(run('docker', 'inspect', client).stdout)[0]
        volumes = {mount['Destination']: mount['Name'] for mount in inspected['Mounts']
                   if mount['Destination'] in {'/data', '/config'} and mount['Type'] == 'volume'}
        assert set(volumes) == {'/data', '/config'}
        identities = json.loads(run('docker', 'volume', 'inspect', *volumes.values()).stdout)
        volumes = {target: {'name': name, 'createdAt': next(item['CreatedAt'] for item in identities if item['Name'] == name)}
                   for target, name in volumes.items()}
        context = ssl.create_default_context(cafile=str(self.directory / 'ca.crt'))
        with socket.create_connection(('127.0.0.1', int(self.port)), timeout=10) as connection:
            with context.wrap_socket(connection, server_hostname='wayfarer.example.org') as secure:
                observed = datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')
                certificate_info = secure.getpeercert()
                assert ('DNS', 'wayfarer.example.org') in certificate_info['subjectAltName']
                leaf = {'fingerprint': hashlib.sha256(secure.getpeercert(binary_form=True)).hexdigest(),
                        'serial': certificate_info['serialNumber'], 'san': certificate_info['subjectAltName'],
                        'subject': certificate_info['subject'], 'notBefore': certificate_info['notBefore'],
                        'notAfter': certificate_info['notAfter']}
        for path, expected in [('/health/live', 'live'), ('/health/ready', 'ready')]:
            assert self.curl(path).stdout == expected
        return {'account': account, 'certificate': certificate, 'volumes': volumes, 'leaf': leaf, 'observedAt': observed}

    def check_in(self, token, step):
        """Send a representative bearer check-in via protected stdin and verify its persisted owner."""
        count = '''SELECT count(*) FROM "Locations" l JOIN "AspNetUsers" u ON l."UserId"=u."Id" WHERE u."UserName"='compose-admin';'''
        before = int(self.sql(count))
        body = json.dumps({'latitude': 37.9 + step / 100, 'longitude': 23.7 + step / 100,
                           'timestamp': time.strftime('%Y-%m-%dT%H:%M:%SZ', time.gmtime()), 'accuracy': 10})
        response = self.curl('/api/location/check-in', '-H', '@-', '-H', 'Content-Type: application/json',
                             '--data-binary', body, data=f'Authorization: Bearer {token}\n')
        location_id = int(json.loads(response.stdout)['location']['id'])
        assert self.sql(f'''SELECT l."Id" FROM "Locations" l JOIN "AspNetUsers" u ON l."UserId"=u."Id"
            WHERE l."Id"={location_id} AND u."UserName"='compose-admin';''') == str(location_id)
        assert int(self.sql(count)) == before + 1
        for service in ('caddy', 'wayfarer'):
            logs = run('docker', 'logs', self.container(service))
            assert token not in logs.stdout + logs.stderr, 'Bearer leaked into routine container logs'
        logs = run('docker', 'exec', self.container('wayfarer'), 'sh', '-ec',
                   'find /var/log/wayfarer -type f -exec cat {} +').stdout
        assert token not in logs, 'Bearer leaked into application log files'
        return {'locationId': location_id, 'status': 200}

    def ingress(self):
        """Join mounted embed, two bearer updates and ACME persistence across one Caddy-only replacement."""
        token = secrets.token_urlsafe(32)
        self.sql(f'''UPDATE "AspNetUsers" SET "IsActive"=true,"IsTimelinePublic"=true,"PublicTimelineTimeThreshold"='now'
            WHERE "UserName"='compose-admin';
            INSERT INTO "ApiTokens" ("Name","TokenHash","CreatedAt","UserId")
            SELECT 'Wayfarer','{hashlib.sha256(token.encode()).hexdigest()}',now(),"Id"
            FROM "AspNetUsers" WHERE "UserName"='compose-admin';''')
        # Reuse the production image's version-coupled Node/Chromium payload, without host build tools.
        script = ROOT / 'tools/compose/managed_ingress.mjs'
        self.compose('exec', '-T', 'wayfarer', 'sh', '-c', 'cat > /tmp/wayfarer/managed_ingress.mjs', data=script.read_text())
        command = ['docker', 'exec', '-i', self.container('wayfarer'), '/app/.playwright/node/linux-x64/node',
                   '/tmp/wayfarer/managed_ingress.mjs']
        issued = self.tls_facts()
        print('Managed ACME issuance and validated hostname/live/ready passed; mounting Timeline embed', flush=True)
        process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        result = {'issued': issued}
        try:
            process.stdin.write(json.dumps({'origin': 'https://wayfarer.example.org', 'username': 'compose-admin'}) + '\n')
            process.stdin.flush()
            for action in ('first', 'replace', 'second', 'result'):
                message = json.loads(process.stdout.readline())
                assert message['action'] == action, f'Browser probe failed while awaiting {action}: {json.dumps(message)}'
                reply = {}
                if action in ('first', 'second'):
                    reply = self.check_in(token, 1 if action == 'first' else 2)
                    result[action] = reply
                elif action == 'replace':
                    client, peers = self.container('caddy'), [self.container(service) for service in ('db', 'wayfarer')]
                    self.compose('up', '-d', '--no-deps', '--force-recreate', '--wait', '--wait-timeout', '60', '--timeout', '5', 'caddy')
                    assert self.container('caddy') != client
                    assert [self.container(service) for service in ('db', 'wayfarer')] == peers
                    result['replaced'] = self.tls_facts()
                    assert_tls_transition(issued, result['replaced'])
                else:
                    result['browser'] = message['observation']
                process.stdin.write(json.dumps(reply) + '\n')
                process.stdin.flush()
            assert process.wait(timeout=15) == 0, 'Mounted browser qualification failed'
            assert token not in json.dumps(result), 'Bearer retained in qualification evidence'
        finally:
            if process.poll() is None:
                process.kill()
            process.communicate(timeout=15)
        return result

    def renewal(self, before):
        """Wait within a strict deadline for Caddy's own automatic maintenance to advance the served leaf."""
        print('Waiting for bounded automatic ACME renewal on the retained account', flush=True)
        until = time.monotonic() + 360
        while time.monotonic() < until:
            after = self.tls_facts()
            # File hashes precede the handshake. Renewal can split those two reads.
            assert_tls_owner(before, after)
            if (after['leaf']['fingerprint'] != before['leaf']['fingerprint'] and
                    persisted_leaf(after) != persisted_leaf(before)):
                assert_tls_transition(before, after, renewal=True)
                return after
            time.sleep(2)
        raise TimeoutError('Automatic ACME renewal did not advance both persisted and served leaves within 360 seconds')

    def browser_headers(self):
        """Prove exact application-owned framing headers survive this proxy without duplicates."""
        for suffix, embed in [('', False), ('?embed=true', True)]:
            raw = self.curl(f'/Public/Trips/{TRIP}{suffix}', '-D', '-', '-o', '/dev/null').stdout
            headers = {}
            for line in raw.splitlines():
                if ':' in line:
                    name, value = line.split(':', 1)
                    headers.setdefault(name.lower(), []).append(value.strip())
            assert headers.get('content-security-policy') == [
                'frame-ancestors *' if embed else "frame-ancestors 'self'"]
            assert headers.get('x-frame-options', []) == ([] if embed else ['SAMEORIGIN'])
            assert headers.get('x-content-type-options') == ['nosniff']
            assert headers.get('referrer-policy') == ['strict-origin-when-cross-origin']
        print(f'{self.mode}: exact ordinary/embed browser headers passed', flush=True)

    def rendering(self):
        """Exercise the same real application map-thumbnail and PDF routes on each native image."""
        self.curl(f'/Public/Trips/{TRIP}/MapSnapshot', '-o', str(self.directory / 'map.jpg'))
        assert (self.directory / 'map.jpg').read_bytes().startswith(b'\xff\xd8')
        self.curl(f'/Trip/ExportPdf/{TRIP}', '-o', str(self.directory / 'trip.pdf'))
        assert (self.directory / 'trip.pdf').read_bytes().startswith(b'%PDF')

    def functional(self):
        """Prove real public/static/export/SSE/browser routes through the managed proxy."""
        self.browser_headers()
        assert self.curl('/health/ready').stdout == 'ready'
        page = self.curl('/Public/Trips', '-H', 'X-Forwarded-Host: spoof.invalid',
                         '-H', 'X-Forwarded-Proto: http', '-H', 'X-Forwarded-For: 203.0.113.99').stdout
        assert f'https://wayfarer.example.org:{self.port}/Public/Trips/{TRIP}' in page
        assert self.curl('/css/site.css').stdout
        assert '<kml' in self.curl(f'/Trip/ExportWayfarerKml/{TRIP}').stdout
        # The positive grant is explicit; public viewing alone must never authorize downloads.
        self.sql(f'UPDATE "Trips" SET "ContributionPolicy"=\'view-only\' WHERE "Id"=\'{TRIP}\';')
        try:
            for route in ['ExportWayfarerKml', 'ExportGoogleMyMapsKml', 'ExportPdf', 'ExportProgress']:
                denied = self.curl(f'/Trip/{route}/{TRIP}?sessionId=view-only', '-o', '/dev/null', '-w', '%{http_code}', check=False)
                assert denied.stdout in {'302', '403', '404'}, denied.stdout
        finally:
            self.sql(f'UPDATE "Trips" SET "ContributionPolicy"=\'CC-BY-4.0\' WHERE "Id"=\'{TRIP}\';')
        stream = self.curl(f'/Trip/ExportProgress/{TRIP}?sessionId=compose', timeout=23, check=False)
        assert stream.returncode == 28 and ':\n\n' in stream.stdout, stream.stdout
        self.rendering()
        # Different forged client IPs must not escape the same real-client bucket.
        for spoof in ['203.0.113.98', '203.0.113.99']:
            response = self.curl(f'/Public/Trips/{TRIP}/MapSnapshot', '-H', f'X-Forwarded-For: {spoof}',
                                 '-o', '/dev/null', '-w', '%{http_code}', check=False)
            assert response.stdout == '429'
        logs = run('docker', 'logs', self.container('wayfarer')).stdout
        assert 'Map snapshot rate limit exceeded for IP: 172.30.65.1' in logs
        self.authenticate()
        self.upload_boundary()
        # The same real trip becomes private only inside this disposable qualification database.
        self.sql(f'UPDATE "Trips" SET "IsPublic"=false WHERE "Id"=\'{TRIP}\';')
        try:
            denied = self.curl(f'/Trip/ExportPdf/{TRIP}', '-o', '/dev/null', '-w', '%{http_code}', check=False)
            assert denied.stdout in {'302', '403', '404'}, denied.stdout
            self.curl(f'/Trip/ExportPdf/{TRIP}', '-b', str(self.directory / 'cookies'),
                      '-o', str(self.directory / 'private.pdf'))
            assert (self.directory / 'private.pdf').read_bytes().startswith(b'%PDF')
        finally:
            self.sql(f'UPDATE "Trips" SET "IsPublic"=true WHERE "Id"=\'{TRIP}\';')
        print('Managed TLS/page/static/spoofed-host/export/SSE/thumbnail/PDF passed', flush=True)

    def upload_boundary(self):
        """Prove a small configured application limit through real Caddy and normal form antiforgery."""
        cookies = str(self.directory / 'cookies')
        page = self.curl('/User/LocationImport/Upload', '-b', cookies, '-c', cookies).stdout
        token = re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"', page).group(1)
        upload = self.directory / 'history.csv'
        upload.write_text('timestamp,latitude,longitude\n2026-01-01T00:00:00Z,37.9,23.7\n')
        count = 'SELECT count(*) FROM "LocationImports";'
        before = int(self.sql(count))
        response = self.curl('/User/LocationImport/Upload', '-b', cookies,
            '-F', '__RequestVerificationToken=' + token, '-F', 'FileType=Csv',
            '-F', 'File=@' + str(upload), '-o', '/dev/null', '-w', '%{http_code}')
        assert response.stdout == '302', response.stdout
        assert int(self.sql(count)) == before + 1
        files = self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
            'find /var/lib/wayfarer/uploads/imports -type f | sort').stdout
        # Slightly exceed 1 MiB; no giant fixture or proxy body-size directive is needed.
        with upload.open('wb') as body:
            body.truncate(1024 * 1024 + 1)
        response = self.curl('/User/LocationImport/Upload', '-b', cookies,
            '-F', '__RequestVerificationToken=' + token, '-F', 'FileType=Csv',
            '-F', 'File=@' + str(upload), '-o', '/dev/null', '-w', '%{http_code}', check=False)
        assert response.stdout == '413', response.stdout
        assert int(self.sql(count)) == before + 1
        assert files == self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
            'find /var/lib/wayfarer/uploads/imports -type f | sort').stdout
        upload.unlink()
        print('Managed Caddy: valid upload staged once; oversized request 413 with no new file/row', flush=True)

    def authenticate(self):
        """Use the real antiforgery login and retain its encrypted cookie across replacement."""
        cookies = str(self.directory / 'cookies')
        page = self.curl('/Identity/Account/Login', '-c', cookies).stdout
        token = re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"', page).group(1)
        body = self.directory / 'login-body'
        body.write_text(urlencode({'Input.Username': 'compose-admin', 'Input.Password': self.password,
                                   '__RequestVerificationToken': token}))
        body.chmod(0o600)
        try:
            self.curl('/Identity/Account/Login', '-b', cookies, '-c', cookies,
                      '-H', 'Content-Type: application/x-www-form-urlencoded', '--data-binary', '@' + str(body))
        finally:
            body.unlink()
        assert self.curl('/Admin/Users', '-b', cookies, '-o', '/dev/null', '-w', '%{http_code}').stdout == '200'

    def identities(self):
        """Capture durable/key/upload identity separately from rebuildable cache and operational logs."""
        files = self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
            r'find /var/lib/wayfarer -type f -exec sha256sum {} \; | sort').stdout
        assert 'key-' in files and 'qualification-upload' in files
        return files, self.sql(f'''SELECT "Id","Name" FROM "Trips" WHERE "Id"='{TRIP}';''')

    def persistence(self):
        """Replace all state-owning containers; additionally prove a logical DB dump/restore."""
        self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
            'mkdir -p /var/lib/wayfarer/uploads/imports; '
            'printf durable > /var/lib/wayfarer/uploads/imports/qualification-upload; '
            'test -n "$(find /var/cache/wayfarer -type f -name "*.jpg")"; '
            'test -n "$(find /var/log/wayfarer -type f)"')
        before = self.identities()
        tls = run('docker', 'exec', self.container('caddy'), 'sh', '-ec',
                  r'find /data -type f -exec sha256sum {} \; | sort').stdout
        self.compose('up', '-d', '--force-recreate', '--wait', '--wait-timeout', '180', 'wayfarer', 'caddy')
        self.connect()
        assert self.identities() == before
        assert tls == run('docker', 'exec', self.container('caddy'), 'sh', '-ec',
                          r'find /data -type f -exec sha256sum {} \; | sort').stdout
        self.compose('stop', 'caddy', 'wayfarer')
        self.compose('up', '-d', '--force-recreate', '--wait', '--wait-timeout', '120', 'db')
        self.compose('up', '-d', '--wait', '--wait-timeout', '180')
        self.connect()
        assert self.identities() == before
        assert self.curl('/Admin/Users', '-b', str(self.directory / 'cookies'),
                         '-o', '/dev/null', '-w', '%{http_code}').stdout == '200'
        # Backup tools run inside the selected PG18 image; restore into another disposable DB.
        self.compose('exec', '-T', 'db', 'sh', '-ec',
            'pg_dump -U postgres -Fc wayfarer > /tmp/qualification.dump; '
            'createdb -U postgres restored; pg_restore -U postgres --exit-on-error -d restored /tmp/qualification.dump; '
            'rm /tmp/qualification.dump')
        assert self.sql(f'''SELECT "Name" FROM "Trips" WHERE "Id"='{TRIP}';''', 'restored') == 'Compose qualification'
        self.database_semantics('restored')
        assert self.sql("SELECT ST_AsEWKT(point) FROM compose_db_probe WHERE label='άλφα';",
                        'restored') == 'SRID=4326;POINT(23.7 37.9)'
        self.sql('DROP DATABASE restored;', 'postgres')
        print('DB/key ring/cookie/durable upload/TLS persistence and logical restore passed', flush=True)

    def exposure(self):
        """Assert actual runtime mounts, privilege, publication and network boundaries."""
        for service in ['db', 'wayfarer', 'caddy']:
            cid = self.container(service)
            info = json.loads(run('docker', 'inspect', cid).stdout)[0]
            assert not info['HostConfig']['Privileged']
            assert all(m['Destination'] != '/var/run/docker.sock' for m in info['Mounts'])
            if service != 'caddy':
                assert not any(info['NetworkSettings']['Ports'].values())
            else:
                assert len(info['NetworkSettings']['Networks']) == 1
                assert not any(m['Destination'].startswith('/run/secrets') for m in info['Mounts'])
            if service == 'wayfarer':
                assert info['HostConfig']['ReadonlyRootfs']
                assert self.compose('exec', '-T', service, 'id', '-u').stdout.strip() == '1654'
                diff = run('docker', 'diff', cid).stdout
                assert set(diff.splitlines()) <= {'C /run', 'A /run/secrets', 'A /run/secrets/app-password',
                    'C /usr', 'C /usr/sbin', 'A /usr/sbin/docker-init'}, diff
        print('Managed network/mount/non-root/read-only exposure assertions passed', flush=True)

    def external(self):
        """Switch modes and qualify a real host-native proxy against the loopback endpoint."""
        run('docker', 'cp', self.container('caddy') + ':/usr/bin/caddy', str(self.directory / 'caddy'))
        self.compose('stop', 'caddy', 'wayfarer')
        self.compose('rm', '-f', 'caddy')
        self.mode = 'external'
        self.write_env()
        self.compose('up', '-d', '--wait', '--wait-timeout', '180')
        info = json.loads(run('docker', 'inspect', self.container('wayfarer')).stdout)[0]
        assert info['NetworkSettings']['Ports']['8080/tcp'][0]['HostIp'] == '127.0.0.1'
        assert not self.container('caddy')
        # Run the pinned Caddy binary as a separate, unprivileged host-native proxy.
        # This proves the real loopback/NAT hop rather than simulating headers with curl.
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            self.port = listener.getsockname()[1]
        config = self.directory / 'external.Caddyfile'
        config.write_text('{\n admin off\n skip_install_trust\n auto_https disable_redirects\n}\n'
            f'https://wayfarer.example.org:{self.port} {{\n bind 127.0.0.1\n tls internal\n'
            ' reverse_proxy 127.0.0.1:18464\n}\n')
        with (self.directory / 'external.log').open('w') as log:
            process = subprocess.Popen([str(self.directory / 'caddy'), 'run', '--config', str(config),
                '--adapter', 'caddyfile'], stdout=log, stderr=log,
                env={'HOME': str(self.directory), 'XDG_DATA_HOME': str(self.directory / 'external-data'),
                     'XDG_CONFIG_HOME': str(self.directory / 'external-config')})
            try:
                ca = self.directory / 'external-data/caddy/pki/authorities/local/root.crt'
                for _ in range(30):
                    if ca.exists():
                        (self.directory / 'ca.crt').write_bytes(ca.read_bytes())
                        break
                    assert process.poll() is None, 'External proxy exited during startup'
                    time.sleep(1)
                self.browser_headers()
                assert self.curl('/health/ready').stdout == 'ready'
                page = self.curl('/Public/Trips', '-H', 'X-Forwarded-Proto: http',
                                 '-H', 'X-Forwarded-Host: spoof.invalid').stdout
                assert f'https://wayfarer.example.org:{self.port}/Public/Trips/{TRIP}' in page
                assert '<kml' in self.curl(f'/Trip/ExportWayfarerKml/{TRIP}').stdout
                assert self.identities()[1].endswith('Compose qualification')
            finally:
                process.terminate()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
                    raise
        print('External host-native TLS proxy/loopback/forwarding/persistence passed', flush=True)

    def cleanup(self):
        """Remove only resources labelled for this random project; no down -v or global prune."""
        self.mode = 'managed'
        self.write_env()
        self.compose('down', '--remove-orphans', check=False)
        for kind in ['container', 'network', 'volume']:
            ids = run('docker', kind, 'ls', '-q', '--filter', f'label=com.docker.compose.project={self.project}').stdout.split()
            if ids:
                run('docker', kind, 'rm', *ids)


def main():
    """Run the bounded integration; retain failure logs without printing secret values."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--native-only', action='store_true', help='Qualify the native DB/image boundary without the architecture-neutral lifecycle matrix.')
    parser.add_argument('--image', required=True, help='locally built image ID from image dry-run')
    parser.add_argument('--db-image', required=True, help='locally built DB image ID from deploy/compose/db')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='wayfarer-compose-') as directory:
        stack = Stack(directory, args.image, args.db_image,
                      acme=not args.native_only and platform.machine() == 'x86_64')
        try:
            stack.prepare()
            stack.config_checks()
            stack.initialize()
            if args.native_only:
                stack.rendering()
                return
            ingress = stack.ingress() if stack.acme else None
            stack.functional()
            stack.exposure()
            if ingress:
                ingress['renewed'] = stack.renewal(ingress['replaced'])
                print(json.dumps({'managedAcmeIngress': ingress}), flush=True)
            stack.persistence()
            stack.external()
        except Exception:
            # Logs may include operator content; keep captured material local, never dump secrets to CI.
            print(stack.compose('ps', check=False).stdout)
            raise
        finally:
            stack.cleanup()


if __name__ == '__main__':
    main()
