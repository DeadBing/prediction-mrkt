import json
import sqlite3
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from uuid import uuid4

import check_start


class SmokeTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.state = Path(directory.name)
        self.file = self.state / "report.json"
        self.now = datetime(2026, 11, 28, 12, tzinfo=timezone.utc)
        self.start = self.now - timedelta(hours=1)
        self.end = self.start + timedelta(days=30)
        self.snapshot = {"status": "Running", "startsAt": self.start.isoformat(), "endsAt": self.end.isoformat(),
                         "updatedAt": self.now.isoformat(), "walletIds": [str(uuid4()) for _ in range(3)],
                         "markets": 0, "eligibleNow": 0,
                         "recent": [{"at": self.now.isoformat(), "action": "Scan", "status": "Ok", "detail": "catalog_read"}]}

    def observe(self):
        self.file.write_text(json.dumps(self.snapshot), encoding="utf-8")
        return check_start.observe(self.file, self.state, self.now + timedelta(days=1), self.now,
                                   self.now - timedelta(seconds=2))

    def test_running_empty_catalog_succeeds_only_after_real_discovery(self):
        result, text = self.observe()
        self.assertTrue(result)
        self.assertIn("eligibleNow=0", text)
        self.assertTrue(all(identifier not in text for identifier in self.snapshot["walletIds"]))
        self.snapshot["recent"][0]["detail"] = "connected"
        self.assertFalse(self.observe()[0])

    def test_stale_previous_heartbeat_and_missing_wallet_fail(self):
        self.snapshot["updatedAt"] = (self.now - timedelta(minutes=6)).isoformat()
        self.assertIn("stale_report", self.observe()[1])
        self.snapshot["updatedAt"] = (self.now - timedelta(seconds=3)).isoformat()
        self.assertIn("awaiting_new_heartbeat", self.observe()[1])
        self.snapshot["walletIds"].pop()
        self.assertIn("awaiting_enrollment", self.observe()[1])

    def test_terminal_report_needs_elapsed_window_and_trusted_output(self):
        self.snapshot.update(status="Completed", recent=[{"action": "Stop", "detail": "SECRET-VALUE"}])
        self.assertFalse(self.observe()[0])
        self.now = self.end + timedelta(days=3)
        self.snapshot["updatedAt"] = self.end.isoformat()
        ok, text = self.observe()
        self.assertTrue(ok)
        self.assertIn("Stop/other", text)
        self.assertNotIn("SECRET", text)

    def test_expired_first_launch_without_report_is_inactive_only_without_persisted_run(self):
        args = (self.file, self.state, self.now, self.now, self.now)
        self.assertTrue(check_start.observe(*args)[0])
        database = sqlite3.connect(self.state / "run.sqlite")
        with database:
            database.execute("CREATE TABLE run(id INTEGER)")
            database.execute("INSERT INTO run VALUES(1)")
        database.close()
        self.assertFalse(check_start.observe(*args)[0])
