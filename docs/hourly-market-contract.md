# Hourly price-direction market contract

Optional MM pricing is separate from publication and resolution: [ADR 0005](adr/0005-automatic-market-maker-valuations.md) uses fresh independent final price observations, contiguous return history, this occurrence's fixed strike and observation end. Initial 50/50 weights are not MM evidence. Missing data/expired estimates stop quotes; cutoff and resolution rules below remain authoritative.

This document is the normative behavior contract for automated `PriceDirection` markets on `BTC-USDT` and `ETH-USDT`. Implementation detail belongs in code; changes to the behavior below require matching tests and documentation updates.

## Timeline and boundaries

All automation windows are exact UTC intervals. For a window beginning at `T0`:

| Time | Required behavior |
| --- | --- |
| Before `T0` | No live-v2 market for this future window is created. |
| `[T0, T0 + CreationGrace)` | Provision only the current window. Default grace is 180 seconds. Capture the exact period-start price and create the market as `Open`. |
| `[T0, T0 + 70%)` | Observation starts at `T0`. Once provisioning succeeds, the market accepts orders until `T0 + 42m` for a one-hour window. It does not exist before that successful creation. |
| At `TradingClosesAt` | `Market.AcceptsOrdersAt` rejects new orders immediately. The first maintenance pass at or after the boundary records `TradingEndedAt` and expires active remainders; lifecycle status remains `Open` for observation. |
| `(TradingClosesAt, T1)` | Observation continues. The market remains discoverable but read-only. `T1 = T0 + 1h`. |
| At `T1` | The market becomes eligible to close. The first maintenance pass at or after the boundary transitions through `Closing`, expires/rechecks any remaining orders, then makes it `Closed`. `ExpectedResolutionAt = T1`. |
| `T1 + CandleGrace` | Automatic exact-candle resolution may first run. Default candle grace is 3 minutes. Provider failure remains retryable. |
| After confirmation | Settlement additionally waits the active five-minute challenge window and all dispute/incident gates. |

Boundary semantics are half-open:

- creation is allowed at `T0` and forbidden exactly at the creation deadline;
- order acceptance is allowed before `TradingClosesAt` and forbidden exactly at it;
- order commands recheck that boundary with a fresh clock reading after all account/position locks, before reservation or matching; a command that waited past the cutoff is rejected without economic or outbox changes;
- resolution guards allow work at `ExpectedResolutionAt`, never before it;
- automatic resolution is deliberately later than the general resolution boundary because it waits for the final candle plus `CandleGrace`.

`MarketStatus.Open` does not mean that orders are accepted. Backend commands must use `Market.AcceptsOrdersAt`; frontend presentation must use the shared time-aware tradeability helper rather than status alone.

## Provisioning and strike

- The worker has an hourly-aligned provisioning loop independent from lifecycle/resolution maintenance. A slow maintenance backlog must not make provisioning miss the beginning of a new hour.
- Provisioning retries only inside the bounded creation grace. If the grace is missed, the system does not create a late market with a late strike.
- `StrikePrice` is the `Open` of the exact in-progress Binance Spot `1h` kline whose window is `[ObservationStart, ObservationEnd)`.
- Two configured Binance hosts must agree on provider identity, product, exact window, and `Open`. Because the candle is still forming, `High`, `Low`, `Close`, and `Volume` may differ during period-start capture.
- Provider/network I/O happens before the creation transaction. The clock is checked again after I/O, before save, and before relational commit. Crossing the deadline causes no persisted market/job/event.
- The frozen strike is stored in `Market.StrikePrice`, included in authored title/rules, and never changed after market creation.
- The title shape is: `Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?`
- `Mock` data is valid only when the configured provider and the market source are explicitly `mock`.

The source-of-truth implementation is in:

- `src/backend/PredictionMarket.Application/Automation/HourlyAutomation.cs`;
- `src/backend/PredictionMarket.Infrastructure/Automation/ReferencePriceProviders.cs`;
- `src/backend/PredictionMarket.Infrastructure/Automation/EfHourlyMarketAutomationService.cs`;
- `src/backend/PredictionMarket.Worker/Worker.cs`.

## Winner and evidence

Resolution requests the final exact kline for the same window from both Binance hosts. Unlike period-start capture, the two final observations must match the complete OHLCV identity and values.

- `Final Close > StrikePrice` resolves to `UP` (`Да`).
- `Final Close <= StrikePrice` resolves to `NOT_UP` (`Нет`), including exact equality.
- Configured provider, `Market.SourceProvider`, and returned candle provider must match.
- Missing, malformed, mismatched, timed-out, or disagreeing evidence stays on retry indefinitely. It never becomes an automatic void and never selects a result from one confirmation.
- The accepted evidence is persisted as immutable resolution/reference data. A legacy market with no stored strike uses the exact candle `Open` only as its compatibility fallback.
- The public UI labels `StrikePrice` as the frozen period-start strike and the resolution evidence `Open` as the source candle Open. They can differ by a Binance 1¢ rounding of the forming-hour Open versus the final kline Open. Resolution still compares Close to the stored `StrikePrice`, never by rewriting that strike.

