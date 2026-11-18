#!/usr/bin/env python3
"""Single-VM image deployment. All subprocesses use argv; secrets/output stay private."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
import urllib.request

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
from release import version

ROOT = Path(__file__).resolve().parent
NAMES = ('api', 'worker', 'migrate', 'sandbox')
DIGEST = re.compile(r'ghcr\.io/[a-z0-9_.-]+/[a-z0-9_./-]+@sha256:[a-f0-9]{64}', re.ASCII)


class DeploymentError(Exception):
    pass


def load_manifest(path):
    return validate_manifest(json.loads(Path(path).read_text()))


def validate_manifest(value):
    if not isinstance(value, dict):
        raise DeploymentError('Release manifest must be an object')
    if value.get('schema') != 1:
        raise DeploymentError('Unsupported release manifest schema')
    if not isinstance(value.get('version'), str):
        raise DeploymentError('Invalid release version')
    version('v' + value['version'])
    if not isinstance(value.get('revision'), str) or not re.fullmatch(r'[a-f0-9]{40}', value['revision']):
        raise DeploymentError('Invalid release revision')
    if not isinstance(value.get('images'), dict) or set(value['images']) != set(NAMES) or not all(isinstance(item, str) and DIGEST.fullmatch(item) for item in value['images'].values()):
        raise DeploymentError('Every release image must be a GHCR sha256 digest')
    registries = set()
    for name, image in value['images'].items():
        repository = image.split('@')[0]
        if not repository.endswith('/hrm-' + name):
            raise DeploymentError('Image name does not match release service')
        registries.add(repository.rsplit('/', 1)[0])
    if len(registries) != 1:
        raise DeploymentError('Release images must share a registry repository')
    compatible = value['rollbackCompatibleFrom']
    if not isinstance(compatible, list):
        raise DeploymentError('Invalid rollback compatibility declaration')
    for item in compatible:
        if not isinstance(item, str) or item == value['version']:
            raise DeploymentError('Invalid previous release version')
        version('v' + item)
    return value


def secure_file(path):
    path = Path(path).resolve(strict=True)
    if os.name != 'nt' and path.stat().st_mode & 0o077:
        raise DeploymentError('Secret input files must have mode 600 or more restrictive')
    return path


def atomic_json(path, value):
    temporary = path.with_suffix('.tmp')
    with open(temporary, 'w', encoding='utf-8') as stream:
        json.dump(value, stream, indent=2)
        stream.write('\n')
        stream.flush()
        os.fsync(stream.fileno())
    os.chmod(temporary, 0o600)
    temporary.replace(path)
    # Persist the rename as well as the file, including after abrupt VM shutdown.
    descriptor = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


class Deployment:
    def __init__(self, args):
        self.args = args
        self.project = 'hrm-' + args.environment
        self.state_dir = Path(args.state_dir).resolve()
        self.state_dir.mkdir(parents=True, exist_ok=True, mode=0o700)
        if self.state_dir.stat().st_mode & 0o077:
            raise DeploymentError('State directory must have mode 700')
        self.state_file = self.state_dir / 'state.json'
        self.pending_file = self.state_dir / 'pending.json'
        self.env_file = secure_file(args.env_file)
        self.key = secure_file(args.smoke_key_file).read_text().strip()
        if len(self.key) < 24 or any(c.isspace() for c in self.key):
            raise DeploymentError('Smoke API key must have at least 24 non-whitespace characters')
        self.process_env = {key: val for key, val in os.environ.items() if key in {
            'PATH', 'HOME', 'USER', 'TMPDIR', 'XDG_RUNTIME_DIR', 'DOCKER_CONFIG', 'DOCKER_HOST', 'DOCKER_CONTEXT',
            'DOCKER_TLS_VERIFY', 'DOCKER_CERT_PATH', 'SSL_CERT_FILE', 'SSL_CERT_DIR'}}
        self.base = ['docker', 'compose', '--project-name', self.project, '--env-file', str(self.env_file), '-f', str(ROOT / 'docker-compose.prod.yml')]
        if args.environment == 'staging':
            self.base += ['-f', str(ROOT / 'docker-compose.staging.yml')]

    def command(self, argv, env=None, output=None, input=None, timeout=600):
        try:
            result = subprocess.run(argv, env=self.process_env if env is None else env, stdin=input, stdout=output or subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout, check=False)
        except (OSError, subprocess.TimeoutExpired) as exc:
            raise DeploymentError('Command unavailable or timed out: ' + argv[0]) from exc
        if result.returncode:
            # Neither argv nor subprocess output may be logged: config/migrations contain secrets.
            raise DeploymentError('Command failed: ' + argv[0] + ' (output suppressed to protect secrets)')
        return result.stdout or b''

    def compose(self, manifest, *args, output=None, input=None):
        env = self.image_env(manifest)
        return self.command(self.base + list(args), env=env, output=output, input=input)

    def config(self, manifest):
        context = self.process_env.get('DOCKER_HOST') or json.loads(self.command(
            ['docker', 'context', 'inspect', '--format', '{{json .Endpoints.docker.Host}}']))
        if not context.startswith('unix://'):
            raise DeploymentError('Run on the Linux VM using a local Unix Docker socket')
        binding = {'project': self.project, 'envFile': str(self.env_file)}
        binding_file = self.state_dir / 'binding.json'
        if binding_file.exists() and json.loads(binding_file.read_text()) != binding:
            raise DeploymentError('State directory belongs to another environment or env file')
        config = json.loads(self.compose(manifest, 'config', '--format', 'json'))
        api = config['services']['hrm-api']
        api_env = api['environment']
        hashes = [api_env.get('Auth__ApiKeys__' + str(i) + '__KeyHash', '') for i in range(4)]
        if any(not re.fullmatch('[a-fA-F0-9]{64}', item) for item in hashes) or len(set(item.lower() for item in hashes)) != 4:
            raise DeploymentError('Configure four distinct SHA-256 API key hashes')
        if hashlib.sha256(self.key.encode()).hexdigest() != hashes[1].lower():
            raise DeploymentError('Smoke key does not match configured hash')
        try:
            if len(base64.b64decode(api_env['Notifications__SecretKey'], validate=True)) != 32:
                raise ValueError()
        except ValueError as exc:
            raise DeploymentError('Notifications secret must be base64 of 32 bytes') from exc
        self.check_database(api_env['ConnectionStrings__Default'], config['services']['postgres']['environment'])
        worker = config['services']['hrm-worker']
        workspace = Path(worker['environment']['Sandbox__Docker__PathMappings__0__HostPath'])
        if not workspace.is_absolute() or not workspace.is_dir() or workspace.resolve() == Path('/'):
            raise DeploymentError('Pre-create an absolute workspace directory owned by uid/gid 10001')
        if workspace.stat().st_uid != 10001 or workspace.stat().st_gid != 10001:
            raise DeploymentError('Workspace directory must be owned by uid/gid 10001')
        ports = api['ports']
        if len(ports) != 1 or ports[0].get('host_ip') != '127.0.0.1':
            raise DeploymentError('API must bind to loopback behind a TLS reverse proxy')
        self.url = 'http://127.0.0.1:' + str(ports[0]['published'])
        return config

    @staticmethod
    def check_database(connection, postgres):
        # Supported Npgsql subset; quoted values support doubled quote escapes.
        pattern = re.compile(r'''\s*([A-Za-z]+)\s*=\s*(?:"((?:[^"]|"")*)"|'((?:[^']|'')*)'|([^;'"]*))\s*(?:;|$)''')
        values = {}
        offset = 0
        while offset < len(connection):
            match = pattern.match(connection, offset)
            if not match or match.end() == offset:
                raise DeploymentError('Database connection string uses unsupported syntax')
            key = match[1].lower()
            if key in values:
                raise DeploymentError('Duplicate database connection setting')
            values[key] = match[2].replace('""', '"') if match[2] is not None else match[3].replace("''", "'") if match[3] is not None else match[4].strip()
            offset = match.end()
        expected = {'host': 'postgres', 'port': '5432', 'database': postgres['POSTGRES_DB'],
                    'username': postgres['POSTGRES_USER'], 'password': postgres['POSTGRES_PASSWORD']}
        if values != expected:
            raise DeploymentError('Connection string must target exactly the Compose postgres database/user/password on port 5432')

    def quiescent(self, manifest):
        query = '''SELECT (SELECT count(*) FROM "WorkRequests" WHERE "Status" IN ('Running','Cancelling')) + (SELECT count(*) FROM "AgentRuns" WHERE "Status" IN ('Running','WaitingForProvider'))'''
        output = self.compose(manifest, 'exec', '-T', 'postgres', 'sh', '-ec',
            'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -v ON_ERROR_STOP=1 -Atc "$1"', 'sh', query)
        if output.strip() != b'0':
            raise DeploymentError('Active or waiting runs remain after Worker stop; reconcile leases before migration')

    def check_images(self, manifest):
        for name in NAMES:
            raw = self.command(['docker', 'image', 'inspect', manifest['images'][name], '--format', '{{json .Config.Labels}}'])
            labels = json.loads(raw)
            if labels.get('org.opencontainers.image.version') != manifest['version'] or labels.get('org.opencontainers.image.revision') != manifest['revision']:
                raise DeploymentError('Image labels do not match release manifest')

    def backup(self, manifest):
        path = self.state_dir / (time.strftime('%Y%m%dT%H%M%SZ', time.gmtime()) + '-' + str(time.time_ns()) + '.dump')
        # PG* values expand inside the DB container, never on the host argv.
        with open(path, 'xb') as stream:
            os.chmod(path, 0o600)
            self.compose(manifest, 'exec', '-T', 'postgres', 'sh', '-ec',
                         'PGPASSWORD="$POSTGRES_PASSWORD" pg_dump -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc', output=stream)
            stream.flush()
            os.fsync(stream.fileno())
        if path.stat().st_size == 0:
            raise DeploymentError('Database backup is empty')
        # Validate the archive using the matching postgres tool, without restoring any data.
        with open(path, 'rb') as stream:
            listing = self.compose(manifest, 'exec', '-T', 'postgres', 'pg_restore', '--list', input=stream)
        if not listing.strip():
            raise DeploymentError('Database backup archive verification failed')
        hasher = hashlib.sha256()
        with open(path, 'rb') as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b''):
                hasher.update(chunk)
        digest = hasher.hexdigest()
        atomic_json(path.with_suffix('.dump.json'), {'sha256': digest, 'size': path.stat().st_size, 'version': manifest['version']})
        return str(path)

    def image_env(self, manifest):
        env = self.process_env.copy()
        env.update({'HRM_' + name.upper() + '_IMAGE': manifest['images'][name] for name in NAMES})
        return env

    def smoke(self, manifest):
        self.config(manifest)
        class NoRedirect(urllib.request.HTTPRedirectHandler):
            def redirect_request(self, req, fp, code, msg, headers, newurl):
                return None
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
        deadline = time.monotonic() + self.args.smoke_timeout
        while True:
            try:
                for path in ['/health/ready', '/api/version', '/api/work-requests?take=1']:
                    request = urllib.request.Request(self.url + path, headers={'X-Api-Key': self.key} if path.startswith('/api/work-requests') else {})
                    with opener.open(request, timeout=5) as response:
                        if response.status != 200:
                            raise ValueError('Smoke endpoint was not successful')
                        body = json.loads(response.read(1024 * 1024))
                    if path == '/health/ready' and body.get('status') != 'Healthy':
                        raise ValueError('Dependencies not healthy')
                    if path == '/api/version' and (body.get('version') != manifest['version'] or body.get('revision') != manifest['revision']):
                        raise ValueError('Unexpected deployed version/revision')
                self.worker_ready(manifest)
                return
            except (OSError, ValueError, DeploymentError):
                if time.monotonic() >= deadline:
                    raise DeploymentError('Smoke failed (readiness/version/authenticated read/Worker)') from None
                time.sleep(2)

    def worker_ready(self, manifest):
        rows = json.loads(self.compose(manifest, 'ps', '--all', '--format', 'json', 'hrm-worker'))
        if isinstance(rows, dict):
            rows = [rows]
        if not rows or any(row.get('State') != 'running' for row in rows):
            raise DeploymentError('Worker is not running')
        # Probe from the worker identity, checking daemon access and pinned runner existence.
        self.compose(manifest, 'exec', '-T', 'hrm-worker', 'docker', 'image', 'inspect', manifest['images']['sandbox'])

    def deploy(self, manifest):
        if self.pending_file.exists():
            raise DeploymentError('Interrupted deployment exists; inspect pending.json and use rollback/recovery runbook')
        self.config(manifest)
        atomic_json(self.state_dir / 'binding.json', {'project': self.project, 'envFile': str(self.env_file)})
        previous_state = json.loads(self.state_file.read_text()) if self.state_file.exists() else None
        if previous_state and previous_state['current']['version'] == manifest['version']:
            if previous_state['current'] != manifest:
                raise DeploymentError('A deployed version cannot change content')
            self.smoke(manifest)
            print('Already deployed; smoke passed')
            return
        self.compose(manifest, '--profile', 'ops', '--profile', 'images', 'pull')
        self.check_images(manifest)
        self.compose(manifest, 'up', '-d', '--wait', '--wait-timeout', '180', 'postgres', 'redis', 'rabbitmq')
        previous = validate_manifest(previous_state['current']) if previous_state else None
        backup = None
        migration_started = False
        atomic_json(self.pending_file, {'previous': previous, 'target': manifest, 'backup': None, 'migrationStarted': False})
        try:
            if previous:
                self.compose(previous, 'stop', 'hrm-api', 'hrm-worker')
                self.quiescent(previous)
            backup = self.backup(manifest)
            atomic_json(self.pending_file, {'previous': previous, 'target': manifest, 'backup': backup, 'migrationStarted': False})
            migration_started = True
            atomic_json(self.pending_file, {'previous': previous, 'target': manifest, 'backup': backup, 'migrationStarted': True})
            self.compose(manifest, 'run', '--rm', '--no-deps', 'hrm-migrate')
            self.compose(manifest, 'up', '-d', '--no-deps', 'hrm-api', 'hrm-worker')
            self.smoke(manifest)
            atomic_json(self.state_file, {'current': manifest, 'previous': previous, 'backup': backup})
            self.pending_file.unlink()
            print('Deployed ' + manifest['version'] + '; backup and smoke passed')
        except (DeploymentError, OSError, KeyboardInterrupt):
            self.recover(previous, manifest, migration_started)
            raise

    def recover(self, previous, target, migration_started):
        self.compose(target, 'stop', 'hrm-api', 'hrm-worker')
        if previous:
            self.config(previous)
        compatible = previous and previous['version'] in target['rollbackCompatibleFrom']
        if previous and (not migration_started or compatible):
            self.compose(previous, 'up', '-d', '--no-deps', 'hrm-api', 'hrm-worker')
            self.smoke(previous)
            current_state = json.loads(self.state_file.read_text()) if self.state_file.exists() else None
            if not current_state or current_state['current'] != previous:
                pending = json.loads(self.pending_file.read_text()) if self.pending_file.exists() else {}
                atomic_json(self.state_file, {'current': previous, 'previous': None, 'backup': pending.get('backup')})
            if self.pending_file.exists():
                self.pending_file.unlink()
            print('Previous application restored and smoke passed; database was not downgraded')
        else:
            raise DeploymentError('Applications stopped: no compatible previous release. Preserve DB/backup and follow recovery runbook')

    def rollback(self):
        if self.pending_file.exists():
            pending = json.loads(self.pending_file.read_text())
            self.recover(validate_manifest(pending['previous']) if pending['previous'] else None, validate_manifest(pending['target']), pending['migrationStarted'])
            return
        state = json.loads(self.state_file.read_text())
        if not state.get('previous'):
            raise DeploymentError('No previous successful release recorded')
        current, previous = validate_manifest(state['current']), validate_manifest(state['previous'])
        if previous['version'] not in current['rollbackCompatibleFrom']:
            raise DeploymentError('Release does not declare backwards compatibility with previous version')
        self.config(previous)
        self.compose(previous, '--profile', 'ops', '--profile', 'images', 'pull')
        self.check_images(previous)
        atomic_json(self.pending_file, {'previous': previous, 'target': current, 'backup': state.get('backup'), 'migrationStarted': True})
        try:
            self.compose(current, 'stop', 'hrm-api', 'hrm-worker')
            self.quiescent(current)
            self.compose(previous, 'up', '-d', '--no-deps', 'hrm-api', 'hrm-worker')
            self.smoke(previous)
        except (DeploymentError, OSError, KeyboardInterrupt):
            self.compose(current, 'up', '-d', '--no-deps', 'hrm-api', 'hrm-worker')
            self.smoke(current)
            self.pending_file.unlink()
            raise
        atomic_json(self.state_file, {'current': previous, 'previous': None, 'backup': state.get('backup')})
        self.pending_file.unlink()
        print('Rolled back application to ' + previous['version'] + '; database unchanged')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['check', 'deploy', 'rollback'])
    parser.add_argument('--environment', choices=['staging', 'production'], required=True)
    parser.add_argument('--env-file', required=True)
    parser.add_argument('--state-dir', required=True)
    parser.add_argument('--smoke-key-file', required=True)
    parser.add_argument('--manifest')
    parser.add_argument('--smoke-timeout', type=int, default=90)
    args = parser.parse_args()
    try:
        if args.smoke_timeout < 1 or args.smoke_timeout > 600:
            raise DeploymentError('Smoke timeout must be between 1 and 600 seconds')
        if args.action != 'rollback' and not args.manifest:
            raise DeploymentError('--manifest is required')
        os.umask(0o077)
        deployment = Deployment(args)
        # Lock is tied to Compose project, not the caller-selected state directory.
        import fcntl
        lock_path = Path('/tmp') / (deployment.project + '-deployment.lock')
        descriptor = os.open(lock_path, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
        with os.fdopen(descriptor, 'a') as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError as exc:
                raise DeploymentError('Another deployment for this environment is running') from exc
            if args.action == 'rollback':
                deployment.rollback()
            else:
                manifest = load_manifest(args.manifest)
                deployment.config(manifest)
                if args.action == 'deploy':
                    deployment.deploy(manifest)
                else:
                    print('Manifest and Compose configuration valid; no services changed')
        return 0
    except (DeploymentError, ValueError, KeyError, OSError) as exc:
        # Never echo parser/config values, API response bodies, or subprocess output.
        print('Deployment failed: ' + (str(exc) if isinstance(exc, DeploymentError) else type(exc).__name__), file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
