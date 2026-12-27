"""Disposable #648 operator journey; test-only TLS and root host-file ownership via Docker.

Requires published self-contained CLI, Docker/Compose, openssl and curl on the test
runner. The target host product requires neither Python nor these test utilities.
"""
import argparse
import json
import os
from pathlib import Path
import re
import secrets
import selectors
import shutil
import subprocess
import socket
import tempfile
import time
import uuid
from urllib.parse import urlencode

ROOT = Path(__file__).resolve().parents[2]
# No .NET, Python or Node in this execution host; CLI must supply its own runtime.
HOST = 'ubuntu@sha256:008173c23f95b170204355c12626cb5a965d779a7e1283b09e9cffbb1bf33ca3'
# External HTTPS fixtures belong to qualification, outside product lifecycle ownership.
QUALIFICATION_PROXY_LABEL = 'wayfarer.qualification-https-proxy'


def release_ingress_floor(manifest):
    """Use the same compiled version and migration boundaries as the setup operator."""
    application = manifest['Application']
    if tuple(map(int, application['CompiledVersion'].split('.'))) >= (1, 9, 24):
        if not {'20261129120000_SegmentProviderDurationBasis', '20261227092853_TripReplacement'}.issubset(application['Migrations']):
            raise ValueError('Missing Trip replacement capability')
        return 5
    if '20261129120000_SegmentProviderDurationBasis' in application['Migrations']:
        return 4
    return None


def external_tls_policy(policy, tls_directory, port, loopback):
    """Add fixture trust and binding at the site while preserving generated global options and routes."""
    options, separator, routes = policy.partition('{$PUBLIC_HOST} {\n')
    assert separator, 'Generated external ingress policy is missing its site block'
    options = options.strip() or '{\n\tadmin off\n}'
    assert options.startswith('{\n') and options.endswith('\n}')
    site = f'https://wayfarer.example.org:{port} {{\n\tbind 127.0.0.1\n'
    site += f'\ttls {tls_directory}/tls.crt {tls_directory}/tls.key\n'
    return (options[:-1] + '\tauto_https disable_redirects\n}\n\n' + site +
            routes.replace('{$WAYFARER_UPSTREAM}', f'127.0.0.1:{loopback}'))


STREAM_LIMIT = 2 * 1024 * 1024
STDERR_TAIL_LIMIT = 64 * 1024


class CommandUnavailable(RuntimeError):
    """The client could not be observed through completion. Keep only a bounded partial result."""

    def __init__(self, result):
        super().__init__('Fixture command unavailable')
        self.result = result


class StderrTail:
    """Track whether overflow remains contiguous and where a disjoint tail starts."""

    def __init__(self):
        self.data = bytearray()
        self.discarded = False
        self.line_start = False

    def append(self, overflow):
        """Remember the boundary before evicting bytes, even on a later read failure."""
        self.data.extend(overflow)
        if len(self.data) > STDERR_TAIL_LIMIT:
            self.discarded = True
            self.line_start = self.data[-STDERR_TAIL_LIMIT - 1] == ord('\n')
            del self.data[:-STDERR_TAIL_LIMIT]

    def attach(self, prefix):
        """Invalidate a cut prefix line and skip only an incomplete first tail line."""
        if self.discarded:
            prefix.extend(b'\xff\n')
            if not self.line_start:
                prefix.extend(self.data.partition(b'\n')[2])
                return
        prefix.extend(self.data)


