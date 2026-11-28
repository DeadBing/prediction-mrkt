import fcntl
import importlib.util
import os
import stat
import subprocess
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
SHA = "a" * 40
SPEC = importlib.util.spec_from_file_location("backup_retention", ROOT / "scripts/retain-deploy-backups.py")
retention = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(retention)


class RetentionTests(unittest.TestCase):
    now = datetime(2026, 11, 22, 12, tzinfo=timezone.utc)
    verifier = [sys.executable, "-c", "import sys; sys.exit(sys.stdin.buffer.read() != b'archive')"]

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)

    def archive(self, age, content=b"archive"):
        made = self.now - timedelta(days=age)
        path = self.folder / f"{SHA}-{made:%Y%m%dT%H%M%SZ}.pg_dump"
        path.write_bytes(content)
        return path

    def test_keeps_three_latest_even_when_all_are_old(self):
        copies = [self.archive(age) for age in (40, 50, 60, 70)]
        retention.retain(self.folder, self.verifier, self.now)
        self.assertEqual([p.exists() for p in copies], [True, True, True, False])

    def test_keeps_every_archive_within_thirty_days_and_unmanaged_files(self):
        copies = [self.archive(age) for age in (1, 2, 3, 29.99, 30, 31)]
        unmanaged = [self.folder / name for name in (".incomplete-test", "manual.pg_dump", f"{SHA}-20261340T000000Z.pg_dump")]
        for path in unmanaged:
            path.write_bytes(b"manual")
        symlink = self.folder / f"{SHA}-20100101T000000Z.pg_dump"
        symlink.symlink_to(unmanaged[1])
        retention.retain(self.folder, self.verifier, self.now)
        self.assertEqual([p.exists() for p in copies], [True, True, True, True, False, False])
        self.assertTrue(all(p.exists() for p in unmanaged))
        self.assertTrue(symlink.is_symlink())

    def test_unreadable_recent_copy_does_not_count_towards_the_three(self):
        bad = self.archive(35, b"incomplete")
        copies = [self.archive(age) for age in (40, 45, 50, 60)]
        retention.retain(self.folder, self.verifier, self.now)
        self.assertTrue(bad.exists())
        self.assertEqual([p.exists() for p in copies], [True, True, True, False])

    def test_preserves_every_copy_if_three_cannot_be_verified(self):
        for age in (40, 50, 60, 70):
            self.archive(age, b"incomplete" if age <= 50 else b"archive")
        with self.assertRaises(SystemExit):
            retention.retain(self.folder, self.verifier, self.now)
        self.assertEqual(len(list(self.folder.iterdir())), 4)

    def test_scheduled_and_deployment_rotation_share_the_directory_lock(self):
        self.now = datetime(2001, 1, 1, tzinfo=timezone.utc)
        copies = [self.archive(age) for age in (40, 50, 60, 70)]
        command = [sys.executable, "-B", SPEC.origin, self.folder, *self.verifier]
        descriptor = os.open(self.folder, os.O_RDONLY | os.O_DIRECTORY)
        self.addCleanup(os.close, descriptor)
        fcntl.flock(descriptor, fcntl.LOCK_EX)
        with subprocess.Popen(command) as scheduled, subprocess.Popen(command) as deployment:
            try:
                with self.assertRaises(subprocess.TimeoutExpired):
                    scheduled.wait(timeout=0.25)
                self.assertIsNone(deployment.poll())
            finally:
                fcntl.flock(descriptor, fcntl.LOCK_UN)
            self.assertEqual(scheduled.wait(timeout=10), 0)
            self.assertEqual(deployment.wait(timeout=10), 0)
        self.assertEqual([p.exists() for p in copies], [True, True, True, False])


