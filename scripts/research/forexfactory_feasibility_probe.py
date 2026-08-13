#!/usr/bin/env python3
"""Reproducible probe for docs/research/forexfactory-scraper-feasibility.md.

Checks whether https://github.com/AtaCanYmc/ForexFactoryScrapper (and the
`forex-pytory` package it delegates scraping to) can actually deliver economic
calendar events, and measures the properties that matter before such a source
could be trusted anywhere near market creation or resolution.

The probe is read-only: it performs outbound HTTPS GETs against
forexfactory.com and nfs.faireconomy.media and prints findings. It is not part
of CI and is not imported by application code.

Usage:
    python3 -m venv .venv && .venv/bin/pip install forex-pytory==0.1.0
    .venv/bin/python scripts/research/forexfactory_feasibility_probe.py [YYYY-MM-DD]

Exit code is 0 when every probe ran, 1 when a probe could not be executed.
"""

from __future__ import annotations

import datetime as dt
import json
import sys
import time
import urllib.error
import urllib.request

FEED_URL = "https://nfs.faireconomy.media/ff_calendar_thisweek.json"
BROWSER_USER_AGENT = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
    "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36"
)


def section(title: str) -> None:
    print(f"\n=== {title} ===")


def _get(url: str, headers: dict[str, str]) -> str:
    try:
        with urllib.request.urlopen(
            urllib.request.Request(url, headers=headers), timeout=30
        ) as response:
            return f"HTTP {response.status} size={len(response.read())}"
    except urllib.error.HTTPError as error:
        body = error.read(90).decode("latin-1", "replace").replace("\n", " ")
        return f"HTTP {error.code}: {body}"


def probe_cloudflare_gate(day: dt.date) -> None:
    """The gate is client-fingerprint based, not a JS challenge that always fires."""
    section("1. Cloudflare gate")
    import cloudscraper
    import requests
    from forex_pytory.core.scraper import forex_factory_scraper as ff

    url = ff.get_url(day=day.day, month=day.month, year=day.year, timeline="day")
    print(f"urllib + browser UA -> {_get(url, {'User-Agent': BROWSER_USER_AGENT})}")
    print(f"urllib default UA   -> {_get(url, {})}")

    response = requests.get(url, headers={"User-Agent": BROWSER_USER_AGENT}, timeout=30)
    print(f"requests + browser UA -> HTTP {response.status_code} size={len(response.text)}")

    response = cloudscraper.create_scraper().get(url, timeout=30)
    print(f"cloudscraper        -> HTTP {response.status_code} size={len(response.text)}")
    print("a 403 body reading 'Just a moment...' is the Cloudflare interstitial")


def probe_day_parse(day: dt.date) -> None:
    """A single-day page parses completely; impact/actual/forecast are populated."""
    section(f"2. Day page parse ({day.isoformat()})")
    from forex_pytory.core.scraper import forex_factory_scraper as ff

    url = ff.get_url(day=day.day, month=day.month, year=day.year, timeline="day")
    records = ff.get_records(url)
    print(f"url={url}")
    print(f"records={len(records)}")
    for record in records[:5]:
        print("  " + json.dumps(record.model_dump(by_alias=True), ensure_ascii=False))


def probe_week_timeline(monday: dt.date) -> None:
    """timeline='week' stamps every row with the first day of the week."""
    section(f"3. Week timeline ({monday.isoformat()})")
    from forex_pytory.core.scraper import forex_factory_scraper as ff
    from forex_pytory.core.scraper.common import build_url

    url = build_url(
        "https://www.forexfactory.com/calendar",
        day=monday.day,
        month=monday.month,
        year=monday.year,
        timeline="week",
    )
    records = ff.get_records(url)
    distinct = sorted({r.time.split()[0] for r in records if r.time})
    print(f"url={url}")
    print(f"records={len(records)} distinct_dates={distinct}")
    print("expected: 5-7 distinct dates; a single date means the week mode is broken")


def probe_invalid_date() -> None:
    """A non-existent date is normalised by the site, not rejected."""
    section("4. Non-existent date (31 Feb)")
    from forex_pytory.core.scraper import forex_factory_scraper as ff

    url = ff.get_url(day=31, month=2, year=2026, timeline="day")
    records = ff.get_records(url)
    dates = sorted({r.time.split()[0] for r in records if r.time})
    print(f"url={url}")
    print(f"records={len(records)} dates_returned={dates}")
    print("expected: an error; observed: events for a different date")


