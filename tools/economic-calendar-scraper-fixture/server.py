#!/usr/bin/env python3
"""Local adapter that speaks the ForexFactoryScrapper HTTP contract.

The Worker reads only GET /api/health and GET /api/forex/daily?day&month&year.
This process never contacts Forex Factory. It exists so local compose and CI can
exercise ForexFactoryCalendarProvider without a live feed or a data licence.

Time values are America/New_York wall clocks in dd/MM/yyyy HH:mm, matching the
scraper. High-impact USD/EUR rows with numeric forecast and previous are emitted
on Monday, Wednesday and Friday so a weekly horizon creates tradeable groups.
"""

from __future__ import annotations

import json
import os
import sys
from datetime import date
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse


def build_day(year: int, month: int, day: int) -> dict[str, object]:
    calendar_date = date(year, month, day)
    results: list[dict[str, str]] = []

    def add(
        suffix: str,
        hour: int,
        minute: int,
        currency: str,
        event: str,
        impact: str,
        forecast: str,
        previous: str,
        actual: str = "n/a",
    ) -> None:
        results.append(
            {
                "ID": f"{calendar_date:%Y%m%d}{suffix}",
                "Time": f"{day:02d}/{month:02d}/{year} {hour:02d}:{minute:02d}",
                "Currency": currency,
                "Event": event,
                "Forecast": forecast,
                "Actual": actual,
                "Previous": previous,
                "Impact": impact,
            }
        )

    # A low-impact readable row keeps an otherwise empty day from looking like a
    # broken scraper that answered HTTP 200 with results: [].
    add("04", 10, 30, "USD", "Natural Gas Storage", "low", "31B", "33B")
    if calendar_date.weekday() in (0, 2, 4):
        add("01", 8, 30, "USD", "CPI y/y", "high", "2.6%", "2.4%")
        add("02", 5, 0, "EUR", "Unemployment Rate", "high", "6.2%", "6.2%")
        add("03", 8, 30, "USD", "Trade Balance", "high", "n/a", "-1B")

    return {"limit": None, "offset": 0, "total": len(results), "results": results}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.0"

    def setup(self):
        super().setup()
        self.connection.settimeout(5)

    def log_message(self, format: str, *args: object) -> None:
        sys.stderr.write("%s - %s\n" % (self.address_string(), format % args))

    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        parsed = urlparse(self.path)
        if parsed.path == "/api/health":
            self._send_json(200, {"status": "ok"})
            return
        if parsed.path == "/api/forex/daily":
            query = parse_qs(parsed.query)
            try:
                day = int(query["day"][0])
                month = int(query["month"][0])
                year = int(query["year"][0])
                calendar_date = date(year, month, day)
            except (KeyError, IndexError, ValueError):
                self._send_json(400, {"error": "day, month and year are required."})
                return
            self._send_json(200, build_day(calendar_date.year, calendar_date.month, calendar_date.day))
            return
        self._send_json(404, {"error": "not found"})

    def _send_json(self, status: int, payload: object) -> None:
        body = json.dumps(payload, ensure_ascii=True).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


def main() -> None:
    bind = os.environ.get("BIND", "127.0.0.1")
    port = int(os.environ.get("PORT", "5000"))
    server = ThreadingHTTPServer((bind, port), Handler)
    actual_port = server.server_address[1]
    print(f"ECONOMIC_CALENDAR_FIXTURE_URL=http://127.0.0.1:{actual_port}", flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