def drain(process, pending, buffers, deadline):
    """Drain both pipes fairly. Retain the prefix and a small stderr tail for late operator results."""
    remaining = 64 * 1024 * 1024
    with selectors.DefaultSelector() as selector:
        for index, pipe in enumerate((process.stdout, process.stderr)):
            selector.register(pipe, selectors.EVENT_READ, index)
        if pending:
            selector.register(process.stdin, selectors.EVENT_WRITE)
        while selector.get_map():
            left = deadline - time.monotonic()
            if left <= 0:
                return 'timeout'
            for key, _ in selector.select(left):
                if key.fileobj is process.stdin:
                    try:
                        pending = pending[os.write(key.fd, pending[:4096]):]
                    except BrokenPipeError:
                        pending = b''
                    if not pending:
                        selector.unregister(key.fd)
                        process.stdin.close()
                    continue
                chunk = os.read(key.fd, 65536)
                if not chunk:
                    selector.unregister(key.fd)
                    continue
                remaining -= len(chunk)
                buffer = buffers[key.data]
                room = STREAM_LIMIT + 1 - len(buffer)
                buffer.extend(chunk[:room])
                if key.fileobj is process.stderr and len(chunk) > room:
                    buffers[2].append(chunk[room:])
                if remaining < 0:
                    return 'output-limit'
    process.wait(timeout=max(0, deadline - time.monotonic()))
    return 'completed'


def capture(args, *, data, timeout):
    """Record the client exit before forced shutdown. A killed client cannot attest to operator completion."""
    deadline = time.monotonic() + (timeout if timeout is not None else 1800)
    pending = memoryview(data.encode() if data else b'')
    stdout, stderr, tail = bytearray(), bytearray(), StderrTail()
    process = None
    status = 'launch'
    try:
        process = subprocess.Popen(args, stdin=subprocess.PIPE if pending else subprocess.DEVNULL,
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, bufsize=0)
        status = 'stream'
        status = drain(process, pending, (stdout, stderr, tail), deadline)
    except subprocess.TimeoutExpired:
        status = 'timeout'
    except OSError:
        pass
    finally:
        code = process.poll() if process else None
        if process:
            for pipe in (process.stdin, process.stdout, process.stderr):
                if pipe:
                    pipe.close()
            if code is None:
                try:
                    process.kill()
                    process.wait(timeout=3)
                except (OSError, subprocess.TimeoutExpired):
                    status += '-cleanup-uncertain'
    truncated = max(len(stdout), len(stderr)) > STREAM_LIMIT
    tail.attach(stderr)
    try:
        text = stdout.decode()
        invalid = False
    except UnicodeDecodeError:
        text = stdout.decode(errors='replace')
        invalid = True
    result = subprocess.CompletedProcess(args, code, text, stderr.decode(errors='replace'))
    result.invalid_stdout = invalid
    result.completion = status
    result.truncated = truncated
    if status != 'completed':
        raise CommandUnavailable(result)
    return result


def run(*args, data=None, check=True, timeout=None):
    """Never echo protected stdin or the credential-bearing authentication body."""
    result = capture(args, data=data, timeout=timeout)
    if check and result.returncode:
        raise RuntimeError(f'Fixture command failed (exit={result.returncode})')
    if check and getattr(result, 'truncated', False):
        raise CommandUnavailable(result)
    return result


