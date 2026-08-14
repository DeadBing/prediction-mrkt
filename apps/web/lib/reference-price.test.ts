import assert from "node:assert/strict";
import { fetchReferencePriceHistory, parseReferencePriceStreamEvent, referencePriceHistoryUrl, referencePriceStreamUrl } from "./reference-price";

const openTime = Date.UTC(2026, 7, 11, 10, 15, 30);
const event = {
  e: "kline",
  E: openTime + 500,
  s: "BTCUSDT",
  k: {
    t: openTime,
    T: openTime + 999,
    s: "BTCUSDT",
    i: "1s",
    o: "119999.10",
    h: "120001.00",
    l: "119998.50",
    c: "120000.25",
  },
};

assert.equal(
  referencePriceHistoryUrl("BTC-USDT", "15m"),
  "https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1s&limit=900",
);
assert.equal(
  referencePriceHistoryUrl("ETH-USDT", "1h", openTime),
  `https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=1m&limit=61&endTime=${openTime}`,
);
assert.equal(
  referencePriceStreamUrl("ETH-USDT"),
  "wss://data-stream.binance.vision:443/ws/ethusdt@kline_1s",
);
assert.deepEqual(parseReferencePriceStreamEvent(JSON.stringify(event), "BTC-USDT"), {
  at: new Date(openTime).toISOString(),
  price: 120000.25,
});
assert.throws(
  () => parseReferencePriceStreamEvent({ ...event, s: "ETHUSDT" }, "BTC-USDT"),
  /не соответствует выбранному рынку/,
);

const candle = (at: number, close: string) => [at, "120000.00", "120010.00", "119990.00", close, "1.0", at + 999];
let historyPayload: unknown = [candle(openTime, "120001.00"), candle(openTime + 1_000, "120002.00")];
const nativeFetch = globalThis.fetch;
globalThis.fetch = (async () => new Response(JSON.stringify(historyPayload), { status: 200 })) as typeof fetch;

async function main() {
  try {
    const snapshot = await fetchReferencePriceHistory("BTC-USDT", "15m", new AbortController().signal);
    assert.equal(snapshot.asOf, new Date(openTime + 1_000).toISOString());
    assert.deepEqual(snapshot.points, [
      { at: new Date(openTime).toISOString(), price: 120001 },
      { at: new Date(openTime + 1_000).toISOString(), price: 120002 },
    ]);
    assert.deepEqual(snapshot.ticks, []);

    historyPayload = [candle(openTime, "120001.00"), candle(openTime + 2_000, "120002.00")];
    await assert.rejects(
      fetchReferencePriceHistory("BTC-USDT", "15m", new AbortController().signal),
      /не образуют непрерывный временной ряд/,
    );
  } finally {
    globalThis.fetch = nativeFetch;
  }
}

void main().then(
  () => console.log("reference-price tests passed"),
  (error: unknown) => {
    console.error(error);
    process.exitCode = 1;
  },
);