def probe_timezone(days: list[dt.date]) -> None:
    """Scraped times are America/New_York wall clock with no tzinfo attached."""
    section("5. Timezone semantics vs the official feed")
    from forex_pytory.core.scraper import forex_factory_scraper as ff

    feed = _load_feed()

    scraped: dict[tuple[str | None, str | None], str | None] = {}
    for day in days:
        url = ff.get_url(day=day.day, month=day.month, year=day.year, timeline="day")
        for record in ff.get_records(url):
            scraped[(record.event, record.currency)] = record.time

    as_new_york = as_utc = mismatch = missing = 0
    for event in feed:
        key = (event["title"], event["country"])
        if key not in scraped:
            missing += 1
            continue
        observed = dt.datetime.strptime(scraped[key], "%d/%m/%Y %H:%M")
        aware = dt.datetime.fromisoformat(event["date"])
        if observed == aware.replace(tzinfo=None):
            as_new_york += 1
        elif observed == aware.astimezone(dt.timezone.utc).replace(tzinfo=None):
            as_utc += 1
        else:
            mismatch += 1

    print(f"feed_events={len(feed)}")
    print(
        f"matched_as_new_york_wall_clock={as_new_york} matched_as_utc={as_utc} "
        f"mismatch={mismatch} not_in_scrape={missing}"
    )
    print("feed timestamps carry an explicit offset; scraped timestamps carry none")


def probe_other_sources(day: dt.date) -> None:
    """The sibling sites reuse the ForexFactory parser and lose fields."""
    section(f"6. CryptoCraft / MetalsMine / EnergyExch ({day.isoformat()})")
    from forex_pytory.core.scraper import (
        crypto_craft_scraper,
        energy_exch_scraper,
        metals_mine_scraper,
    )

    for name, module in (
        ("cryptocraft", crypto_craft_scraper),
        ("metalsmine", metals_mine_scraper),
        ("energyexch", energy_exch_scraper),
    ):
        url = module.get_url(day=day.day, month=day.month, year=day.year, timeline="day")
        records = module.get_records(url)
        bad_currency = sum(1 for r in records if r.currency in (None, "n/a") or ":" in (r.currency or ""))
        print(f"{name}: records={len(records)} unusable_currency={bad_currency}")
        if records:
            print("  " + json.dumps(records[0].model_dump(by_alias=True), ensure_ascii=False))


def probe_request_cost(day: dt.date, count: int = 10) -> None:
    """Every call opens a fresh session; a date range costs one request per day."""
    section(f"7. Sequential request cost ({count} days from {day.isoformat()})")
    from forex_pytory.core.scraper import forex_factory_scraper as ff

    latencies = []
    failures = 0
    for offset in range(count):
        target = day + dt.timedelta(days=offset)
        url = ff.get_url(day=target.day, month=target.month, year=target.year, timeline="day")
        started = time.monotonic()
        try:
            ff.get_records(url)
            latencies.append(time.monotonic() - started)
        except Exception as error:  # noqa: BLE001
            failures += 1
            print(f"  {target} FAILED {type(error).__name__}: {str(error)[:120]}")
    if latencies:
        print(
            f"ok={len(latencies)} failed={failures} "
            f"avg={sum(latencies) / len(latencies) * 1000:.0f}ms "
            f"max={max(latencies) * 1000:.0f}ms"
        )


def _load_feed() -> list[dict]:
    request = urllib.request.Request(FEED_URL, headers={"User-Agent": BROWSER_USER_AGENT})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def probe_official_feed() -> None:
    """The vendor's own JSON feed avoids scraping but omits actual values."""
    section("8. Official faireconomy feed")
    feed = _load_feed()
    keys: set[str] = set()
    for event in feed:
        keys |= set(event.keys())
    print(f"events={len(feed)} keys={sorted(keys)}")
    print(f"has_actual={'actual' in keys} has_event_id={'id' in keys}")
    print(f"window={feed[0]['date']} .. {feed[-1]['date']}")
    for variant in ("ff_calendar_nextweek.json", "ff_calendar_thismonth.json"):
        result = _get(
            f"https://nfs.faireconomy.media/{variant}",
            {"User-Agent": BROWSER_USER_AGENT},
        )
        print(f"{variant} -> {result}")
    print("only the current week is published; 404 on the other windows")


def main() -> int:
    reference = (
        dt.date.fromisoformat(sys.argv[1])
        if len(sys.argv) > 1
        else dt.datetime.now(dt.timezone.utc).date()
    )
    monday = reference - dt.timedelta(days=reference.weekday())
    print(f"reference_date={reference.isoformat()} (UTC today by default)")

    probes = (
        lambda: probe_cloudflare_gate(reference),
        lambda: probe_day_parse(reference),
        lambda: probe_week_timeline(monday),
        lambda: probe_invalid_date(),
        lambda: probe_timezone([monday + dt.timedelta(days=i) for i in range(-1, 5)]),
        lambda: probe_other_sources(reference),
        lambda: probe_request_cost(monday),
        lambda: probe_official_feed(),
    )

    failed = 0
    for probe in probes:
        try:
            probe()
        except Exception as error:  # noqa: BLE001
            failed += 1
            print(f"PROBE FAILED: {type(error).__name__}: {error}")
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
