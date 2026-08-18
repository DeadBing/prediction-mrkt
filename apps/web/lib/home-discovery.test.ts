import assert from "node:assert/strict";
import { listedVolumeInLastDay, selectHomeDiscoveryMarkets } from "./home-discovery";
import type { MarketSummary } from "./types";

function market(
  id: string,
  status: MarketSummary["status"],
  closesAt: string,
  volume = 10,
  opensAt = "2026-08-18T04:00:00.000Z",
): MarketSummary {
  return {
    id,
    slug: id,
    eventId: `event-${id}`,
    eyebrow: "Crypto",
    title: id,
    category: "crypto",
    kind: "price_direction",
    status,
    opensAt,
    closesAt,
    tradingClosesAt: null,
    acceptsOrders: status === "open",
    outcomes: [],
    volume,
    traders: 1,
    liquidity: 0,
    sparkline: [],
  };
}

const now = Date.parse("2026-08-18T05:30:00.000Z");

{
  const open = market("btc-live", "open", "2026-08-18T06:00:00.000Z", 1);
  const settled = market("btc-prev", "settled", "2026-08-18T05:00:00.000Z", 12);
  const old = market("btc-old", "settled", "2026-08-16T05:00:00.000Z", 99);
  const scheduled = market("btc-next", "scheduled", "2026-08-18T07:00:00.000Z", 0, "2026-08-18T06:00:00.000Z");
  const selected = selectHomeDiscoveryMarkets(
    [old, settled, scheduled, open],
    new Map([["btc-live", 0]]),
  );
  assert.deepEqual(selected.map((item) => item.id), ["btc-live", "btc-next"]);
}

assert.equal(
  listedVolumeInLastDay([
    market("a", "settled", "2026-08-18T05:00:00.000Z", 8, "2026-08-18T04:00:00.000Z"),
    market("b", "open", "2026-08-18T06:00:00.000Z", 3, "2026-08-18T05:00:00.000Z"),
    market("c", "settled", "2026-08-16T05:00:00.000Z", 40, "2026-08-16T04:00:00.000Z"),
    market("month", "open", "2026-09-01T00:00:00.000Z", 99, "2026-08-01T00:00:00.000Z"),
  ], now),
  11,
);

console.log("home-discovery tests passed");
