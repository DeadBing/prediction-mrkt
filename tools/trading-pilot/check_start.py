"""Read-only deployment smoke check for the trading pilot."""

import argparse
from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import re
import sqlite3
import sys
import time
from uuid import UUID


FRESH = timedelta(minutes=5)
SAFE_CODES = {
    "catalog_read", "connected", "market_selected", "no_executable_plan", "budget_limit",
    "order_accepted", "remainder_released", "deadline_reached", "transport_error",
    "pilot_wallets_changed", "pilot_identity_missing", "pilot_registration_closed", "pilot_window_closed",
    "registration_unavailable", "white_label_unavailable", "handle_already_registered",
    "account_exists_join_required", "unexpected_pilot_identity", "invalid_api_shape",
    "invalid_active_orders", "invalid_order_response", "invalid_csrf_response", "invalid_json_response",
    "market_not_available", "trading_fee_profile_changed", "platform_safe_stop",
    "command_rejected", "automatic_order_limits_invalid", "redirect_rejected",
}
ACTIONS = {"Scan", "Connect", "Place", "Cancel", "Stop"}


def instant(value):
    parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if parsed.utcoffset() != timedelta(0):
        raise ValueError("Expected an ISO-8601 UTC timestamp")
    return parsed


def has_run(state_dir):
    path = state_dir / "run.sqlite"
    if not path.exists():
        return False
    db = sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True, timeout=1)
    try:
        return db.execute("SELECT EXISTS(SELECT 1 FROM run WHERE id=1)").fetchone()[0] == 1
    finally:
        db.close()


def safe_last(trace):
    if not isinstance(trace, list) or not trace or not isinstance(trace[0], dict):
        return "none"
    action = trace[0].get("action")
    code = trace[0].get("detail")
    if not isinstance(action, str) or action not in ACTIONS:
        return "unknown"
    if not isinstance(code, str) or not (code in SAFE_CODES or re.fullmatch(r"http_[1-5][0-9][0-9]", code)):
        code = "other"
    return f"{action}/{code}"


def observe(report, state_dir, activate_before, now, started):
    """Return readiness and a line assembled exclusively from limited public fields."""
    try:
        with report.open("rb") as src:
            raw = src.read(256 * 1024 + 1)
        if len(raw) > 256 * 1024:
            return False, "status=Invalid check=report_size"
        data = json.loads(raw)
    except FileNotFoundError:
        if (activate_before is None or now >= activate_before) and not has_run(state_dir):
            return True, "status=Inactive check=activation_closed"
        return False, "status=Pending check=awaiting_report"
    if not isinstance(data, dict) or data.get("status") not in ("Running", "Cleanup", "Completed"):
        return False, "status=Invalid check=report_status"
    status = data["status"]
    start, end, updated = (instant(data[key]) for key in ("startsAt", "endsAt", "updatedAt"))
    wallets = data["walletIds"]
    if not isinstance(wallets, list) or len(wallets) > 3:
        return False, "status=Invalid check=wallet_list"
    wallet_count = len({UUID(w) for w in wallets})
    eligible, markets = data["eligibleNow"], data["markets"]
    if any(type(n) is not int or n < 0 for n in (eligible, markets)):
        return False, "status=Invalid check=market_counts"
    recent = data.get("recent")
    fields = (f"status={status} startsAt={start.isoformat()} endsAt={end.isoformat()} "
              f"wallets={wallet_count} eligibleNow={eligible} markets={markets} lastAction={safe_last(recent)}")
    if end - start != timedelta(days=30) or not start <= updated <= now + timedelta(seconds=5):
        return False, fields + " check=invalid_window"
    if wallet_count != 3:
        return False, fields + " check=awaiting_enrollment"
    if status == "Completed":
        completed = now >= end and updated >= end
        return completed, fields + (" check=complete" if completed else " check=early_completion")
    if status != "Running" or now >= end:
        return False, fields + " check=awaiting_cleanup"
    if now - updated > FRESH:
        return False, fields + " check=stale_report"
    if updated < started:
        return False, fields + " check=awaiting_new_heartbeat"
    if not isinstance(recent, list) or not any(
            isinstance(record, dict) and record.get("action") == "Scan" and record.get("status") == "Ok"
            and record.get("detail") == "catalog_read" and started <= instant(record["at"]) <= updated
            and now - instant(record["at"]) <= FRESH for record in recent):
        return False, fields + " check=awaiting_discovery"
    return True, fields + " check=ready"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", required=True, type=Path)
    parser.add_argument("--state-dir", required=True, type=Path)
    parser.add_argument("--activate-before", type=instant)
    parser.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    if not 0 <= args.timeout <= 600:
        parser.error("--timeout must be between 0 and 600 seconds")
    started = datetime.now(timezone.utc)
    deadline = time.monotonic() + args.timeout
    while True:
        try:
            ok, message = observe(args.report, args.state_dir, args.activate_before, datetime.now(timezone.utc), started)
        except (OSError, ValueError, TypeError, KeyError, AttributeError, sqlite3.Error):
            ok, message = False, "status=Invalid check=unreadable_report_or_state"
        remaining = deadline - time.monotonic()
        if ok or remaining <= 0:
            print(message, flush=True)
            return 0 if ok else 1
        time.sleep(min(3, remaining))


if __name__ == "__main__":
    sys.exit(main())
