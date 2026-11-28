import unittest
from datetime import datetime, timedelta, timezone

from pilot_strategy import MINT_TEMPLATES, eligible, plan


def fixture(probabilities=(5400, 4600), template="ManualBinary"):
    outcomes = [{"outcomeId": f"outcome-{i}", "initialProbabilityBps": p}
                for i, p in enumerate(probabilities)]
    market = {"id": "market", "template": template, "outcomes": outcomes,
              "minimumOrderAtoms": 100, "maximumOrderAtoms": 250_000, "priceTickAtoms": 1}
    book = {"marketId": "market", "recentTrades": [],
            "outcomes": [{"id": o["outcomeId"], "bids": [], "asks": []} for o in outcomes]}
    return market, book


class EligibilityTests(unittest.TestCase):
    opens = datetime(2026, 11, 28, 12, tzinfo=timezone.utc)
    closes = opens + timedelta(hours=1)
    cutoff = opens + timedelta(minutes=42)
    epsilon = timedelta(microseconds=1)
    market = {"status": "Open", "opensAt": opens.isoformat(), "closesAt": closes.isoformat(),
              "tradingClosesAt": cutoff.isoformat(), "tradingEndedAt": None}

    def test_boundaries(self):
        for when, expected in ((self.opens - self.epsilon, False), (self.opens, True),
                               (self.cutoff - self.epsilon, True), (self.cutoff, False),
                               (self.cutoff + self.epsilon, False)):
            with self.subTest(when=when):
                self.assertEqual(eligible(self.market, when), expected)

    def test_no_early_cutoff_uses_observation_end(self):
        market = dict(self.market, tradingClosesAt=None)
        self.assertTrue(eligible(market, self.closes - self.epsilon))
        self.assertFalse(eligible(market, self.closes))

    def test_suspension_ended_trading_and_malformed_time(self):
        for fields in ({"status": "Suspended"}, {"tradingEndedAt": self.opens.isoformat()},
                       {"opensAt": "2026-11-28T12:00:00"}, {"closesAt": None},
                       {"tradingClosesAt": "broken"}, {"tradingClosesAt": "2026-11-29T15:00:00Z"}):
            with self.subTest(fields=fields):
                self.assertFalse(eligible(dict(self.market, **fields), self.opens))


class StrategyTests(unittest.TestCase):
    def test_all_mint_templates_quote_complements_from_real_indicative(self):
        for template in MINT_TEMPLATES:
            with self.subTest(template=template):
                market, book = fixture(template=template)
                maker, taker = plan(market, book)
                self.assertEqual([maker[0], taker[0]], [0, 1])
                self.assertEqual(maker[1], {"marketId": "market", "outcomeId": "outcome-0", "side": "Buy",
                                           "limitPriceAtoms": 5400, "quantity": 1, "timeInForce": "GoodTillCancelled"})
                self.assertEqual(taker[1], {"marketId": "market", "outcomeId": "outcome-1", "side": "Buy",
                                           "limitPriceAtoms": 4600, "quantity": 1, "timeInForce": "ImmediateOrCancel"})

    def test_latest_trade_from_opposite_outcome_is_tick_rounded_and_book_bounded(self):
        market, book = fixture()
        market["priceTickAtoms"] = 100
        book["recentTrades"].append({"outcomeId": "outcome-1", "priceAtoms": 2701})
        book["outcomes"][0]["asks"].append({"priceAtoms": 7050, "quantity": 3})
        self.assertEqual([order["limitPriceAtoms"] for _, order in plan(market, book)], [7000, 3000])

    def test_minimum_quantity_covers_both_orders_within_both_caps(self):
        market, book = fixture()
        market["minimumOrderAtoms"] = 7000
        orders = plan(market, book)
        self.assertEqual([order["quantity"] for _, order in orders], [2, 2])
        for _, order in orders:
            self.assertLessEqual(order["limitPriceAtoms"] * order["quantity"], 20_000)
        market["maximumOrderAtoms"] = 9400
        self.assertEqual(plan(market, book), [])
        market["minimumOrderAtoms"] = 20_001
        market["maximumOrderAtoms"] = 250_000
        self.assertEqual(plan(market, book), [])

    def test_unseedable_market_only_takes_displayed_native_liquidity(self):
        for probabilities in ((3000, 3000, 4000), (5000, 5000)):
            with self.subTest(probabilities=probabilities):
                market, book = fixture(probabilities, "MutuallyExclusive")
                market["minimumOrderAtoms"] = 4000
                book["outcomes"][0]["bids"].append({"priceAtoms": 3500, "quantity": 10})
                self.assertEqual(plan(market, book), [])
                offers = book["outcomes"][1]["asks"]
                offers.append({"priceAtoms": 3200, "quantity": 1})
                self.assertEqual(plan(market, book), [])
                offers[0]["quantity"] = 2
                self.assertEqual(plan(market, book), [(2, {
                    "marketId": "market", "outcomeId": "outcome-1", "side": "Buy", "quantity": 2,
                    "timeInForce": "ImmediateOrCancel", "limitPriceAtoms": 3200})])

    def test_unknown_reference_incomplete_book_and_invalid_limits_skip(self):
        market, book = fixture((None, None))
        self.assertEqual(plan(market, book), [])
        market, book = fixture()
        self.assertEqual(plan(market, dict(book, marketId="other")), [])
        self.assertEqual(plan(market, dict(book, outcomes=[])), [])
        self.assertEqual(plan(market, dict(book, outcomes=[book["outcomes"][0]] * 2)), [])
        for fields in ({"priceTickAtoms": 0}, {"priceTickAtoms": 3}, {"minimumOrderAtoms": None}):
            self.assertEqual(plan(dict(market, **fields), book), [])

    def test_expected_fee_profile_fields_are_supplied_together(self):
        market, book = fixture()
        market["tradingFees"] = {"profileId": None, "revision": 0}
        self.assertNotIn("expectedFeeProfileRevision", plan(market, book)[0][1])
        market["tradingFees"] = {"profileId": "profile", "revision": 3}
        for _, body in plan(market, book):
            self.assertEqual((body["expectedFeeProfileId"], body["expectedFeeProfileRevision"]), ("profile", 3))


if __name__ == "__main__":
    unittest.main()
