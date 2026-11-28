"""One bounded visit to a Premarex market, using the public market and book DTOs."""

from datetime import datetime


PAYOUT = 10_000
MIN_PRICE = 100
MAX_PRICE = 9_900
PILOT_MAX_NOTIONAL = 2 * PAYOUT
MINT_TEMPLATES = {
    "ManualBinary", "PriceDirection", "EconomicRelease", "NaturalEarthquake",
    "NaturalWeather", "FootballMatch",
}


def eligible(market: dict, now_datetime_utc: datetime) -> bool:
    if market.get("status") != "Open" or market.get("tradingEndedAt") is not None:
        return False
    try:
        def instant(value):
            parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
            if parsed.utcoffset() is None:
                raise ValueError("Missing time zone")
            return parsed

        opens = instant(market["opensAt"])
        closes = instant(market["closesAt"])
        cutoff = closes if market.get("tradingClosesAt") is None else instant(market["tradingClosesAt"])
        return opens <= now_datetime_utc < cutoff <= closes
    except (AttributeError, KeyError, TypeError, ValueError):
        return False


def price(value):
    return type(value) is int and MIN_PRICE <= value <= MAX_PRICE


def levels(book_outcome, side):
    return [level for level in book_outcome[side]
            if price(level.get("priceAtoms")) and type(level.get("quantity")) is int and level["quantity"] > 0]


def order(market, outcome_id, limit, quantity, time_in_force):
    body = {"marketId": market["id"], "outcomeId": outcome_id, "side": "Buy",
            "limitPriceAtoms": limit, "quantity": quantity, "timeInForce": time_in_force}
    fees = market.get("tradingFees") or {}
    if fees.get("profileId") and fees.get("revision") is not None:
        body.update(expectedFeeProfileId=fees["profileId"], expectedFeeProfileRevision=fees["revision"])
    return body


def pair_price(outcomes, depth, recent_trades, tick):
    first, second = (outcome["outcomeId"] for outcome in outcomes)
    # Every feasible pair sums to one payout. Stay inside both sides of the visible book.
    lower = [MIN_PRICE]
    upper = [MAX_PRICE]
    lower.extend(level["priceAtoms"] for level in levels(depth[first], "bids"))
    upper.extend(level["priceAtoms"] for level in levels(depth[first], "asks"))
    lower.extend(PAYOUT - level["priceAtoms"] for level in levels(depth[second], "asks"))
    upper.extend(PAYOUT - level["priceAtoms"] for level in levels(depth[second], "bids"))
    floor = ((max(lower) + tick - 1) // tick) * tick
    ceiling = (min(upper) // tick) * tick
    if floor > ceiling:
        return None

    # The book gives the newest fill first. In an empty book use the published probability.
    references = [
        trade["priceAtoms"] if trade["outcomeId"] == first else PAYOUT - trade["priceAtoms"]
        for trade in recent_trades if trade.get("outcomeId") in (first, second) and price(trade.get("priceAtoms"))
    ]
    for field in ("lastPriceAtoms", "initialProbabilityBps"):
        for index, outcome in enumerate(outcomes):
            value = outcome.get(field)
            if price(value):
                references.append(value if index == 0 else PAYOUT - value)
    if not references:
        return None
    target = references[0]
    rounded = ((target + tick // 2) // tick) * tick
    return max(floor, min(rounded, ceiling))


def plan(market: dict, book: dict) -> list[tuple[int, dict]]:
    """Plan a maker/taker pair, or a direct IOC at a native ask. The caller checks eligibility."""
    if not market.get("id") or market["id"] != book.get("marketId"):
        return []
    minimum, maximum, tick = (market.get(key) for key in ("minimumOrderAtoms", "maximumOrderAtoms", "priceTickAtoms"))
    if any(type(value) is not int for value in (minimum, maximum, tick)):
        return []
    cap = min(PILOT_MAX_NOTIONAL, maximum)
    if minimum < 0 or cap <= 0 or minimum > cap or not 1 <= tick <= 1000 or PAYOUT % tick:
        return []

    outcomes = market.get("outcomes") or []
    rows = book.get("outcomes") or []
    depth = {row.get("id"): row for row in rows}
    ids = [outcome.get("outcomeId") for outcome in outcomes]
    if (not 2 <= len(ids) <= 10 or not all(ids) or len(set(ids)) != len(ids)
            or len(rows) != len(ids) or set(depth) != set(ids)):
        return []
    if any(not isinstance(row.get(side), list) for row in rows for side in ("bids", "asks")):
        return []
    if len(ids) == 2 and market.get("template") in MINT_TEMPLATES:
        limit = pair_price(outcomes, depth, book.get("recentTrades", []), tick)
        if limit is not None:
            other = PAYOUT - limit
            cheapest = min(limit, other)
            quantity = max(1, (minimum + cheapest - 1) // cheapest)
            if max(limit, other) * quantity <= cap:
                return [(0, order(market, ids[0], limit, quantity, "GoodTillCancelled")),
                        (1, order(market, ids[1], other, quantity, "ImmediateOrCancel"))]

    # Multi-outcome basket minting is unavailable. Only take quantity actually offered.
    for outcome_id in ids:
        asks = levels(depth[outcome_id], "asks")
        if not asks:
            continue
        best = min(asks, key=lambda level: level["priceAtoms"])
        limit = ((best["priceAtoms"] + tick - 1) // tick) * tick
        quantity = max(1, (minimum + limit - 1) // limit)
        if price(limit) and quantity <= best["quantity"] and limit * quantity <= cap:
            return [(2, order(market, outcome_id, limit, quantity, "ImmediateOrCancel"))]
    return []
