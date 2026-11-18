"""Offline failure-injection tests. No registry writes, migrations, or paid AI calls."""
import argparse
import base64
import copy
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'deploy'))
sys.path.insert(0, str(ROOT / 'scripts'))
import deployment as d
import release


def manifest(ver='1.0.0', digit='a', compatible=()):
    return dict(schema=1, version=ver, revision=digit * 40,
                images={name: f'ghcr.io/example/hrm/hrm-{name}@sha256:{digit * 64}' for name in d.NAMES},
                rollbackCompatibleFrom=list(compatible))


OLD = manifest()
NEW = manifest('1.1.0', 'b', ['1.0.0'])


class FakeDeployment(d.Deployment):
    def __init__(self, args):
        super().__init__(args)
        self.calls = []
        self.fail_at = None
        self.failed = False
        self.smoke_failures = set()
        self.active = False
        self.config_data = {}

    def command(self, argv, env=None, output=None, input=None, timeout=600):
        self.calls.append((argv, env))
        if 'pg_dump' in ' '.join(argv):
            stage = 'backup'
        elif 'pg_restore' in argv:
            stage = 'archive'
        elif 'run' in argv and 'hrm-migrate' in argv:
            stage = 'migration'
        elif 'pull' in argv:
            stage = 'pull'
        elif 'up' in argv and 'hrm-api' in argv:
            stage = 'start'
        elif 'stop' in argv:
            stage = 'stop'
        else:
            stage = None
        if stage is not None and self.fail_at == stage and not self.failed:
            self.failed = True
            raise d.DeploymentError('Injected ' + stage + ' failure')
        if stage == 'backup':
            output.write(b'PGDMP-valid-fake-archive')
            return b''
        if stage == 'archive':
            assert input.read().startswith(b'PGDMP')
            return b'; Archive TOC\n1; fake entry'
        if argv[1:3] == ['context', 'inspect']:
            return b'"unix:///var/run/docker.sock"'
        if 'config' in argv:
            return json.dumps(self.config_data).encode()
        if argv[1:3] == ['image', 'inspect']:
            image = argv[3]
            m = OLD if image.endswith('a' * 64) else NEW
            return json.dumps({'org.opencontainers.image.version': m['version'], 'org.opencontainers.image.revision': m['revision']}).encode()
        if 'ps' in argv:
            return b'[{"State":"running"}]'
        if '-Atc' in ' '.join(argv):
            return b'1\n' if self.active else b'0\n'
        return b''

    def config(self, manifest):
        self.url = 'http://127.0.0.1:18081'
        return self.config_data

    def smoke(self, manifest):
        self.calls.append((['smoke', manifest['version']], None))
        if manifest['version'] in self.smoke_failures:
            raise d.DeploymentError('Injected smoke failure')


class DeploymentTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        self.env_file = self.root / 'runtime.env'
        self.env_file.write_text('# synthetic secret data\n')
        self.env_file.chmod(0o600)
        self.key = 'synthetic-smoke-key-never-production'
        self.key_file = self.root / 'smoke.key'
        self.key_file.write_text(self.key)
        self.key_file.chmod(0o600)
        self.args = argparse.Namespace(environment='staging', state_dir=str(self.root / 'state'),
            env_file=str(self.env_file), smoke_key_file=str(self.key_file), smoke_timeout=1)
        self.engine = FakeDeployment(self.args)

    def tearDown(self):
        self.temporary.cleanup()

    def seed(self):
        d.atomic_json(self.engine.state_file, {'current': OLD, 'previous': None, 'backup': 'old.dump'})

    def state(self):
        return json.loads(self.engine.state_file.read_text())

    def commands(self):
        return [argv for argv, _ in self.engine.calls]

    def migrations(self):
        return [c for c in self.commands() if 'run' in c and 'hrm-migrate' in c]

    def assert_no_destructive_commands(self):
        for cmd in self.commands():
            self.assertNotIn('down', cmd)
            if 'pg_restore' in cmd:
                self.assertIn('--list', cmd)
            self.assertNotIn('--clean', cmd)

    def test_first_deploy_verifies_backup_before_migration_and_commits_state(self):
        self.engine.deploy(NEW)
        self.assertEqual(NEW, self.state()['current'])
        self.assertIsNone(self.state()['previous'])
        commands = self.commands()
        archive = next(i for i, cmd in enumerate(commands) if 'pg_restore' in cmd)
        migration = next(i for i, cmd in enumerate(commands) if cmd in self.migrations())
        self.assertLess(archive, migration)
        backup = Path(self.state()['backup'])
        self.assertEqual(0o600, backup.stat().st_mode & 0o777)
        metadata = json.loads(backup.with_suffix('.dump.json').read_text())
        self.assertEqual(hashlib.sha256(backup.read_bytes()).hexdigest(), metadata['sha256'])
        self.assertFalse(self.engine.pending_file.exists())
        self.assert_no_destructive_commands()

    def test_upgrade_retains_exact_previous_digest_manifest(self):
        self.seed()
        self.engine.deploy(NEW)
        self.assertEqual(OLD, self.state()['previous'])
        self.assertEqual(NEW, self.state()['current'])
        stop = next(i for i, cmd in enumerate(self.commands()) if 'stop' in cmd)
        backup = next(i for i, cmd in enumerate(self.commands()) if 'pg_dump' in ' '.join(cmd))
        self.assertLess(stop, backup)
        self.assert_no_destructive_commands()

    def test_redeploy_is_only_smoke_and_version_content_cannot_change(self):
        self.seed()
        self.engine.deploy(OLD)
        self.assertEqual([['smoke', '1.0.0']], self.commands())
        changed = copy.deepcopy(OLD)
        changed['revision'] = 'c' * 40
        with self.assertRaisesRegex(d.DeploymentError, 'cannot change content'):
            self.engine.deploy(changed)

    def test_pull_failure_does_not_stop_existing_app(self):
        self.seed()
        self.engine.fail_at = 'pull'
        with self.assertRaises(d.DeploymentError):
            self.engine.deploy(NEW)
        self.assertFalse(any('stop' in cmd for cmd in self.commands()))
        self.assertEqual(OLD, self.state()['current'])

    def test_backup_or_archive_failure_never_runs_migration_and_restores_old_app(self):
        for stage in ['backup', 'archive']:
            with self.subTest(stage=stage):
                self.seed()
                self.engine.calls.clear()
                self.engine.fail_at = stage
                self.engine.failed = False
                incompatible = manifest('1.1.0', 'b')
                with self.assertRaises(d.DeploymentError):
                    self.engine.deploy(incompatible)
                self.assertFalse(self.migrations())
                self.assertIn(['smoke', '1.0.0'], self.commands())
                self.assertEqual(OLD, self.state()['current'])
                self.assertFalse(self.engine.pending_file.exists())

    def test_active_or_provider_waiting_runs_block_migration(self):
        self.seed()
        self.engine.active = True
        with self.assertRaisesRegex(d.DeploymentError, 'Active or waiting'):
            self.engine.deploy(NEW)
        self.assertFalse(self.migrations())
        self.assertEqual(OLD, self.state()['current'])

    def test_backup_disk_failure_restores_previous_app_without_migrating(self):
        self.seed()
        with patch.object(self.engine, 'backup', side_effect=OSError('disk full')):
            with self.assertRaises(OSError):
                self.engine.deploy(NEW)
        self.assertFalse(self.migrations())
        self.assertIn(['smoke', '1.0.0'], self.commands())
        self.assertEqual(OLD, self.state()['current'])
        self.assertFalse(self.engine.pending_file.exists())

    def test_migration_start_and_smoke_failures_roll_back_compatible_application(self):
        for stage in ['migration', 'start', 'smoke']:
            with self.subTest(stage=stage):
                self.seed()
                self.engine.calls.clear()
                self.engine.failed = False
                self.engine.fail_at = stage
                self.engine.smoke_failures = {'1.1.0'} if stage == 'smoke' else set()
                with self.assertRaises(d.DeploymentError):
                    self.engine.deploy(NEW)
                self.assertEqual(OLD, self.state()['current'])
                self.assertIn(['smoke', '1.0.0'], self.commands())
                self.assertFalse(self.engine.pending_file.exists())
                self.assert_no_destructive_commands()

    def test_incompatible_failed_migration_preserves_journal_and_stops_app(self):
        self.seed()
        self.engine.fail_at = 'migration'
        incompatible = manifest('1.1.0', 'b')
        with self.assertRaisesRegex(d.DeploymentError, 'no compatible'):
            self.engine.deploy(incompatible)
        pending = json.loads(self.engine.pending_file.read_text())
        self.assertTrue(pending['migrationStarted'])
        self.assertTrue(Path(pending['backup']).is_file())
        self.assertNotIn(['smoke', '1.0.0'], self.commands())
        self.assert_no_destructive_commands()

    def test_first_deploy_smoke_failure_keeps_backup_and_pending_for_recovery(self):
        self.engine.smoke_failures.add('1.1.0')
        with self.assertRaisesRegex(d.DeploymentError, 'no compatible'):
            self.engine.deploy(NEW)
        self.assertTrue(self.engine.pending_file.exists())
        self.assertFalse(self.engine.state_file.exists())
        self.assertEqual(1, len(list(self.engine.state_dir.glob('*.dump'))))

    def test_interrupted_deployment_blocks_new_deploy(self):
        self.engine.pending_file.write_text('{}')
        with self.assertRaisesRegex(d.DeploymentError, 'Interrupted deployment'):
            self.engine.deploy(NEW)
        self.assertEqual([], self.commands())

    def test_journal_exists_before_stopping_old_app(self):
        self.seed()
        original = self.engine.command
        def command(argv, **kwargs):
            if 'stop' in argv:
                pending = json.loads(self.engine.pending_file.read_text())
                self.assertEqual(NEW, pending['target'])
                self.assertFalse(pending['migrationStarted'])
            return original(argv, **kwargs)
        with patch.object(self.engine, 'command', side_effect=command):
            self.engine.deploy(NEW)

    def test_rollback_uses_previous_digests_without_database_downgrade(self):
        self.seed()
        self.engine.deploy(NEW)
        self.engine.calls.clear()
        self.engine.rollback()
        self.assertEqual(OLD, self.state()['current'])
        self.assertIsNone(self.state()['previous'])
        self.assertFalse(self.migrations())
        self.assertFalse(self.engine.pending_file.exists())
        self.assert_no_destructive_commands()

    def test_failed_manual_rollback_returns_to_current_release(self):
        self.seed()
        self.engine.deploy(NEW)
        self.engine.smoke_failures.add('1.0.0')
        with self.assertRaises(d.DeploymentError):
            self.engine.rollback()
        self.assertEqual(NEW, self.state()['current'])
        self.assertIn(['smoke', '1.1.0'], self.commands())
        self.assertFalse(self.engine.pending_file.exists())

    def test_recovery_failure_preserves_pending(self):
        self.seed()
        self.engine.smoke_failures.update(['1.1.0', '1.0.0'])
        with self.assertRaises(d.DeploymentError):
            self.engine.deploy(NEW)
        self.assertTrue(self.engine.pending_file.exists())

    def test_crash_after_state_commit_recovers_old_app_and_corrects_state(self):
        d.atomic_json(self.engine.state_file, {'current': NEW, 'previous': OLD, 'backup': 'new.dump'})
        d.atomic_json(self.engine.pending_file, {'previous': OLD, 'target': NEW, 'backup': 'new.dump', 'migrationStarted': True})
        self.engine.rollback()
        self.assertEqual(OLD, self.state()['current'])
        self.assertFalse(self.engine.pending_file.exists())
        self.assertFalse(self.migrations())

    def test_rollback_without_previous_or_compatibility_is_rejected_before_stop(self):
        self.seed()
        with self.assertRaisesRegex(d.DeploymentError, 'No previous'):
            self.engine.rollback()
        d.atomic_json(self.engine.state_file, {'current': manifest('1.1.0', 'b'), 'previous': OLD})
        with self.assertRaisesRegex(d.DeploymentError, 'compatibility'):
            self.engine.rollback()
        self.assertFalse(any('stop' in cmd for cmd in self.commands()))

    def test_key_file_and_state_permissions_fail_closed(self):
        self.key_file.chmod(0o644)
        with self.assertRaisesRegex(d.DeploymentError, 'mode 600'):
            FakeDeployment(self.args)
        self.key_file.chmod(0o600)
        self.engine.state_dir.chmod(0o755)
        with self.assertRaisesRegex(d.DeploymentError, 'mode 700'):
            FakeDeployment(self.args)

    def test_command_failure_redacts_secret_stdout_stderr(self):
        failure = subprocess.CompletedProcess(['docker'], 1, b'super-secret-config', b'password=secret')
        with patch('deployment.subprocess.run', return_value=failure):
            with self.assertRaises(d.DeploymentError) as error:
                d.Deployment.command(self.engine, ['docker', 'compose', 'config'])
        self.assertNotIn('super-secret', str(error.exception))
        self.assertNotIn('password', str(error.exception))

    def test_ambient_application_variables_do_not_override_env_file(self):
        with patch.dict(os.environ, {'POSTGRES_PASSWORD': 'ambient-must-not-win', 'HRM_API_IMAGE': 'mutable:latest'}):
            engine = FakeDeployment(self.args)
        env = engine.image_env(NEW)
        self.assertNotIn('POSTGRES_PASSWORD', env)
        self.assertEqual(NEW['images']['api'], env['HRM_API_IMAGE'])

    def test_manifest_rejects_tags_mismatched_images_and_mixed_registry(self):
        cases = []
        for image in ['ghcr.io/example/hrm/hrm-api:1.0.0', 'https://bad.example/@sha256:' + 'a' * 64]:
            value = copy.deepcopy(OLD); value['images']['api'] = image; cases.append(value)
        value = copy.deepcopy(OLD); value['images']['api'] = value['images']['worker']; cases.append(value)
        value = copy.deepcopy(OLD); value['images']['api'] = value['images']['api'].replace('/example/', '/another/'); cases.append(value)
        value = copy.deepcopy(OLD); value['revision'] = 'not-a-commit'; cases.append(value)
        for value in cases:
            with self.subTest(value=value):
                with self.assertRaises(d.DeploymentError):
                    d.validate_manifest(value)
        self.assertEqual(OLD, d.validate_manifest(OLD))

    def test_database_connection_must_match_backed_up_database(self):
        postgres = dict(POSTGRES_DB='hrm', POSTGRES_USER='hrm', POSTGRES_PASSWORD='s;e"cret')
        good = 'Host=postgres;Port=5432;Database=hrm;Username=hrm;Password="s;e""cret"'
        d.Deployment.check_database(good, postgres)
        for bad in [good.replace('Host=postgres', 'Host=another-db'), good.replace('Database=hrm', 'Database=other'),
                    good + ';Host=evil', good.replace('Password="s;e""cret"', 'Password=bad'), good + ';SSLMode=disable']:
            with self.subTest(bad=bad):
                with self.assertRaises(d.DeploymentError):
                    d.Deployment.check_database(bad, postgres)

    def test_preflight_rejects_remote_docker(self):
        self.engine.process_env['DOCKER_HOST'] = 'tcp://remote:2375'
        with self.assertRaisesRegex(d.DeploymentError, 'local Unix Docker'):
            d.Deployment.config(self.engine, NEW)

    def test_state_directory_cannot_cross_environments(self):
        d.atomic_json(self.engine.state_dir / 'binding.json', {'project': 'hrm-production', 'envFile': str(self.env_file)})
        with self.assertRaisesRegex(d.DeploymentError, 'another environment'):
            d.Deployment.config(self.engine, NEW)

    def config_fixture(self):
        workspace = self.root / 'workspaces'
        workspace.mkdir(exist_ok=True)
        hashes = {f'Auth__ApiKeys__{i}__KeyHash': hashlib.sha256(str(i).encode()).hexdigest() for i in range(4)}
        hashes['Auth__ApiKeys__1__KeyHash'] = hashlib.sha256(self.key.encode()).hexdigest()
        api_env = dict(hashes, Notifications__SecretKey=base64.b64encode(b'x' * 32).decode(),
                      ConnectionStrings__Default='Host=postgres;Port=5432;Database=hrm;Username=hrm;Password=synthetic')
        self.engine.config_data = {'services': {
            'hrm-api': {'environment': api_env, 'ports': [{'host_ip': '127.0.0.1', 'published': '18081'}]},
            'hrm-worker': {'environment': {'Sandbox__Docker__PathMappings__0__HostPath': str(workspace)}},
            'postgres': {'environment': {'POSTGRES_DB': 'hrm', 'POSTGRES_USER': 'hrm', 'POSTGRES_PASSWORD': 'synthetic'}}}}
        real = Path.stat
        def stat(path, *args, **kwargs):
            result = real(path, *args, **kwargs)
            if path == workspace:
                items = list(result)
                items[4:6] = [10001, 10001]
                return os.stat_result(items)
            return result
        return patch.object(Path, 'stat', stat)

    def test_config_validates_key_hashes_database_secret_and_loopback_port(self):
        with self.config_fixture():
            d.Deployment.config(self.engine, NEW)
            self.assertEqual('http://127.0.0.1:18081', self.engine.url)
        changes = [
            ('Auth__ApiKeys__1__KeyHash', '0' * 64),
            ('Auth__ApiKeys__2__KeyHash', self.engine.config_data['services']['hrm-api']['environment']['Auth__ApiKeys__0__KeyHash']),
            ('Notifications__SecretKey', 'not-base64!'),
            ('ConnectionStrings__Default', 'Host=external;Port=5432;Database=hrm;Username=hrm;Password=synthetic')]
        for key, value in changes:
            with self.subTest(key=key), self.config_fixture():
                self.engine.config_data['services']['hrm-api']['environment'][key] = value
                with self.assertRaises(d.DeploymentError):
                    d.Deployment.config(self.engine, NEW)
        with self.config_fixture():
            self.engine.config_data['services']['hrm-api']['ports'][0]['host_ip'] = '0.0.0.0'
            with self.assertRaisesRegex(d.DeploymentError, 'loopback'):
                d.Deployment.config(self.engine, NEW)

    def test_config_rejects_workspace_with_wrong_owner(self):
        with self.config_fixture():
            self.engine.config_data['services']['hrm-worker']['environment']['Sandbox__Docker__PathMappings__0__HostPath'] = str(self.root)
            with self.assertRaisesRegex(d.DeploymentError, 'owned by uid/gid 10001'):
                d.Deployment.config(self.engine, NEW)

    def test_http_smoke_checks_readiness_revision_auth_and_never_follows_redirects(self):
        events = []
        failures = {}
        key = self.key
        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_GET(self):
                events.append((self.path, self.headers.get('X-Api-Key')))
                body = {'status': 'Healthy'} if self.path == '/health/ready' else {
                    'version': NEW['version'], 'revision': NEW['revision']} if self.path == '/api/version' else []
                status = 200
                if self.path.startswith('/api/work-requests') and self.headers.get('X-Api-Key') != key:
                    status = 401
                if failures.get('path') == self.path:
                    status = failures.get('status', 200)
                    body = failures.get('body', body)
                self.send_response(status)
                self.send_header('Content-Type', 'application/json')
                if status == 302:
                    self.send_header('Location', '/should-never-receive-api-key')
                self.end_headers()
                self.wfile.write(json.dumps(body).encode())

        server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        def config(_):
            self.engine.url = f'http://127.0.0.1:{server.server_port}'
        try:
            with patch.object(self.engine, 'config', side_effect=config):
                d.Deployment.smoke(self.engine, NEW)
                self.assertEqual([('/health/ready', None), ('/api/version', None), ('/api/work-requests?take=1', key)], events)
                for failure in [
                    {'path': '/health/ready', 'body': {'status': 'Degraded'}},
                    {'path': '/api/version', 'body': {'version': '1.1.0', 'revision': 'c' * 40}},
                    {'path': '/api/work-requests?take=1', 'status': 401},
                    {'path': '/api/work-requests?take=1', 'status': 302}]:
                    with self.subTest(failure=failure):
                        failures.clear(); failures.update(failure); events.clear()
                        with patch('deployment.time.monotonic', side_effect=[0, 2]):
                            with self.assertRaisesRegex(d.DeploymentError, 'Smoke failed'):
                                d.Deployment.smoke(self.engine, NEW)
                        self.assertFalse(any(path == '/should-never-receive-api-key' for path, _ in events))
        finally:
            server.shutdown(); server.server_close(); thread.join(timeout=5)

    def test_smoke_rejects_exited_worker(self):
        self.engine.command = lambda *args, **kwargs: b'[{"State":"exited"}]'
        with self.assertRaisesRegex(d.DeploymentError, 'Worker is not running'):
            self.engine.worker_ready(NEW)