Browser charts for BTC/USDT and ETH/USDT request public display candles from `https://data-api.binance.vision/api/v3/klines` and stream live prices from `wss://data-stream.binance.vision`. The gateway's `connect-src` permits the REST origin and secure WebSockets. Settlement uses the worker's two independent confirmations.

## Normal state flow

The ordinary live-v2 path is:

```text
HourlyMarketJob: Trading -> AwaitingCandle -> Resolving -> Completed
Market:          Open -> Closing -> Closed -> Resolving -> Settling -> Settled
```

At the 70% cutoff, only order acceptance ends; neither state line advances to resolution. Admin close, resolution preview/confirmation, automatic resolution, and settlement must respect `ExpectedResolutionAt` independently of lifecycle status.

Manual resolution and corrections require a second administrator. Settlement also requires the active confirmed payout vector, elapsed challenge window, no blocking dispute or incident, and an in-transaction recheck. These rules are detailed in `docs/api-contract.md`.

Automatic confirmation timestamps are captured after provider I/O and database waits, immediately before creating the resolution and its evidence/outbox rows. The start of a maintenance pass is only the due-job selection time: slow I/O or a backlog must not consume the five-minute challenge window. An idempotent retry preserves the original confirmed resolution and its timestamp.

## Identity, restart, and rolling deploy

New live-window identity is versioned:

```text
AutomationKey = hourly:live-v2:{SYMBOL}:{yyyyMMddTHHmmssZ}
MarketSlug    = {symbol}-{yyyyMMdd-HHmm}-live-v2
EventSlug     = crypto-hourly-{symbol}-{yyyyMMdd-HHmm}
SeriesKey     = crypto-hourly:{SYMBOL}
```

Each window owns its own `PredictionEvent` with `Grouping = None`, so an event always means one question and its market is surfaced directly. The retained daily container `crypto-hourly-{yyyyMMdd}` is no longer created; existing rows keep it and keep reading as individual markets.

Provisioning is idempotent through database checks, unique job/market relationships, transactions, and advisory locks. Each database mutation takes its cycle’s v2 transaction advisory lock and the shared v1 compatibility lock. External reads run with the pooled connection released. A legacy worker that acquires the exclusive v1 lock during a provider read excludes the later write. The next cycle rechecks job identity, market state, and time under lock. Disabling either family stops that family’s new openings and resolutions. Existing order expiration, staged closing and terminal job bookkeeping still run. If either worker loop dies unexpectedly, supervision stops the sibling and surfaces the failure instead of leaving a silent half-worker.

## Legacy cutover

Legacy rows are economic/audit history and must not be deleted merely to free an identity.

- A prior row using the old identity but already having the complete live-window shape is adopted and not duplicated.
- An already open legacy forward contract is preserved under its authored timing. A distinct live-v2 market may be created for the observation window; the legacy contract's original order-acceptance boundary is not extended.
- Retirement is allowed only for a future `Draft`/`Scheduled` row matching the exact known legacy shape.
- Retirement is refused when there are active orders, fills, participant inventory, resolution/reference artifacts, disputes/incidents, an unsafe inventory unwind, an unknown mixed shape, or platform safe-stop.
- Safe retirement atomically unwinds only system inventory, marks the market `Cancelled`, marks the job `Completed`, and retains both rows for audit.
- The provider/symbol/window reference-candle index is non-unique so preserved legacy and live-v2 markets may independently store evidence for the same window. `JobId` and `MarketId` relationships remain unique.

Cutover mutations follow the safety and locking protocol in `AGENTS.md`; rollout code must be compatible with the previous worker binary.

## Regression map

At minimum, preserve these suites when changing this contract:

- planner, 70%, boundaries, equality, copy, and identities: `HourlyAutomationTests`;
- domain strike/provider/job invariants: `HourlyAutomationEntityTests`;
- current-only creation, deadline crossing, idempotency, safe-stop, and legacy cutover: `HourlyMarketAutomationProvisioningTests`;
- betting cutoff, order expiry, and observation close: `HourlyMarketAutomationLifecycleTests`;
- frozen strike and equality decision: `HourlyMarketAutomationResolutionTests`;
- exact Binance parsing, period-start matching, final dual-host matching, and provider-level retryable failures: `BinanceKlineParserTests`;
- resolution/admin/settlement boundaries: `AdminAccountabilityContractTests`, `AdminReadContractTests`, and `SettlementChallengeWindowTests`;
- database constraints and reusable reference evidence: `ReferenceCandleConfigurationTests`;
- generic PostgreSQL trading races and migration-chain application: `PostgresTradingRaceTests` with `ConnectionStrings__Postgres` set.

New time behavior requires tests immediately before, exactly at, and immediately after the boundary. Slow provider I/O, retries, restart/idempotency, existing rows, and rolling-deploy overlap must be considered explicitly.

The PostgreSQL race suite also starts a legacy v1 writer during a blocked strike read and checks that the new worker releases its connection, defers persistence, and creates the market after the legacy transaction ends.
