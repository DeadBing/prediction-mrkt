import assert from "node:assert/strict";
import {
  backendReferencePriceHistoryUrl,
  fetchBackendReferencePriceHistory,
  shouldPollBackendReferenceHistory,
} from "./reference-price";

const marketId = "2f0498f3-a7af-465e-9d4c-a11fe6de64f0";
const to = Date.UTC(2026, 7, 13, 12);
const firstAt = Date.UTC(2026, 7, 13, 11, 30);

assert.equal(
  backendReferencePriceHistoryUrl(marketId, "1h", to),
  `/api/markets/${marketId}/reference-history?interval=15m&from=2026-08-13T11%3A00%3A00.000Z&to=2026-08-13T12%3A00%3A00.000Z`,
);
assert.match(
  backendReferencePriceHistoryUrl(marketId, "15m", to + 7 * 60_000),
  /from=2026-08-13T11%3A45%3A00.000Z&to=2026-08-13T12%3A07%3A00.000Z$/,
);
assert.equal(shouldPollBackendReferenceHistory(to, null), true);
assert.equal(shouldPollBackendReferenceHistory(to, "2026-08-13T11:45:00.000Z"), true);
assert.equal(shouldPollBackendReferenceHistory(to, "2026-08-13T12:00:00.000Z"), false);
assert.equal(shouldPollBackendReferenceHistory(to, "2026-08-13T12:15:00.000Z"), false);

let payload: unknown = {
  marketId,
  provider: "twelvedata",
  symbol: "EUR-USD",
  interval: "15m",
  asOf: "2026-08-13T12:00:00+00:00",
  points: [
    { at: "2026-08-13T11:30:00+00:00", open: 1.165, high: 1.168, low: 1.164, close: 1.167, volume: null },
    { at: new Date(firstAt + 15 * 60_000).toISOString(), open: 1.167, high: 1.17, low: 1.166, close: 1.169, volume: 12 },
  ],
};
const nativeFetch = globalThis.fetch;
let requestedUrl = "";
globalThis.fetch = (async (input) => {
  requestedUrl = String(input);
  return new Response(JSON.stringify(payload), { status: 200 });
}) as typeof fetch;

async function main() {
  try {
    const snapshot = await fetchBackendReferencePriceHistory("2F0498F3-A7AF-465E-9D4C-A11FE6DE64F0", "EUR-USD", "1h", new AbortController().signal, to);
    assert.match(requestedUrl, /^\/api\/markets\/2F0498F3-A7AF-465E-9D4C-A11FE6DE64F0\/reference-history\?/);
    assert.equal(snapshot.endTime, to);
    assert.equal(snapshot.intervalSeconds, 900);
    assert.equal(snapshot.asOf, "2026-08-13T12:00:00.000Z");
    assert.deepEqual(snapshot.points, [
      { at: new Date(firstAt).toISOString(), price: 1.167, open: 1.165, high: 1.168, low: 1.164, close: 1.167 },
      { at: new Date(firstAt + 15 * 60_000).toISOString(), price: 1.169, open: 1.167, high: 1.17, low: 1.166, close: 1.169 },
    ]);
    assert.deepEqual(snapshot.ticks, []);

    payload = {
      ...(payload as Record<string, unknown>),
      ticks: [
        { at: "2026-08-13T11:31:04.000Z", price: 1.1672 },
        { at: "2026-08-13T11:31:05.000Z", price: 1.1673 },
      ],
    };
    const withTicks = await fetchBackendReferencePriceHistory("2F0498F3-A7AF-465E-9D4C-A11FE6DE64F0", "EUR-USD", "1h", new AbortController().signal, to);
    assert.deepEqual(withTicks.ticks, [
      { at: "2026-08-13T11:31:04.000Z", price: 1.1672 },
      { at: "2026-08-13T11:31:05.000Z", price: 1.1673 },
    ]);

    payload = {
      ...(payload as Record<string, unknown>),
      ticks: [{ at: "2026-08-13T11:31:04.000Z", price: 1.1672, open: 1.1672, high: 1.1672, low: 1.1672, close: 1.1672 }],
    };
    await assert.rejects(
      fetchBackendReferencePriceHistory(marketId, "EUR-USD", "1h", new AbortController().signal, to),
      /must not carry OHLC/,
    );

    payload = { ...(payload as Record<string, unknown>), provider: "binance", ticks: [] };
    await assert.rejects(
      fetchBackendReferencePriceHistory(marketId, "EUR-USD", "1h", new AbortController().signal, to),
      /different provider/,
    );

    payload = { ...(payload as Record<string, unknown>), provider: "twelvedata", asOf: "2026-08-13T13:00:00+01:00" };
    await assert.rejects(
      fetchBackendReferencePriceHistory(marketId, "EUR-USD", "1h", new AbortController().signal, to),
      /Invalid backend reference time/,
    );

    payload = {
      ...(payload as Record<string, unknown>),
      asOf: "2026-08-13T12:00:00+00:00",
      points: [{ at: "2026-08-13T12:00:00.000Z", open: 1, high: 1, low: 1, close: 1, volume: null }],
    };
    await assert.rejects(
      fetchBackendReferencePriceHistory(marketId, "EUR-USD", "1h", new AbortController().signal, to),
      /out-of-range or unordered/,
    );
  } finally {
    globalThis.fetch = nativeFetch;
  }
}

void main().then(
  () => console.log("reference history tests passed"),
  (error: unknown) => {
    console.error(error);
    process.exitCode = 1;
  },
);