class ReleaseTests(unittest.TestCase):
    def test_rollback_policy_rejects_invalid_types_versions_and_self_reference(self):
        self.assertEqual(['1.0.0'], release.rollback_policy({'rollbackCompatibleFrom': ['1.0.0']}, '1.1.0'))
        for value in [[], {}, {'rollbackCompatibleFrom': '1.0.0'}, {'rollbackCompatibleFrom': [None]},
                      {'rollbackCompatibleFrom': ['1.1.0']}, {'rollbackCompatibleFrom': ['01.0.0']}]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                release.rollback_policy(value, '1.1.0')

    def test_semver_tags(self):
        for tag in ['v0.0.0', 'v1.2.3', 'v20.4.18-rc.1', 'v1.0.0-alpha-1']:
            with self.subTest(tag=tag):
                self.assertEqual(tag[1:], release.version(tag))

    def test_invalid_or_unsafe_tags_are_rejected(self):
        for tag in ['1.2.3', 'v01.2.3', 'v1.2', 'v1.2.3.4', 'v1.2.3+build', 'v1.2.3-01',
                    'v1.2.3-rc.00', 'v1.2.3\n', 'v1.2.3;rm', 'v1.2.3-$(id)', 'v1.2.3-']:
            with self.subTest(tag=tag):
                with self.assertRaises(ValueError):
                    release.version(tag)

    def test_changelog_limits_commit_range_and_escapes_subjects(self):
        with tempfile.TemporaryDirectory() as directory:
            def git(*args):
                return subprocess.check_output(['git', '-C', directory, *args], stderr=subprocess.DEVNULL, text=True)
            git('init'); git('config', 'user.email', 'fixture@example.invalid'); git('config', 'user.name', 'Fixture')
            git('commit', '--allow-empty', '-m', 'chore: before release'); git('tag', 'v1.0.0')
            git('commit', '--allow-empty', '-m', 'feat(api)!: <b>breaking</b> [link](https://invalid)')
            git('commit', '--allow-empty', '-m', 'fix: current fix'); git('tag', 'v1.1.0')
            real = subprocess.check_output
            def routed(argv, **kwargs):
                return real(['git', '-C', directory, *argv[1:]], **kwargs)
            with patch('release.subprocess.check_output', side_effect=routed):
                notes = release.changelog('v1.1.0', 'v1.0.0')
            self.assertIn('Breaking changes', notes)
            self.assertIn('Fixes', notes)
            self.assertIn('&lt;b&gt;', notes)
            self.assertIn('\\[link\\]', notes)
            self.assertNotIn('before release', notes)