class Journey:
    """One random project and one temporary directory; production/native state is never selected."""
    def __init__(self, directory, executable, digest):
        self.directory = Path(directory)
        self.bundle = self.directory / 'bundle'
        # Public acquisition fixtures may supply runner CA roots alongside the local TLS certificate.
        self.trusted_ca = self.bundle / 'caddy/tls.crt'
        self.install = self.directory / 'installation'
        self.project = 'wayfarer-648-' + uuid.uuid4().hex[:10]
        # Own the operator copy so prepare() establishes native executable authority without changing build outputs.
        self.executable = self.directory / 'wayfarerctl'
        shutil.copy2(Path(executable).resolve(), self.executable)
        self.executable.chmod(0o555)
        self.digest = digest
        self.password = secrets.token_hex(32) + '!aA9'
        # External ingress belongs outside both the product's labels and its near-name ownership namespace.
        self.proxy = 'qualification-https-proxy-' + self.project
        self.port = self.free_port()
        self.loopback = self.free_port()
        endpoint = run('docker', 'context', 'inspect', '--format', '{{.Endpoints.docker.Host}}').stdout.strip()
        if not endpoint.startswith('unix://'):
            raise RuntimeError('qualification requires a local Unix-socket daemon')
        self.socket = endpoint.removeprefix('unix://')
        # The plain-host fixture sees the same local volume inodes as a real root operator.
        self.docker_volumes = run('docker', 'info', '--format', '{{.DockerRootDir}}').stdout.strip() + '/volumes'
        self.plugin = next(path for path in [Path('/usr/libexec/docker/cli-plugins'), Path('/usr/lib/docker/cli-plugins')]
                           if (path / 'docker-compose').exists())

    @staticmethod
    def free_port():
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            return listener.getsockname()[1]

    def host(self, *args, data=None, check=True, timeout=None):
        """Host-network fixture checks actual Docker listeners; socket access is test-runner-only."""
        return run('docker', 'run', '--rm', '-i', '--network', 'host',
                   '--add-host', 'wayfarer.example.org:127.0.0.1',
                   '-e', f'SSL_CERT_FILE={self.trusted_ca}',
                   '-v', f'{self.directory}:{self.directory}',
                   '-v', f'{self.executable}:/ctl/wayfarerctl:ro',
                   '-v', '/usr/bin/docker:/usr/bin/docker:ro',
                   '-v', f'{self.directory}/docker-test:/usr/local/bin/docker:ro',
                   '-e', f'WAYFARER_TEST_FAILURE={self.directory}/failure',
                   '-v', f'{self.plugin}:/usr/libexec/docker/cli-plugins:ro',
                   '-v', f'{self.socket}:/var/run/docker.sock',
                   '-v', f'{self.docker_volumes}:{self.docker_volumes}:ro', HOST, *args, data=data, check=check, timeout=timeout)

    def ctl(self, *args, data=None, check=True, timeout=None):
        """All ordinary work goes through the actual published operator executable."""
        started = time.monotonic()
        try:
            result = self.host('/ctl/wayfarerctl', '--deployment-root', str(self.install), *args,
                               data=data, check=False, timeout=timeout)
        except CommandUnavailable as error:
            self.command_outcome(args, started, error.result)
            raise
        self.command_outcome(args, started, result)
        if check and result.returncode:
            raise RuntimeError(f'Operator command failed (exit={result.returncode})')
        if getattr(result, 'truncated', False):
            raise CommandUnavailable(result)
        assert self.password not in result.stdout + result.stderr
        return result

    def command_outcome(self, args, started, result):
        """Managed fixtures project fixed outcomes before a checked command fails."""

    def compose(self, *args):
        """Observe the installed canonical bundle and its active release/storage generation."""
        config = json.loads(self.host('cat', str(self.install / 'installation.json')).stdout)
        bundle = Path(config['Bundle'])
        authority = config.get('Release')
        retained_env = self.install / 'deployment-generations' / authority['Fingerprint'] / 'deployment.env' if authority else None
        environment = retained_env if retained_env and self.host('test', '-f', str(retained_env), check=False).returncode == 0 else self.install / 'deployment.env'
        generation = config.get('StorageGeneration')
        overlay = ['-f', str(self.install / 'storage-generations' / generation / 'compose.json')] if generation else []
        mode = ['-f', str(bundle / 'external.yaml')] if config['Mode'] == 'external' else ['--profile', 'managed']
        return self.host('docker', 'compose', '--project-name', self.project, '--env-file',
                         str(environment), '-f', str(bundle / 'compose.yaml'),
                         *mode, *overlay, *args).stdout

    def prepare_docker_adapter(self):
        """Reuse child-process fault boundaries without changing operator or bundle bytes."""
        # Inject faults only at the child-process seam; the published CLI is unmodified.
        wrapper = self.directory / 'docker-test'
        wrapper.write_text("""#!/bin/sh
point=$(cat "$WAYFARER_TEST_FAILURE" 2>/dev/null || true)
case "$point:$*" in
  restore-cancel:*" restore-database")
    /usr/bin/docker "$@" || exit $?
    printf ready > "$WAYFARER_TEST_FAILURE.ready"
    while ! test -e "$WAYFARER_TEST_FAILURE.go"; do sleep 0.1; done
    exit 0 ;;
  restore-files:*" restore-files")
    remaining=$#
    while test "$remaining" -gt 0; do
      value=$1; shift
      case "$value" in *:/candidate) value="$value:ro" ;; esac
      set -- "$@" "$value"
      remaining=$((remaining-1))
    done ;;
  restore-validation:*"-inspect "*" /inspection.dll")
    remaining=$#
    while test "$remaining" -gt 0; do
      value=$1; shift
      case "$value" in --env=Database__PasswordFile=*) value=--env=Database__PasswordFile=/missing-credential ;; esac
      set -- "$@" "$value"
      remaining=$((remaining-1))
    done ;;
  restore-restart-death:*" update --restart=unless-stopped "*)
    /usr/bin/docker "$@" || exit $?
    kill -KILL "$PPID"
    exit 137 ;;
  restore-capacity:*"-restore-capacity-"*)
    # Real bounded filesystem is substituted only for the read-only capacity probe mount.
    remaining=$#
    while test "$remaining" -gt 0; do
      value=$1; shift
      case "$value" in type=bind,source=*,target=/storage,readonly)
        value="type=bind,source=$(dirname "$WAYFARER_TEST_FAILURE")/capacity-small,target=/storage,readonly" ;;
      esac
      set -- "$@" "$value"
      remaining=$((remaining-1))
    done ;;
  restore-pointer:*" create --force-recreate --pull never db wayfarer") exit 1 ;;
  restore-writer:*" up -d --no-recreate --pull never --wait --wait-timeout 180 wayfarer")
    /usr/bin/docker "$@" || exit $?
    exit 1 ;;
  seed:*" database seed"|doctor:*" healthcheck") exit 1 ;;
  admin:*" admin bootstrap admin --stdin"|web:*" 180 wayfarer")
    /usr/bin/docker "$@" || exit $?
    exit 1 ;;
esac
exec /usr/bin/docker "$@"
""")
        wrapper.chmod(0o755)

    def prepare(self):
        """Copy production substrate; replace only TLS provisioning for a safe local certificate."""
        self.prepare_docker_adapter()
        shutil.copytree(ROOT / 'deploy/compose', self.bundle)
        self.prepare_tls()
        caddy = self.bundle / 'caddy/Caddyfile'
        caddy.write_text(caddy.read_text().replace('{$PUBLIC_HOST} {', '{$PUBLIC_HOST} {\n tls /etc/caddy/tls.crt /etc/caddy/tls.key'))
        compose = self.bundle / 'compose.yaml'
        compose.write_text(compose.read_text().replace('      - ./caddy/Caddyfile:',
            '      - ./caddy/tls.crt:/etc/caddy/tls.crt:ro\n      - ./caddy/tls.key:/etc/caddy/tls.key:ro\n      - ./caddy/Caddyfile:'))
        self.host('sh', '-ec', f'chown -R 0:0 {self.directory}; chmod 700 {self.directory}')
        absent = self.host('sh', '-ec', 'test ! -d /usr/share/dotnet; ! command -v dotnet; ! command -v python3; ! command -v node')
        assert absent.returncode == 0
        assert 'wayfarerctl' in self.ctl('version').stdout

    def prepare_public(self, faults=False):
        """Prepare plain-host trust and external TLS while preserving all published payloads."""
        if faults:
            self.prepare_docker_adapter()
        else:
            wrapper = self.directory / 'docker-test'
            wrapper.write_text('#!/bin/sh\nexec /usr/bin/docker "$@"\n')
            wrapper.chmod(0o555)
        self.prepare_tls()
        # Actual public acquisition needs runner CA roots as well as fixture TLS trust.
        self.trusted_ca = self.directory / 'public-and-fixture-ca.pem'
        self.trusted_ca.write_text(Path('/etc/ssl/certs/ca-certificates.crt').read_text() +
                                   (self.bundle / 'caddy/tls.crt').read_text())
        self.host('sh', '-ec', f'chown -R 0:0 {self.directory}; chmod 700 {self.directory}')
        self.host('sh', '-ec', 'test ! -d /usr/share/dotnet; ! command -v dotnet; ! command -v python3; ! command -v node')

    def prepare_tls(self):
        """Fixture-only external TLS; public release templates and executable bytes remain untouched."""
        (self.bundle / 'caddy').mkdir(parents=True, exist_ok=True)
        run('openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
            '-subj', '/CN=wayfarer.example.org', '-addext', 'subjectAltName=DNS:wayfarer.example.org',
            '-keyout', str(self.bundle / 'caddy/tls.key'), '-out', str(self.bundle / 'caddy/tls.crt'))
    def start_proxy(self, digest='sha256:eb4d35b7452d1ab6171fbdbe8d9275b2301dad6dad92115d91e19fb9b24d510f', dispatch_policy=None):
        """Route real Identity/health traffic through the existing fixture-controlled HTTPS origin."""
        if getattr(self, 'release_proxy_started', False):
            return
        proxy = self.bundle / 'caddy' / ('ExternalTest-' + self.project)
        if dispatch_policy is None:
            policy = '{\n auto_https disable_redirects\n}\nhttps://wayfarer.example.org:' + str(self.port) + (
                ' {\n bind 127.0.0.1\n tls /etc/caddy/tls.crt /etc/caddy/tls.key\n reverse_proxy 127.0.0.1:' + str(self.loopback) + '\n}\n')
        else:
            policy = external_tls_policy(dispatch_policy, '/etc/caddy', self.port, self.loopback)
        self.host('tee', str(proxy), data=policy)
        run('docker', 'run', '-d', '--name', self.proxy, '--network', 'host',
            '--label', f'{QUALIFICATION_PROXY_LABEL}={self.project}',
            '-v', f'{self.bundle}/caddy:/etc/caddy:ro', 'caddy@' + digest,
            'caddy', 'run', '--config', '/etc/caddy/' + proxy.name, '--adapter', 'caddyfile')

    def start_release_proxy(self):
        """Serve the candidate's floor over trusted HTTPS before setup runs its real ingress verification."""
        manifest = json.loads(self.host('cat', str(self.release_bundle / 'release.json')).stdout)
        floor = release_ingress_floor(manifest)
        if floor is None:
            return
        self.port = 443
        mode, expected = ('planning', 'wayfarer-trip-dispatch-5-planning') if floor == 5 else (
            'capable', 'wayfarer-trip-dispatch-v4')
        policy = self.ctl('ingress-policy', mode).stdout
        self.start_proxy(manifest['Images']['CaddyDigest'], dispatch_policy=policy)
        assert self.curl('/.well-known/wayfarer-trip-dispatch', '--retry', '5',
                         '--retry-connrefused', '--retry-max-time', '20') == expected
        self.release_proxy_started = True

    def probe_command(self, operation):
        """Run the existing synthetic credential/token probe against the active application image."""
        return self.compose('run', '--rm', '--no-deps', '-T', '--volume',
                            str(self.directory / 'RecoveryProbe.dll') + ':/probe-bin/RecoveryProbe.dll:ro', '--volume',
                            str(self.directory / 'probe') + ':/probe', '--entrypoint', 'dotnet', 'wayfarer', 'exec',
                            '--runtimeconfig', '/app/Wayfarer.runtimeconfig.json', '--depsfile', '/app/Wayfarer.deps.json',
                            '/probe-bin/RecoveryProbe.dll', operation)

    def curl(self, path, *args):
        """Use validated test-only TLS, public Host and explicit fixture DNS."""
        # Fixture directory is root-only; run curl as current user with the public cert supplied via stdin-independent copy.
        cert = self.host('cat', str(self.bundle / 'caddy/tls.crt')).stdout
        with tempfile.NamedTemporaryFile(mode='w', suffix='.crt') as ca:
            ca.write(cert)
            ca.flush()
            return run('curl', '--silent', '--show-error', '--fail', '--noproxy', '*', '--max-time', '30',
                       '--cacert', ca.name, '--resolve', f'wayfarer.example.org:{self.port}:127.0.0.1',
                       *args, f'https://wayfarer.example.org:{self.port}' + path).stdout

    def authenticate(self, cookie):
        """Retain a real protected authentication cookie to prove restart/key-ring continuity."""
        page = self.curl('/Identity/Account/Login', '-c', cookie)
        token = re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"', page).group(1)
        with tempfile.NamedTemporaryFile(mode='w') as body:
            body.write(urlencode({'Input.Username': 'admin', 'Input.Password': self.password, '__RequestVerificationToken': token}))
            body.flush()
            self.curl('/Identity/Account/Login', '-b', cookie, '-c', cookie,
                      '-H', 'Content-Type: application/x-www-form-urlencoded', '--data-binary', '@' + body.name)
        assert self.curl('/Admin/Users', '-b', cookie, '-o', '/dev/null', '-w', '%{http_code}') == '200'

    def reject_changed_inputs(self):
        """Protected receipt, config, bundle and credentials must all match before continuation."""
        config = json.loads(self.host('cat', str(self.install / 'installation.json')).stdout)
        for path in [self.install / 'deployment.env', Path(config['Bundle']) / 'caddy/Caddyfile', self.install / 'secrets/db-password']:
            replacement = ('printf ' + 'A' * 64 + f' > {path}') if path.name == 'db-password' else f'printf changed >> {path}'
            self.host('sh', '-ec', f'cp -p {path} {path}.saved; {replacement}')
            assert self.ctl('setup', '--resume', check=False).returncode in (1, 2)
            self.host('mv', str(path) + '.saved', str(path))
        receipt = self.install / 'setup-progress.json'
        self.host('mv', str(receipt), str(receipt) + '.saved')
        assert self.ctl('setup', '--resume', check=False).returncode == 2
        self.host('mv', str(receipt) + '.saved', str(receipt))

    def qualify(self):
        """Fresh setup -> diagnostics -> restart -> user recovery through one product journey."""
        self.host('sh', '-ec', f'printf seed > {self.directory}/failure')
        self.start_release_proxy()
        result = self.ctl('setup', '--bundle', str(self.release_bundle), '--hostname', 'wayfarer.example.org',
                          '--project', self.project, '--edge-prefix', '172.30.68',
                          '--mode', 'external', '--loopback-port', str(self.loopback),
                          '--password-stdin', data=self.password + '\n', check=False)
        assert result.returncode == 1
        credentials = self.host('sh', '-ec', f'sha256sum {self.install}/secrets/*').stdout
        volumes = run('docker', 'volume', 'ls', '-q', '--filter', f'label=com.docker.compose.project={self.project}').stdout
        self.compose('run', '--rm', '--no-deps', '-T', '--entrypoint', 'sh', 'wayfarer', '-ec',
                     'mkdir -p /var/lib/wayfarer/uploads/imports; printf durable > /var/lib/wayfarer/uploads/imports/qualification-upload')
        self.reject_changed_inputs()
        # Lose the bootstrap result after its real transaction commits; never repeat it.
        for point in ['admin', 'web', 'doctor', 'none']:
            self.host('sh', '-ec', f'printf {point} > {self.directory}/failure')
            result = self.ctl('setup', '--resume', '--password-stdin', data=self.password + '\n', check=False)
            assert result.returncode == (0 if point == 'none' else 1), result.stdout + result.stderr
            assert 'Database migrate...' not in result.stdout
            if point != 'admin':
                assert 'Database seed...' not in result.stdout
                assert 'Protected admin bootstrap...' not in result.stdout
            assert credentials == self.host('sh', '-ec', f'sha256sum {self.install}/secrets/*').stdout
            assert volumes == run('docker', 'volume', 'ls', '-q', '--filter', f'label=com.docker.compose.project={self.project}').stdout
            assert self.compose('run', '--rm', '--no-deps', '-T', '--entrypoint', 'sh', 'wayfarer', '-ec',
                                'cat /var/lib/wayfarer/uploads/imports/qualification-upload').strip() == 'durable'
        print(result.stdout, flush=True)
        assert 'Setup complete' in result.stdout
        self.start_proxy()
        assert self.ctl('setup', '--bundle', str(self.bundle), '--hostname', 'wayfarer.example.org',
                        '--app-digest', self.digest, '--project', self.project, '--password-stdin',
                        data=self.password + '\n', check=False).returncode == 2
        secret_check = self.host('sh', '-ec', f'stat -c "%a %u %g" {self.install}/secrets/*').stdout
        assert sorted(secret_check.splitlines()) == ['600 0 0', '600 1654 1654', '600 999 999']
        self.host('sh', '-ec', f'test "$(wc -c < {self.install}/secrets/app-password)" = 64; '
                  f'cmp -s {self.install}/secrets/app-password {self.install}/secrets/db-app-password; '
                  f'! cmp -s {self.install}/secrets/app-password {self.install}/secrets/db-password')
        self.host('chmod', '640', str(self.install / 'secrets/app-password'))
        assert self.ctl('doctor', check=False).returncode == 1
        self.host('chmod', '600', str(self.install / 'secrets/app-password'))
        assert 'FAIL' not in self.ctl('status').stdout
        assert 'FAIL' not in self.ctl('doctor').stdout
        assert 'admin' in self.ctl('user', 'find', 'admin').stdout
        assert self.ctl('user', 'find', 'absent-' + self.project, check=False).returncode == 1
        self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
                     'mkdir -p /var/lib/wayfarer/uploads/imports; printf durable > /var/lib/wayfarer/uploads/imports/qualification-upload')
        identity = self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
                                r'find /var/lib/wayfarer -type f -exec sha256sum {} \; | sort')
        with tempfile.NamedTemporaryFile() as cookie:
            self.authenticate(cookie.name)
            self.ctl('restart')
            assert identity == self.compose('exec', '-T', 'wayfarer', 'sh', '-ec',
                                            r'find /var/lib/wayfarer -type f -exec sha256sum {} \; | sort')
            assert self.curl('/Admin/Users', '-b', cookie.name, '-o', '/dev/null', '-w', '%{http_code}') == '200'
        self.password = secrets.token_hex(32) + '!aA9'
        self.ctl('user', 'reset-password', 'admin', '--password-stdin', data=self.password + '\n')
        with tempfile.NamedTemporaryFile() as cookie:
            self.authenticate(cookie.name)
        self.ctl('logs', 'wayfarer', '--tail', '10')
        self.ctl('stop')
        assert self.ctl('doctor', check=False).returncode == 1
        self.ctl('start')
        print('PASS self-contained interrupted-setup/resume/identity-and-secret-refusal/TLS/status/doctor/restart/cookie/key/upload/user recovery/stop/start', flush=True)

    def cleanup(self):
        """Delete only this unpredictable project's labelled disposable resources and owned temp directory."""
        self.cleanup_project(self.project)
        self.host('sh', '-ec', f'chown -R {os.getuid()}:{os.getgid()} {self.directory}; chmod 700 {self.directory}')

    def cleanup_project(self, project, **limits):
        """Reap the selected fixture's labelled helpers before releasing its disposable volumes."""
        failure = None
        for kind, listing, removal in [('container', ['ps', '-aq'], ['rm', '-f']),
                                       ('network', ['network', 'ls', '-q'], ['network', 'rm']),
                                       ('volume', ['volume', 'ls', '-q'], ['volume', 'rm'])]:
            ids = set()
            for label in ['com.docker.compose.project=', 'wayfarer.restore-helper=', 'wayfarer.update-project=',
                          QUALIFICATION_PROXY_LABEL + '=']:
                try:
                    ids.update(run('docker', *listing, '--filter', 'label=' + label + project, **limits).stdout.split())
                except Exception as error:
                    failure = failure or error
            if ids:
                try:
                    run('docker', *removal, *sorted(ids), **limits)
                except Exception as error:
                    failure = failure or error
        if failure:
            raise failure


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--executable', required=True)
    parser.add_argument('--app-digest', required=True)
    parser.add_argument('--release-bundle', required=True, help='Canonical candidate with the locally built native DB manifest.')
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.app_digest):
        parser.error('actual immutable application content digest required')
    with tempfile.TemporaryDirectory(prefix='wayfarer-648-') as directory:
        journey = Journey(directory, args.executable, args.app_digest)
        journey.release_bundle = Path(directory) / 'release-input'
        shutil.copytree(args.release_bundle, journey.release_bundle)
        try:
            journey.prepare()
            journey.qualify()
        finally:
            journey.cleanup()


if __name__ == '__main__':
    main()
