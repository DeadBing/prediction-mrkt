import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import run
from pilot_client import ApiError
from test_strategy import fixture


class Exchange:
    def __init__(self):
        self.now = datetime(2026, 11, 28, 12, tzinfo=timezone.utc)
        self.markets, self.books = {}, {}
        self.bots = [Bot(self, i) for i in range(3)]
        self.connects = []
        self.drop, self.delayed = None, None
        self.placed = []
        self.books_read = []

    def market(self, key):
        m, b = fixture()
        m.update(id=key, title="Test " + key, status="Open", opensAt=self.now.isoformat(),
                 closesAt=(self.now + timedelta(days=40)).isoformat())
        b["marketId"] = key
        self.markets[key], self.books[key] = m, b

    def connect(self, origin, directory, count, may_register):
        self.connects.append(may_register())
        return self.bots


class Bot:
    def __init__(self, exchange, index):
        self.x, self.handle, self.wallet_id = exchange, f"bot{index}", f"wallet{index}"
        self.orders, self.committed = [], {}

    def get(self, path):
        if path == "/api/markets":
            return list(self.x.markets.values())
        if path.startswith("/api/markets/"):
            key = path.split("/")[3]
            if path.endswith("/book"):
                self.x.books_read.append(key)
                return self.x.books[key]
            return self.x.markets[key]
        if "activeOnly" in path:
            return [order for order in self.orders if order["open"]]
        return self.orders[:1] if path.endswith("take=1") else self.orders

    def commit(self, body):
        key = body["clientOrderId"]
        if key not in self.committed:
            remote = dict(body, id=f"srv-{key}", open=body["timeInForce"] == "GoodTillCancelled")
            self.orders.insert(0, remote)
            self.committed[key] = {"orderId": remote["id"]}
        return self.committed[key]

    def post(self, path, body, permitted):
        if not permitted():
            raise ApiError(0, "pilot_window_closed")
        self.x.placed.append(dict(body))
        drop = self.x.drop
        self.x.drop = None
        if isinstance(drop, ApiError):
            raise drop
        if drop == "before":
            self.x.delayed = dict(body)
            raise ApiError(0, "transport_error")
        result = self.commit(body)
        if drop == "after":
            raise ApiError(0, "transport_error")
        return result

    def delete(self, path):
        next(order for order in self.orders if path.endswith(order["id"]))["open"] = False
        return {}


class PilotRunnerTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.private = Path(temp.name) / "state"
        self.private.mkdir()
        self.report = Path(temp.name) / "report"
        self.x = Exchange()
        self.deadline = self.x.now + timedelta(days=1)
        self.stop = False

    def start(self, activation=True):
        pilot = run.Pilot("https://test.invalid", self.private, self.report,
                          self.deadline if activation else None, lambda: self.x.now,
                          self.x.connect, lambda: self.stop)
        self.addCleanup(pilot.db.close)
        return pilot

    def read(self):
        return json.loads((self.report / "report.json").read_text("utf-8"))

    def test_missing_activation_and_expired_launch_create_no_participants(self):
        self.assertTrue(self.start(False).step())
        self.x.now = self.deadline
        self.assertTrue(self.start().step())
        self.assertEqual(self.x.connects, [])
        self.assertFalse(self.report.exists())

    def test_restart_deadline_is_pinned_and_completed_is_inert(self):
        pilot = self.start()
        original = pilot.end
        pilot.step()
        self.assertEqual(self.read()["walletIds"], [b.wallet_id for b in self.x.bots])
        self.x.now = original + timedelta(minutes=1)
        resumed = self.start(False)
        self.assertEqual(resumed.end, original)
        self.assertTrue(resumed.step())
        self.assertEqual(self.x.connects, [True, False])
        self.assertEqual(self.read()["status"], "Completed")
        (self.report / "report.json").write_text('{"status":"Cleanup"}', encoding="utf-8")
        self.assertTrue(self.start(False).step())
        self.assertEqual(self.read()["status"], "Completed")
        self.assertEqual(self.x.connects, [True, False])

    def test_new_markets_rotate_and_restarts_do_not_bypass_revisit_or_pace(self):
        for key in ("a", "b"):
            self.x.market(key)
        pilot = self.start()
        pilot.step()
        self.assertEqual([o["marketId"] for o in self.x.placed], ["a", "a"])
        self.assertFalse(any(o["open"] for b in self.x.bots for o in b.orders))
        resumed = self.start(False)
        resumed.step()
        self.assertEqual(len(self.x.placed), 2)
        self.x.now += timedelta(seconds=46)
        resumed.step()
        self.assertEqual([o["marketId"] for o in self.x.placed[-2:]], ["b", "b"])
        self.assertTrue(all(bot.orders for bot in self.x.bots))
        self.x.now += timedelta(seconds=46)
        resumed.step()
        self.assertEqual(len(self.x.placed), 4)
        self.x.now += timedelta(hours=1)
        resumed.step()
        self.assertEqual(self.x.placed[-1]["marketId"], "a")
        self.assertEqual((self.read()["markets"], self.read()["eligibleNow"]), (2, 2))

    def test_restart_replays_exact_persisted_order_once_and_releases_it(self):
        self.x.market("a")
        self.x.drop = "before"
        pilot = self.start()
        pilot.step()
        self.assertEqual(pilot.db.execute("SELECT count(*) FROM intents WHERE pending=1").fetchone()[0], 1)
        resumed = self.start(False)
        resumed.step()
        self.assertEqual(self.x.placed, [self.x.delayed, self.x.delayed])
        self.assertEqual(len(self.x.bots[0].committed), 1)
        self.assertFalse(self.x.bots[0].orders[0]["open"])
        self.assertEqual(resumed.db.execute("SELECT count(*) FROM charges").fetchone()[0], 1)

    def test_lost_response_after_commit_finds_order_without_submitting_again(self):
        self.x.market("a")
        self.x.drop = "after"
        self.start().step()
        self.start(False).step()
        self.assertEqual(len(self.x.placed), 1)
        self.assertFalse(self.x.bots[0].orders[0]["open"])

    def test_unanswered_then_rejected_gtc_does_not_starve_other_markets(self):
        for name in ("a", "b", "c"):
            self.x.market(name)
        self.x.drop = "before"
        pilot = self.start()
        pilot.step()
        self.x.now += timedelta(seconds=46)
        self.x.drop = ApiError(409, "market_not_available")
        pilot.step()
        self.assertEqual([o["marketId"] for o in self.x.placed], ["a", "a", "b", "b"])
        self.x.now += timedelta(seconds=46)
        pilot.step()
        self.assertEqual([o["marketId"] for o in self.x.placed[-2:]], ["c", "c"])
        self.assertEqual(pilot.db.execute("SELECT pending FROM intents WHERE market='a'").fetchone()[0], 2)

    def test_rejections_exclude_authentication_throttle_and_unknown_outcomes(self):
        for index, (error, count) in enumerate(((ApiError(401, "http_401"), 0), (ApiError(429, "http_429"), 0),
                                                (ApiError(400, "csrf_failed"), 0),
                                                (ApiError(400, "command_rejected"), 1))):
            self.x.market(str(index))
            self.x.drop = error
            self.start().step()
            self.assertEqual(self.read()["rejections"], count)
            self.x.now += timedelta(seconds=46)

    def test_late_gtc_is_drained_after_deadline_and_never_replayed(self):
        self.x.market("a")
        self.x.drop = "before"
        pilot = self.start()
        pilot.step()
        self.x.now = pilot.end
        resumed = self.start(False)
        self.assertFalse(resumed.step())
        self.assertEqual(self.read()["status"], "Cleanup")
        self.x.bots[0].commit(self.x.delayed)
        self.assertTrue(resumed.step())
        self.assertFalse(self.x.bots[0].orders[0]["open"])
        self.assertEqual(len(self.x.placed), 1)

    def test_shutdown_cancels_remainders_without_replaying_missing_orders(self):
        self.x.market("a")
        self.x.drop = "before"
        pilot = self.start()
        pilot.step()
        self.stop = True
        pilot.step()
        self.assertEqual(len(self.x.placed), 1)
        self.assertEqual(self.read()["status"], "Cleanup")
        self.x.bots[0].commit(self.x.delayed)
        pilot.step()
        self.assertFalse(self.x.bots[0].orders[0]["open"])
        self.assertEqual(len(self.x.placed), 1)

    def test_daily_and_lifetime_caps_cover_all_bots_and_all_markets(self):
        self.x.market("a")
        self.x.market("b")
        pilot = self.start()
        with patch.object(run, "MARKET_DAY_CAP", 10000), patch.object(run, "DAY_CAP", 10000), patch.object(run, "RUN_CAP", 20000):
            pilot.step()
            self.x.now += timedelta(hours=1)
            pilot.step()
            self.assertEqual(len(self.x.placed), 2)
            self.x.now += timedelta(days=1)
            pilot.step()
            self.assertEqual(len(self.x.placed), 4)
            self.x.now += timedelta(days=1)
            pilot.step()
            self.assertEqual(len(self.x.placed), 4)

    def test_state_lock_refuses_second_runner(self):
        with run.singleton(self.private):
            with self.assertRaises(OSError):
                with run.singleton(self.private):
                    self.fail("second runner acquired lock")

    def test_revisit_rate_survives_restart_and_protects_late_first_visits(self):
        for key in ("a", "b"):
            self.x.market(key)
        pilot = self.start()
        pilot.step()
        self.x.now += timedelta(seconds=46)
        pilot.step()
        self.x.now += timedelta(hours=1)
        pilot.step()  # 1 VUSD repeat on A: the next repeat may start after 450 seconds.
        resumed = self.start(False)
        self.x.now += timedelta(seconds=46)
        resumed.step()
        self.assertEqual(self.x.books_read, ["a", "b", "a"])
        self.x.market("new")
        resumed.step()
        self.assertEqual(self.x.books_read[-1], "new")
        self.x.now += timedelta(seconds=405)
        resumed.step()
        self.assertEqual(self.x.books_read[-1], "b")
        day = self.x.now.date().isoformat()
        with resumed.db:
            resumed.db.execute("INSERT INTO charges VALUES(?,?,?,?)", (day, "earlier", "old", 220 * run.PAYOUT))
        self.x.now += timedelta(hours=3)
        resumed.step()
        self.assertEqual(self.x.books_read[-1], "b")
        self.x.market("evening")
        resumed.step()
        self.assertEqual(self.x.placed[-1]["marketId"], "evening")

    def test_budget_deferral_skips_book_until_midnight_without_consuming_first_visit(self):
        self.x.now = self.x.now.replace(hour=23, minute=59)
        self.x.market("new")
        pilot = self.start()
        day = self.x.now.date().isoformat()
        with pilot.db:
            pilot.db.execute("INSERT INTO charges VALUES(?,?,?,?)", (day, "earlier", "old", run.DAY_CAP - 5000))
        pilot.step()
        self.assertEqual(self.x.books_read, ["new"])
        self.assertEqual(self.read()["markets"], 0)
        self.x.now += timedelta(seconds=46)
        self.start(False).step()
        self.assertEqual(self.x.books_read, ["new"])
        self.x.now += timedelta(seconds=46)
        self.start(False).step()
        self.assertEqual(self.x.books_read, ["new", "new"])
        self.assertEqual(self.x.placed[-1]["marketId"], "new")


if __name__ == "__main__":
    unittest.main()