@unittest.skipUnless(shutil.which('docker'), 'Docker Compose CLI unavailable')
class ComposeTests(unittest.TestCase):
    def test_real_compose_parser_isolates_staging_and_production_without_builds_or_public_databases(self):
        with tempfile.TemporaryDirectory() as directory:
            env = Path(directory) / 'runtime.env'
            values = dict(POSTGRES_USER='hrm', POSTGRES_DB='hrm', POSTGRES_PASSWORD='synthetic-only',
                CONNECTIONSTRINGS__DEFAULT='Host=postgres;Port=5432;Database=hrm;Username=hrm;Password=synthetic-only',
                RABBIT_USER='hrm', RABBIT_PASSWORD='synthetic-only', NOTIFICATIONS_SECRET_KEY=base64.b64encode(b'x' * 32).decode(),
                PUBLIC_BASE_URL='https://example.invalid', WORKSPACE_HOST_PATH=directory, DOCKER_GID='123')
            values.update({key: hashlib.sha256(key.encode()).hexdigest() for key in ['OPERATOR_API_KEY_HASH', 'SMOKE_API_KEY_HASH', 'APPROVER_API_KEY_HASH', 'METRICS_API_KEY_HASH']})
            values.update({'HRM_' + name.upper() + '_IMAGE': OLD['images'][name] for name in d.NAMES})
            env.write_text('\n'.join(key + '=' + val for key, val in values.items()))
            for environment, port in [('production', '18080'), ('staging', '18081')]:
                with self.subTest(environment=environment):
                    argv = ['docker', 'compose', '--env-file', str(env), '--project-name', 'hrm-' + environment, '-f', str(ROOT / 'deploy/docker-compose.prod.yml')]
                    if environment == 'staging':
                        argv += ['-f', str(ROOT / 'deploy/docker-compose.staging.yml')]
                    argv += ['--profile', 'ops', '--profile', 'images', 'config', '--format', 'json']
                    process_env = {key: val for key, val in os.environ.items() if key in ['PATH', 'HOME', 'DOCKER_CONFIG']}
                    config = json.loads(subprocess.check_output(argv, env=process_env, stderr=subprocess.PIPE))
                    self.assertEqual('hrm-' + environment, config['name'])
                    services = config['services']
                    self.assertFalse(any('build' in service or 'container_name' in service for service in services.values()))
                    for name in ['postgres', 'redis', 'rabbitmq']:
                        self.assertNotIn('ports', services[name])
                    self.assertEqual([port], [p['published'] for p in services['hrm-api']['ports']])
                    self.assertEqual('127.0.0.1', services['hrm-api']['ports'][0]['host_ip'])
                    worker_env = services['hrm-worker']['environment']
                    self.assertEqual('Production', worker_env['DOTNET_ENVIRONMENT'])
                    self.assertEqual('false', worker_env['Sandbox__AllowNoSandbox'])
                    self.assertEqual('Docker', worker_env['Sandbox__Backend'])
                    self.assertIn('hrm-migrate', services)
                    self.assertEqual(OLD['images']['sandbox'], worker_env['Sandbox__Docker__Image'])
                    self.assertEqual('work:approve', services['hrm-api']['environment']['Auth__ApiKeys__2__Scopes__0'])
                    self.assertFalse(any(key.startswith('Auth__ApiKeys__0__Scopes') and val == 'work:approve' for key, val in services['hrm-api']['environment'].items()))


if __name__ == '__main__':
    unittest.main(verbosity=2)
