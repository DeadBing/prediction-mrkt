# Forex and CFD automated market contract

This document is the normative behavior contract for automated `PriceDirection` markets sourced from Twelve Data. It extends the lifecycle, settlement, and economic invariants in `docs/api-contract.md` and reuses the existing automation job path described in `docs/hourly-market-contract.md`.

## Instruments, periods, and identity

The allowlist is exact: `EUR-USD`, `GBP-USD`, `USD-JPY`, `AUD-USD`, `XAU-USD`, `XAG-USD`, `WTI-USD`, and `XBR-USD`. Provider identity is `twelvedata`; the UI label is `Twelve Data`. No aliases or additional instruments are accepted.

Markets use exact half-open UTC calendar windows:

| Token | Window |
| --- | --- |
| `1h` | UTC hour |
| `1d` | UTC day |
| `1mo` | UTC calendar month |
| `1y` | UTC calendar year |

At each boundary, only the current window may be created and only within `ForexAutomation:CreationGraceSeconds` (default 180 seconds). Future windows and late creation are forbidden. Identity is versioned as `automatic:live-v1:{period}:{symbol}:{start}` and includes the period so overlapping hour/day/month/year markets do not collide.

The first Twelve Data WebSocket tick in `[start, creation deadline)` is the immutable `StrikePrice`. For a failed or disconnected WebSocket subscription, the open of the first completed exact UTC one-minute REST candle may supply the same boundary price after `start + 1 minute`. Failed symbols are fetched in one batch and the result is reused across coincident hour/day/month/year windows. Active or pending WebSocket symbols are never redundantly polled. Automation still refuses to create after the deadline; a provider-confirmed empty or unavailable boundary means no market is created. Provider I/O happens before the economic transaction and the clock is rechecked before save and relational commit.

## Quotes and recovery

Only the backend connects to Twelve Data. The browser reads persisted data from:

```text
GET /api/markets/{marketId}/reference-history?interval=15m|1h|4h|1d|1mo&from={UTC}&to={UTC}
```

The query range is half-open `[from,to)`, capped at 400 days and 2,000 points, and returns only complete persisted candles. Responses are `no-store`. The endpoint is available only for a published Twelve Data market, so it cannot be used as an arbitrary symbol proxy.

WebSocket ticks are aggregated into exact UTC 15-minute candles. A Worker start, delayed subscription acknowledgement, disconnect, inbound-liveness timeout, silent minute, or missing-symbol window taints the affected bucket; it is recovered through REST and is never persisted as partial WebSocket evidence. REST requests explicitly set `timezone=UTC`; Twelve Data may omit `meta.timezone`, but when that field is present it must equal `UTC`, and every returned timestamp must still be an aligned UTC value inside the requested window. A live tick can define the strike only when that symbol's acknowledged subscription continuously covered the exact boundary; a late acknowledgement or a silent active symbol falls back to the first completed exact UTC one-minute REST candle. Complete contiguous 15-minute candles may be rolled up to `1h`, `4h`, `1d`, and `1mo`; a gap never produces a partial rollup. Duplicate delivery is idempotent. Historical closed-window recovery covers all eight symbols, rotates fairly so a closed session cannot starve later gaps, and pauses during every 15-minute boundary creation grace so boundary-price requests receive the limited REST credits first. Background recovery uses only reserved quota and yields while any Forex resolution awaits provider data.

Native provider daily/monthly timestamps are not used as UTC evidence. Daily, monthly, and yearly market results are aggregated from provider-available exact UTC 15-minute rows; there is no provider-native yearly candle dependency. Forex weekends, holidays, and commodity session breaks legitimately omit aligned rows. No missing interval is forward-filled: the final price is the close of the last available row inside `[start,end)`, and a window with no row remains retryable. Once the full timestamp/OHLC set is verified, the corresponding `1h`, `1d`, or `1mo` UTC rollup is stored from those session rows; yearly quote storage is not required.

## Trading, resolution, and settlement

Trading closes after exactly 70% of the actual window duration. Month and year cutoffs therefore use their real calendar lengths, including leap years. The market remains `Open` but read-only until observation ends; status alone never determines order acceptance.

