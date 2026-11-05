import assert from "node:assert/strict";
import {
  referenceSnapshotPoints, watchHourlyReferences,
  type HourlyReferenceSeries, type HourlyReferenceTarget, type HourlyReferenceTransport,
} from "./hourly-reference-feed";
import type { ReferencePricePoint, ReferencePriceSnapshot } from "./reference-price";

const start = Date.parse("2026-11-05T12:00:00Z");
const iso = (at: number) => new Date(at).toISOString();
const flush = async () => { for (let i = 0; i < 8; i++) await Promise.resolve(); };
const target = (overrides: Partial<HourlyReferenceTarget> = {}): HourlyReferenceTarget => ({
  id: "crypto", provider: "binance", symbol: "BTC-USDT", realtime: false,
  opensAt: start, closesAt: start + 3_600_000, ...overrides,
});
const snapshot = (points: ReferencePricePoint[] = [], ticks: ReferencePricePoint[] = []): ReferencePriceSnapshot => ({
  symbol: "EUR-USD", range: "1h", endTime: null, intervalSeconds: 900, asOf: iso(start), points, ticks,
});

class FeedFixture {
  now = start;
  nextId = 0;
  timers = new Map<number, { at: number; run: () => void }>();
  requests: Array<{ target: HourlyReferenceTarget; signal: AbortSignal }> = [];
  streams: Array<{ targets: HourlyReferenceTarget[]; tick: (symbol: string, point: ReferencePricePoint) => void; reconnect: () => void; stopped: boolean }> = [];
  updates: Record<string, HourlyReferenceSeries>[] = [];
  load: HourlyReferenceTransport["history"] = async () => snapshot();
  transport: HourlyReferenceTransport = {
    now: () => this.now,
    schedule: (run, delay) => {
      const id = ++this.nextId;
      this.timers.set(id, { at: this.now + delay, run });
      return () => { this.timers.delete(id); };
    },
    history: (item, signal) => { this.requests.push({ target: item, signal }); return this.load(item, signal); },
    stream: (targets, tick, reconnect) => {
      const stream = { targets, tick, reconnect, stopped: false };
      this.streams.push(stream);
      return () => { stream.stopped = true; };
    },
  };
  get latest() { return this.updates.at(-1)!; }
  watch(items = [target()], liveMode = true) {
    return watchHourlyReferences(items, liveMode, this.transport, (series) => this.updates.push(series));
  }
  async advance(milliseconds: number) {
    const until = this.now + milliseconds;
    for (;;) {
      const next = [...this.timers.entries()].filter(([, timer]) => timer.at <= until).sort((a, b) => a[1].at - b[1].at || a[0] - b[0])[0];
      if (!next) break;
      this.now = next[1].at;
      this.timers.delete(next[0]);
      next[1].run();
      await flush();
    }
    this.now = until;
    await flush();
  }
}

