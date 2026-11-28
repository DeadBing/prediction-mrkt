"""Bounded 30-day Premarex participant pilot. Run with --help for operator options."""

import argparse
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import signal
import sqlite3
import tempfile
import threading
from uuid import uuid4

from pilot_client import ApiError, PilotClient, connect_bots
from pilot_strategy import PAYOUT, eligible, plan


CADENCE = 45
REVISIT = 3600
REVISIT_ATOMS_PER_HOUR = 8 * PAYOUT
MARKET_DAY_CAP = 10 * PAYOUT
DAY_CAP = 300 * PAYOUT
RUN_CAP = 9000 * PAYOUT
TERMINAL_MARKETS = {"Closed", "Resolving", "Settling", "Settled", "Cancelled"}


def utcnow():
    return datetime.now(timezone.utc)


def business_rejection(error):
    if "csrf" in error.code or "antiforgery" in error.code:
        return False
    return error.status in (409, 422) or (error.status == 400 and error.code != "http_400")


def utc_argument(value):
    try:
        instant = datetime.fromisoformat(value.replace("Z", "+00:00"))
        if instant.utcoffset() != timedelta(0):
            raise ValueError()
        return instant
    except ValueError:
        raise argparse.ArgumentTypeError("Expected an ISO-8601 UTC activation deadline") from None


@contextmanager
def singleton(state_dir):
    state_dir.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (state_dir / "runner.lock").open("a+b") as lock:
        if os.name == "nt":
            import msvcrt
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield


class Pilot:
    def __init__(self, origin, state_dir, report_dir, activate_before, clock=utcnow,
                 connector=connect_bots, stopping=lambda: False):
        self.origin = PilotClient(origin).base_url
        self.state_dir, self.report_dir = Path(state_dir), Path(report_dir)
        if self.report_dir.resolve() == self.state_dir.resolve() or self.state_dir.resolve().is_relative_to(self.report_dir.resolve()):
            raise ValueError("Private pilot state must be outside the report directory")
        self.clock, self.connector, self.stopping = clock, connector, stopping
        self.clients = None
        self.db = sqlite3.connect(self.state_dir / "run.sqlite")
        self.db.row_factory = sqlite3.Row
        self.db.executescript("""
            CREATE TABLE IF NOT EXISTS run (
                id INTEGER PRIMARY KEY CHECK(id=1), origin TEXT, start TEXT, end TEXT,
                status TEXT, wallets TEXT, eligible INTEGER DEFAULT 0, rejected INTEGER DEFAULT 0);
            CREATE TABLE IF NOT EXISTS visits (market TEXT PRIMARY KEY, at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS repeat_clock (id INTEGER PRIMARY KEY CHECK(id=1), next_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS deferred_books (market TEXT PRIMARY KEY, until INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS intents (
                id TEXT PRIMARY KEY, bot INTEGER, market TEXT, title TEXT, body TEXT,
                previous_order TEXT, pending INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS charges (
                day TEXT, id TEXT, market TEXT, atoms INTEGER, PRIMARY KEY(day, id));
            CREATE INDEX IF NOT EXISTS charges_market_day ON charges(day, market);
            CREATE TABLE IF NOT EXISTS trace (
                id INTEGER PRIMARY KEY, at TEXT, bot TEXT, marketId TEXT, marketTitle TEXT,
                action TEXT, status TEXT, detail TEXT);
        """)
        row = self.run()
        now = clock()
        if row is None and activate_before is not None and now < activate_before and not stopping():
            with self.db:
                self.db.execute("INSERT INTO run(id,origin,start,end,status,wallets) VALUES(1,?,?,?,'Running','[]')",
                                (self.origin, now.isoformat(), (now + timedelta(days=30)).isoformat()))
            row = self.run()
        if row and row["origin"] != self.origin:
            raise ValueError("Existing pilot state belongs to a different API origin")
        self.end = datetime.fromisoformat(row["end"]) if row else None

    def run(self):
        return self.db.execute("SELECT * FROM run WHERE id=1").fetchone()

    def active(self):
        return self.end is not None and not self.stopping() and self.clock() < self.end

    def trace(self, action, status, detail, market=None, bot="pilot"):
        market = market or {}
        with self.db:
            self.db.execute("INSERT INTO trace(at,bot,marketId,marketTitle,action,status,detail) VALUES(?,?,?,?,?,?,?)",
                            (self.clock().isoformat(), bot, market.get("id"), str(market.get("title") or "")[:180] or None,
                             action, status, detail))
            self.db.execute("DELETE FROM trace WHERE id <= (SELECT MAX(id)-60 FROM trace)")

    def report(self):
        row = self.run()
        if not row:
            return
        recent = self.db.execute("SELECT at,bot,marketId,marketTitle,action,status,detail FROM trace ORDER BY id DESC")
        data = {"status": row["status"], "startsAt": row["start"], "endsAt": row["end"],
                "updatedAt": self.clock().isoformat(), "walletIds": json.loads(row["wallets"]),
                "eligibleNow": row["eligible"], "rejections": row["rejected"],
                "markets": self.db.execute("SELECT count(*) FROM visits").fetchone()[0],
                "recent": [dict(item) for item in recent]}
        self.report_dir.mkdir(mode=0o755, parents=True, exist_ok=True)
        fd, name = tempfile.mkstemp(dir=self.report_dir, suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as stream:
                json.dump(data, stream, ensure_ascii=False, separators=(",", ":"))
                stream.flush()
                os.fsync(stream.fileno())
            os.chmod(name, 0o644)
            os.replace(name, self.report_dir / "report.json")
        finally:
            Path(name).unlink(missing_ok=True)

    def connect(self):
        if self.clients:
            return
        pinned = json.loads(self.run()["wallets"])
        clients = self.connector(self.origin, self.state_dir, count=3,
                                 may_register=lambda: not pinned and self.active())
        wallets = [c.wallet_id for c in clients]
        if len(set(wallets)) != 3 or (pinned and wallets != pinned):
            raise ApiError(0, "pilot_wallets_changed")
        with self.db:
            self.db.execute("UPDATE run SET wallets=? WHERE id=1", (json.dumps(wallets),))
        self.clients = clients
        self.trace("Connect", "Ok", "connected")

    def sweep(self):
        """Drain all active orders on the dedicated wallets. Repeat first page as deletes advance it."""
        for bot in self.clients:
            while True:
                rows = bot.get("/api/account/orders?activeOnly=true&take=100")
                if not isinstance(rows, list):
                    raise ApiError(200, "invalid_active_orders")
                if not rows:
                    break
                for row in rows:
                    bot.delete("/api/orders/" + row["id"])
                    self.trace("Cancel", "Ok", "remainder_released",
                               {"id": row["marketId"], "title": row.get("marketTitle")}, bot.handle)

    def finish_intent(self, key, rejected=False):
        with self.db:
            self.db.execute("UPDATE intents SET pending=0 WHERE id=?", (key,))
            if rejected:
                self.db.execute("UPDATE run SET rejected=rejected+1 WHERE id=1")

    def affordable(self, market, amount, day):
        usage = self.db.execute("""SELECT COALESCE(SUM(atoms),0),
            COALESCE(SUM(CASE WHEN day=? THEN atoms END),0),
            COALESCE(SUM(CASE WHEN day=? AND market=? THEN atoms END),0) FROM charges""",
            (day, day, market)).fetchone()
        return all(current + amount <= limit for current, limit in zip(usage, (RUN_CAP, DAY_CAP, MARKET_DAY_CAP)))

    def send(self, bot_id, market, body, previous=None, recovering=False):
        day = self.clock().date().isoformat()
        key = body["clientOrderId"]
        gross = body["limitPriceAtoms"] * body["quantity"]
        charged = self.db.execute("SELECT 1 FROM charges WHERE day=? AND id=?", (day, key)).fetchone()
        if not self.active() or (not charged and not self.affordable(market["id"], gross, day)):
            return False
        with self.db:
            if not recovering:
                self.db.execute("INSERT INTO intents VALUES(?,?,?,?,?,?,1)",
                                (key, bot_id, market["id"], str(market.get("title") or "")[:180], json.dumps(body), previous))
            self.db.execute("INSERT OR IGNORE INTO charges VALUES(?,?,?,?)", (day, key, market["id"], gross))
        bot = self.clients[bot_id]
        try:
            result = bot.post("/api/orders", body, permitted=lambda: self.active() and self.clock().date().isoformat() == day)
            if not isinstance(result, dict) or not result.get("orderId"):
                raise ApiError(200, "invalid_order_response")
        except ApiError as error:
            # An earlier timed-out replay may still commit, even when this attempt hit ingress/auth limits.
            definite = error.status in (400, 401, 403, 404, 409, 422, 429)
            if not recovering and (definite or error.code == "pilot_window_closed"):
                self.finish_intent(key, rejected=business_rejection(error))
            self.trace("Place", "Error", error.code, market, bot.handle)
            raise
        self.finish_intent(key)
        self.trace("Place", "Ok", "order_accepted", market, bot.handle)
        return True

    def recorded(self, intent, body):
        """Only this process trades these accounts. Examine orders since the pre-submit checkpoint."""
        path = "/api/account/orders?take=100"
        while True:
            rows = self.clients[intent["bot"]].get(path)
            for row in rows:
                if row["id"] == intent["previous_order"]:
                    return False
                if all(row.get(k) == body[k] for k in ("marketId", "outcomeId", "side", "timeInForce", "quantity", "limitPriceAtoms")):
                    return True
            if len(rows) < 100:
                return False
            path = "/api/account/orders?take=100&afterId=" + rows[-1]["id"]

    def recover(self):
        """When new exposure is closed, only read and cancel. A late GTC must not escape cleanup."""
        self.sweep()
        unresolved = set()
        for item in self.db.execute("SELECT * FROM intents WHERE pending != 0 ORDER BY rowid").fetchall():
            body = json.loads(item["body"])
            market = {"id": item["market"], "title": item["title"]}
            if body["timeInForce"] != "GoodTillCancelled" and not self.active():
                self.finish_intent(item["id"])
                continue
            if body["timeInForce"] == "GoodTillCancelled" and self.recorded(item, body):
                self.sweep()
                self.finish_intent(item["id"])
                continue
            try:
                current = self.clients[0].get("/api/markets/" + item["market"])
            except ApiError as error:
                if error.status != 404:
                    raise
                unresolved.add(item["market"])
                continue
            if current["status"] in TERMINAL_MARKETS:
                self.finish_intent(item["id"])
                continue
            if item["pending"] == 1 and self.active() and eligible(current, self.clock()):
                try:
                    if self.send(item["bot"], market, body, recovering=True):
                        self.sweep()
                        continue
                except ApiError as error:
                    if not business_rejection(error):
                        raise
                    # A rejected replay cannot disprove an earlier in-flight submission. Monitor
                    # this market passively and continue the pilot on independent markets.
                    with self.db:
                        self.db.execute("UPDATE intents SET pending=2 WHERE id=?", (item["id"],))
            unresolved.add(item["market"])
        return unresolved

    def visit(self, unresolved):
        catalog = self.clients[0].get("/api/markets")
        now = self.clock()
        markets = [m for m in catalog if eligible(m, now)]
        with self.db:
            self.db.execute("UPDATE run SET eligible=? WHERE id=1", (len(markets),))
        self.trace("Scan", "Ok", "catalog_read")
        visits = dict(self.db.execute("SELECT market,at FROM visits").fetchall())
        timestamp = int(now.timestamp())
        if timestamp - max(visits.values(), default=0) < CADENCE or not self.active():
            return
        day = now.date().isoformat()
        spent = dict(self.db.execute("SELECT market,SUM(atoms) FROM charges WHERE day=? GROUP BY market", (day,)))
        day_spent = sum(spent.values())
        run_spent = self.db.execute("SELECT COALESCE(SUM(atoms),0) FROM charges").fetchone()[0]
        if day_spent >= DAY_CAP or run_spent >= RUN_CAP:
            return
        next_repeat = self.db.execute("SELECT COALESCE(MAX(next_at),0) FROM repeat_clock").fetchone()[0]
        deferred = {row[0] for row in self.db.execute("SELECT market FROM deferred_books WHERE until>?", (timestamp,))}
        choices = []
        for market in markets:
            key = market["id"]
            if key in unresolved or key in deferred:
                continue
            available = min(DAY_CAP - day_spent, RUN_CAP - run_spent, MARKET_DAY_CAP - spent.get(key, 0))
            if key in visits:
                if timestamp - visits[key] < REVISIT or timestamp < next_repeat:
                    continue
                available = min(available, DAY_CAP * 3 // 4 - day_spent)
            minimum = market.get("minimumOrderAtoms")
            if available >= max(100, minimum if type(minimum) is int else 100):
                choices.append(market)
        if not choices:
            return
        market = min(choices, key=lambda m: (visits.get(m["id"], 0), m.get("tradingClosesAt") or m["closesAt"], m["id"]))
        self.trace("Scan", "Ok", "market_selected", market)
        try:
            book = self.clients[0].get("/api/markets/" + market["id"] + "/book")
        except ApiError:
            with self.db:
                self.db.execute("INSERT OR REPLACE INTO deferred_books VALUES(?,?)", (market["id"], timestamp + CADENCE * 2))
            raise
        orders = plan(market, book)
        gross = sum(body["limitPriceAtoms"] * body["quantity"] for _, body in orders)
        revisit = market["id"] in visits
        if self.clock().date() != now.date():
            return
        if not self.affordable(market["id"], gross, day) or (revisit and day_spent + gross > DAY_CAP * 3 // 4):
            midnight = (now + timedelta(days=1)).replace(hour=0, minute=0, second=0, microsecond=0)
            with self.db:
                self.db.execute("INSERT OR REPLACE INTO deferred_books VALUES(?,?)", (market["id"], int(midnight.timestamp())))
            self.trace("Scan", "Skipped", "budget_limit", market)
            return
        with self.db:
            self.db.execute("INSERT OR REPLACE INTO visits VALUES(?,?)", (market["id"], timestamp))
            if revisit and orders:
                delay = (gross * 3600 + REVISIT_ATOMS_PER_HOUR - 1) // REVISIT_ATOMS_PER_HOUR
                self.db.execute("INSERT OR REPLACE INTO repeat_clock VALUES(1,?)", (timestamp + delay,))
        if not orders:
            self.trace("Scan", "Skipped", "no_executable_plan", market)
            return
        rotation = self.db.execute("SELECT count(*) FROM intents").fetchone()[0] % len(self.clients)
        try:
            for role, body in orders:
                bot_id = (role + rotation) % len(self.clients)
                if not self.active() or not eligible(market, self.clock()):
                    break
                previous = None
                if body["timeInForce"] == "GoodTillCancelled":
                    latest = self.clients[bot_id].get("/api/account/orders?take=1")
                    previous = latest[0]["id"] if latest else None
                if not self.send(bot_id, market, dict(body, clientOrderId=str(uuid4())), previous):
                    break
        finally:
            self.sweep()

    def step(self):
        """Run one bounded cycle. Return true after terminal cleanup or if activation was never authorized."""
        row = self.run()
        if not row:
            return True
        if row["status"] == "Completed":
            # A crash may have occurred between the durable completion commit and the report rename.
            self.report()
            return True
        active = self.active()
        with self.db:
            self.db.execute("UPDATE run SET status=? WHERE id=1", ("Running" if active else "Cleanup",))
        try:
            unresolved = set()
            if active or json.loads(row["wallets"]):
                self.connect()
                unresolved = self.recover()
            if self.active():
                self.visit(unresolved)
            elif self.clock() >= self.end and not unresolved:
                self.trace("Stop", "Ok", "deadline_reached")
                with self.db:
                    self.db.execute("UPDATE run SET status='Completed' WHERE id=1")
                return True
        except ApiError as error:
            if error.status in (401, 403):
                self.clients = None
            self.trace("Scan" if self.clients else "Connect", "Error", error.code)
        except (KeyError, TypeError, ValueError):
            self.trace("Scan", "Error", "invalid_api_shape")
        finally:
            self.report()
        return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--origin", required=True)
    parser.add_argument("--state-dir", required=True, type=Path)
    parser.add_argument("--report-dir", required=True, type=Path)
    parser.add_argument("--activate-before", type=utc_argument)
    parser.add_argument("--idle-on-complete", action="store_true")
    args = parser.parse_args()
    stop = threading.Event()
    for sig in (signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, lambda *_: stop.set())
    with singleton(args.state_dir):
        pilot = Pilot(args.origin, args.state_dir, args.report_dir, args.activate_before, stopping=stop.is_set)
        try:
            while not stop.is_set():
                if pilot.step():
                    if args.idle_on_complete:
                        stop.wait()
                    return
                delay = CADENCE
                if pilot.active():
                    delay = min(delay, max(0, (pilot.end - pilot.clock()).total_seconds()))
                stop.wait(delay)
            pilot.step()
        finally:
            pilot.db.close()


if __name__ == "__main__":
    main()