At observation end the existing safe lifecycle applies:

```text
HourlyMarketJob: Trading -> AwaitingCandle -> Resolving -> Completed
Market:          Open -> Closing -> Closed -> Resolving -> Settling -> Settled
```

The physical `hourly_market_jobs` table and existing advisory-lock namespace remain unchanged for rolling-deploy compatibility. Its new `Period` column defaults to `1h` for old binaries and rows; `ReferenceCandle.Interval` has the same compatibility default.

Resolution requires a non-empty set of exact UTC 15-minute session rows, followed by a delayed full-window Twelve Data REST observation. Persisted and REST observations must have the same timestamp set and matching OHLC for every row; provider errors are not interpreted as closed sessions. Missing REST rows are added immutably and the resolution is retried, while extra, changed, or conflicting rows remain retryable. These are two delivery-path/stability observations from one provider, not independent market-data sources.

- `final price > StrikePrice` resolves to `YES`;
- `final price <= StrikePrice` resolves to `NO`, including equality.

Missing, incomplete, malformed, timed-out, revised, or disagreeing data stays retryable. It never selects a winner or becomes an automatic cancellation/void. After confirmation, the normal five-minute challenge window, dispute/incident gates, and idempotent fully backed settlement still apply.

## Configuration and secrets

Forex automation is disabled by default. Useful environment settings:

- `FOREX_AUTOMATION_ENABLED` -> `ForexAutomation__Enabled`;
- `FOREX_AUTOMATION_COMPLETE_SETS` -> `ForexAutomation__CompleteSets`;
- `TWELVE_DATA_API_KEY` -> `TwelveData__ApiKey`;
- `ForexAutomation__CandleGraceMinutes`, `ForexAutomation__RetryMinutes`, `ForexAutomation__CreationGraceSeconds`;
- `TwelveData__TimeoutSeconds`, `TwelveData__CreditsPerMinute`, `TwelveData__CreditsPerDay`.

REST capacity is shared across scopes and Worker processes. UTC-minute and UTC-day capacity is reserved together in one PostgreSQL transaction before each provider request, so a restart or rolling overlap cannot reset either cap. Multi-request ranges reserve per chunk and stop at the first provider failure or unavailable reservation; credits for unsent chunks are never consumed. A process-local minute precheck only reduces unnecessary database work. Market creation and resolution retain reserved minute/day capacity; incomplete and historical recovery use only the background allowance so recurring provider errors cannot starve a boundary strike or due resolution. Old usage rows are removed in bounded batches.

For local non-container Worker runs, store the key with .NET Secret Manager as `TwelveData:ApiKey`. Never commit it to `appsettings`, `.env`, URLs, logs, evidence, or exception messages. Startup requires a key only when Forex automation is enabled.

`ForexAutomation:Enabled` is also the rolling-deploy activation gate. Keep it `false` while the migration and new API/Worker binaries roll out, drain every previous API and Worker instance, and only then enable Forex automation. A previous API binary does not know the new `TwelveDataTimeSeries` resolution enum value, and a previous Worker does not understand Forex jobs; neither may overlap enabled Forex automation.

## Regression map

- calendar boundaries, actual 70% cutoffs, identities, and copy: `AutomatedMarketPeriodTests`;
- all 32 new-year windows, current-only/idempotent provisioning, frozen strike, equality: `ForexMarketAutomationTests`;
- strict symbols, WebSocket/REST parsing, quotas, redaction, sparse/empty sessions: `TwelveDataProtocolTests` and `TwelveDataDailyCreditLedgerTests`;
- tick aggregation, restart/disconnect tainting, fair recovery, rollups, duplicate delivery: Twelve Data quote-candle tests;
- session-aware persisted aggregate, timestamp/OHLC stability, boundary fallback, router compatibility: `TwelveDataReferencePriceProviderTests`;
- public backend-only chart contract: `ReferenceHistoryQueryServiceTests`, `PublicMarketContractTests`, and web `reference-history.test.ts`;
- schema upgrade defaults, durable quota storage, and fail-closed rollback: `ForexCfdMigrationTests` plus real PostgreSQL execution when `ConnectionStrings__Postgres` is supplied.