async function main() {
  // Completed backend closes move to candle end; display ticks and Binance stamps keep their own times.
  const history = snapshot([{ at: iso(start), price: 101 }], [{ at: iso(start + 920_000), price: 102 }]);
  assert.deepEqual(referenceSnapshotPoints(history, true), [{ at: start + 900_000, price: 101 }, { at: start + 920_000, price: 102 }]);
  assert.equal(referenceSnapshotPoints(history, false)[0].at, start);

  // Before / at / after opening and closing: no catalogue rerender, no permanent idle IDs.
  {
    const f = new FeedFixture();
    f.now = start - 1;
    f.load = async () => snapshot([{ at: iso(start), price: 100 }]);
    const stop = f.watch([target({ closesAt: start + 10_000 })]);
    assert.equal(f.updates.length, 0, "effect setup cannot synchronously update React state");
    await f.advance(0);
    assert.equal(f.latest.crypto.state, "idle");
    assert.equal(f.requests.length, 0);
    await f.advance(1);
    assert.equal(f.requests.length, 1);
    assert.equal(f.latest.crypto.state, "live");
    await f.advance(1);
    assert.equal(f.latest.crypto.state, "live");
    await f.advance(9_998);
    assert.notEqual(f.latest.crypto.state, "idle");
    await f.advance(1);
    assert.equal(f.latest.crypto.state, "idle");
    assert.equal(f.streams[0].stopped, true);
    await f.advance(1);
    assert.equal(f.requests.length, 1);
    stop();
    assert.equal(f.timers.size, 0);
  }

  // A transient Binance failure retries with bounded backoff; the stream starts independently of HTTP.
  {
    const f = new FeedFixture();
    f.load = async () => {
      if (f.requests.length < 3) throw Error("temporary outage");
      return snapshot([{ at: iso(f.now), price: 102 }]);
    };
    const stop = f.watch([target(), target({ id: "same-symbol" })]);
    await f.advance(0);
    assert.equal(f.requests.length, 1, "one Binance request per symbol");
    assert.equal(f.streams.length, 1);
    assert.equal(f.latest.crypto.state, "unavailable");
    await f.advance(4_999);
    assert.equal(f.requests.length, 1);
    await f.advance(1);
    assert.equal(f.requests.length, 2);
    await f.advance(10_000);
    assert.equal(f.latest.crypto.last?.price, 102);
    assert.equal(f.latest["same-symbol"].last?.price, 102);
    await f.advance(60_000);
    assert.equal(f.requests.length, 3, "successful crypto history does not poll continuously");
    stop();
    assert.equal(f.timers.size, 0);
  }

  // Empty Forex history is an honest unavailable state and recovers from completed REST data without live ticks.
  {
    const f = new FeedFixture();
    const forex = target({ id: "forex", provider: "twelvedata", symbol: "EUR-USD", realtime: true });
    f.load = async () => f.now < start + 900_000 ? snapshot() : snapshot([{ at: iso(start), price: 101 }]);
    const stop = f.watch([forex]);
    await f.advance(0);
    assert.equal(f.latest.forex.state, "unavailable");
    await f.advance(899_999);
    assert.equal(f.latest.forex.last, null);
    await f.advance(1);
    assert.deepEqual(f.latest.forex.last, { at: start + 900_000, price: 101 });
    assert.equal(f.latest.forex.state, "live");
    const requests = f.requests.length;
    await f.advance(30_000);
    assert.equal(f.latest.forex.state, "stale");
    assert.equal(f.requests.length, requests + 1);
    // A failed refresh keeps the last real point visible.
    f.load = async () => { throw Error("unavailable"); };
    await f.advance(30_000);
    assert.equal(f.updates.at(-1)!.forex.last?.price, 101);
    stop();
  }

  // Fresh ticks suppress polling, stale ticks resume it, reconnect explicitly refreshes persisted history.
  {
    const f = new FeedFixture();
    const stop = f.watch([target({ provider: "twelvedata", symbol: "EUR-USD", realtime: true })]);
    await f.advance(0);
    await f.advance(29_000);
    f.streams[0].tick("EUR-USD", { at: iso(f.now), price: 103 });
    await f.advance(1_000);
    assert.equal(f.requests.length, 1);
    await f.advance(30_000);
    assert.equal(f.requests.length, 2);
    f.streams[0].reconnect();
    await flush();
    assert.equal(f.requests.length, 3);
    stop();
  }

  // A slow snapshot cannot overwrite new ticks, and reconnects never overlap requests.
  {
    const f = new FeedFixture();
    let complete!: (value: ReferencePriceSnapshot) => void;
    f.load = () => new Promise((resolve) => { complete = resolve; });
    const stop = f.watch();
    await f.advance(0);
    await f.advance(1_000);
    f.streams[0].tick("BTC-USDT", { at: iso(f.now), price: 104 });
    f.streams[0].tick("BTC-USDT", { at: iso(f.now), price: 105 });
    assert.equal(f.latest.crypto.last?.price, 105);
    f.streams[0].reconnect();
    f.streams[0].reconnect();
    assert.equal(f.requests.length, 1);
    complete(snapshot([{ at: iso(f.now), price: 99 }]));
    await flush();
    assert.equal(f.latest.crypto.last?.price, 105);
    assert.equal(f.requests.length, 2, "coalesces reconnects into one follow-up");
    const count = f.updates.length;
    stop();
    assert.equal(f.requests[1].signal.aborted, true);
    complete(snapshot([{ at: iso(f.now), price: 999 }]));
    f.streams[0].tick("BTC-USDT", { at: iso(f.now), price: 999 });
    await flush();
    await f.advance(60_000);
    assert.equal(f.updates.length, count, "late responses and ticks are ignored after cleanup");
    assert.equal(f.timers.size, 0);
  }

  // No Forex backend or hub calls in mock mode, and no resources survive remounts.
  {
    const f = new FeedFixture();
    const stop = f.watch([target({ provider: "twelvedata" })], false);
    await f.advance(0);
    assert.equal(f.requests.length, 0);
    assert.equal(f.streams[0].targets.length, 0);
    assert.equal(f.latest.crypto.state, "unavailable");
    stop();
    assert.equal(f.timers.size, 0);
    const stopAgain = f.watch();
    stopAgain();
    await f.advance(0);
    assert.equal(f.requests.length, 0);
  }
  console.log("hourly-reference-feed tests passed");
}

void main().catch((error) => { console.error(error); process.exitCode = 1; });