# Stub only external commands. Run the deployed script with a private filesystem
# so assertions also see the archive permissions, error trap and HTTP targets.
DOCKER = """#!/bin/sh
set -eu
if [ "$1" = compose ]; then
  [ "$2" = --env-file ] && [ "$3" = "$PREMAREX_DEPLOY_ROOT/.env" ] || exit 90
  shift 3
fi
echo "$*" >> "$TRACE"
case "$*" in
  *--schema-status) echo "PREMAREX_SCHEMA=$SCHEMA"; echo "PREMAREX_DATABASE=123/42/567" ;;
  *pg_control_system*) echo "$BACKUP_ID" ;;
  *to_regclass*) echo "$SAFETY" ;;
  *release_sha*) cat >/dev/null ;;
  "ps --quiet "*worker) echo "$RUNNING_WORKER" ;;
  "ps --quiet "*api) echo api-id ;;
  *pg_dump*) echo "$DUMP"; [ "$DUMP" != failed ] ;;
  "start api-id"|"start worker-id") ;;
  *"pg_restore --exit-on-error --file=/dev/null") [ "$(cat)" = PGDMP ] ;;
  "up -d --no-build "*) [ "$STARTUP" = ready ] ;;
  "port gateway 8080") echo "127.0.0.1:35551" ;;
  "ps --all --quiet worker") echo worker-id ;;
  *State.StartedAt*) echo "2026-11-22T12:00:00Z" ;;
  *Config.Env*) echo "[]" ;;
  "config --quiet"|"build"|"run --rm --no-deps gateway-config-check"|*--validate-seed-config|"up -d --wait postgres"|"restart gateway"|"stop --time 30 "*|ps) ;;
  *) echo "Unexpected docker command: $*" >&2; exit 91 ;;
esac
"""
CURL = """#!/bin/sh
set -eu
for url do :; done
echo "$url" >> "$TRACE"
case "$url" in
  */admin) [ "$ADMIN" = ready ] ;;
  */health/ready) echo '{"status":"ready"}' ;;
esac
"""


class DeployHeadTests(unittest.TestCase):
    def test_pinned_host_requires_current_release_alias(self):
        with tempfile.TemporaryDirectory() as directory:
            env = dict(os.environ, HOME=directory, VPS_SSH_HOST="", VPS_SSH_PORT="22",
                       VPS_SSH_KEY="test key")
            alias = "premarex-release-v2.invalid"
            raw_pin = "192.0.2.1 ssh-ed25519 test-public-key"
            alias_pin = f"# premarex-endpoint 192.0.2.1\n{alias} ssh-ed25519 test-public-key"
            for pins, expected in [(raw_pin, 2), (alias_pin + "\n" + raw_pin, 2), (alias_pin, 0)]:
                run = subprocess.run(["bash", ROOT / "scripts/configure-deploy-ssh.sh"],
                                     env={**env, "VPS_KNOWN_HOSTS": pins}, capture_output=True)
                self.assertEqual(run.returncode, expected, run.stderr)
            config = (Path(directory) / ".ssh/config").read_text()
            self.assertIn("HostName 192.0.2.1\n", config)
            self.assertIn(f"HostKeyAlias {alias}\n", config)
            self.assertIn("StrictHostKeyChecking yes", config)

    def test_only_current_main_can_deploy(self):
        with tempfile.TemporaryDirectory() as directory:
            git = Path(directory) / "git"
            git.write_text('#!/bin/sh\n[ "$*" = "ls-remote --exit-code origin refs/heads/main" ] || exit 2\nprintf "%s\\trefs/heads/main\\n" "$REMOTE_SHA"\nexit "$REMOTE_STATUS"\n')
            git.chmod(0o700)
            for remote, status, expected in [(SHA, "0", 0), ("b" * 40, "0", 1), (SHA, "2", 2)]:
                with self.subTest(remote=remote, status=status):
                    env = dict(os.environ, PATH=directory + os.pathsep + os.environ["PATH"],
                               REMOTE_SHA=remote, REMOTE_STATUS=status)
                    result = subprocess.run(["bash", ROOT / "scripts/check-deploy-head.sh", SHA], env=env,
                                            capture_output=True)
                    self.assertEqual(result.returncode, expected)


class DeploymentTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.trace = self.folder / "trace"
        for name, source in (("docker", DOCKER), ("curl", CURL)):
            path = self.folder / name
            path.write_text(source)
            path.chmod(0o700)

    def deploy(self, **overrides):
        environment = dict(os.environ, PATH=f"{self.folder}{os.pathsep}{os.environ['PATH']}",
                           PREMAREX_DEPLOY_ROOT=str(self.folder), TRACE=str(self.trace),
                           SCHEMA="pending", SAFETY="f", DUMP="PGDMP", STARTUP="ready", ADMIN="ready",
                           BACKUP_ID="123/42/567", RUNNING_WORKER="worker-id")
        return subprocess.run(["bash", ROOT / "scripts/deploy.sh", SHA], cwd=ROOT,
                              env={**environment, **overrides}, capture_output=True, text=True)

    def stops(self):
        return [line for line in self.trace.read_text().splitlines() if line.startswith("stop ")]

    def test_current_schema_keeps_services_running_and_uses_the_published_port(self):
        result = self.deploy(SCHEMA="current")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.stops(), [])
        trace = self.trace.read_text()
        self.assertNotIn("pg_dump", trace)
        self.assertEqual([line for line in trace.splitlines() if line.startswith("http://")],
                         ["http://127.0.0.1:35551/", "http://127.0.0.1:35551/admin", "http://127.0.0.1:35551/health/ready"])

    def test_admin_smoke_failure_after_start_leaves_both_services_running(self):
        result = self.deploy(ADMIN="failed", SAFETY="t")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.stops(), ["stop --time 30 worker-id", "stop --time 30 api-id"])
        trace = self.trace.read_text()
        self.assertIn("release_sha", trace)
        self.assertIn("restart gateway", trace)
        self.assertIn("http://127.0.0.1:35551/admin", trace)
        directory = self.folder / "artifacts/deploy-backups"
        archive, = directory.glob("*.pg_dump")
        self.assertEqual(archive.read_bytes(), b"PGDMP\n")
        self.assertEqual(stat.S_IMODE(archive.stat().st_mode), 0o600)
        self.assertEqual(stat.S_IMODE(directory.stat().st_mode), 0o700)

    def test_failed_migration_start_protects_the_cutover_and_refreshes_the_gateway(self):
        result = self.deploy(STARTUP="failed")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.stops(), ["stop --time 30 worker-id", "stop --time 30 api-id"] * 2)
        self.assertIn("restart gateway", self.trace.read_text())
        self.assertNotIn("http://", self.trace.read_text())
        self.assertNotIn("\nstart ", self.trace.read_text())

    def test_different_database_aborts_before_cutover(self):
        result = self.deploy(BACKUP_ID="123/43/567")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.stops(), [])
        self.assertNotIn("to_regclass", self.trace.read_text())
        self.assertNotIn("pg_dump", self.trace.read_text())

    def test_dump_failure_restores_only_previously_running_containers(self):
        result = self.deploy(DUMP="failed", RUNNING_WORKER="")
        self.assertNotEqual(result.returncode, 0)
        trace = self.trace.read_text().splitlines()
        self.assertIn("start api-id", trace)
        self.assertNotIn("start worker-id", trace)

    def test_unknown_safety_state_fails_before_touching_the_runtime(self):
        result = self.deploy(SAFETY="unknown")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.stops(), [])
        self.assertNotIn("pg_dump", self.trace.read_text())

    def test_unrecognized_schema_status_preserves_the_running_release(self):
        result = self.deploy(SCHEMA="unexpected")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.stops(), [])
        self.assertNotIn("up -d --no-build", self.trace.read_text())

    def test_incomplete_archive_is_never_published_and_migration_cannot_start(self):
        result = self.deploy(DUMP="partial")
        self.assertNotEqual(result.returncode, 0)
        self.assertNotIn("up -d --no-build", self.trace.read_text())
        self.assertEqual(list((self.folder / "artifacts/deploy-backups").iterdir()), [])
        self.assertIn("start api-id\nstart worker-id", self.trace.read_text())
