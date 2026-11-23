# Backend runtime notes

Automatic MM valuations are specified in [ADR 0005](../../docs/adr/0005-automatic-market-maker-valuations.md). The SUPER_ADMIN preview endpoint saves independent model evidence without funding or enabling quotes. Optional `automaticModel`/`valuationId` capital fields approve renewal for that exact market; manual proposals keep their original expiry. Provider I/O precedes locks, evidence is append-only, and unknown/stale/extreme inputs use the existing stop path. Keep central MM OFF while applying `20261021202516_AutomaticMarketMakerValuations` and replacing every API/Worker binary. Baseline formula tests do not establish predictive calibration.

Compose gives `TWELVE_DATA_API_KEY` and `ODDS_API_KEY` only to `api` and `worker`. The API uses them for model previews that fetch football odds or missing Forex candles. The Worker uses them for automation and valuations. Both processes share the durable provider credit budgets. An unconfigured football source returns model unavailability before network I/O or credit reservation.

### Rotate provider keys

Issue the replacement key with the provider and update the corresponding deployment secret. From the directory containing the deployed `compose.yaml`, use the same environment file as the deployment and recreate both services. The standard deployment uses this command.

```sh
docker compose --env-file /opt/prediction-market/.env up -d --no-deps --force-recreate --wait api worker
```

Verify the relevant API preview and Worker provider requests, then revoke the prior key if the provider supports overlapping credentials. Keep key values out of source, logs and deployment output.

Local development uses .NET SDK `10.0.404` or a newer compatible .NET 10 SDK under `global.json`. CI and the backend Docker build pin `10.0.404`.

## Trading fees

`20261009135225_TradingFees` introduces versioned global/category policies with default taker `0.04` and maker `0`, immutable fill fees, explicit BUY holds and a separate `TradingFeeRevenue` wallet. `/api/admin/trading-fees` exposes settings/revenue; only SUPER_ADMIN may change rates. Fees apply to future executions independently of MM, including BUY/SELL and participant mint; settlement adds none. See [the Trading Fees contract](../../docs/trading-fees-contract.md) for atom rounding, reserves, reports and wire fields.

Before migration, engage the existing persisted platform safe-stop and stop/drain all old API/Worker instances. The new `TradingFeeRevenue` wallet kind is unreadable by old enum converters, and old binaries cannot release a new fee-inclusive BUY hold correctly: do not overlap them with the migrated database. Compatible binaries preserve legacy notional-only cancellation. Reopen trading only after compatible binaries are running everywhere; keep MM disabled until its fee-aware risk logic is present. Used fee history makes destructive rollback unsafe; use a compatible forward repair.

## Hourly BTC/ETH automation

The Worker creates the current UTC observation window for `BTC-USDT` and `ETH-USDT` at period start, not in advance. Creation is allowed only during a short grace after the hour starts (default 180 seconds). The strike is the opening price of the in-progress one-hour Binance Spot kline, written into the market title. The market stays `Open` until the observation hour ends; new bets stop after 70% of the window (42 minutes for a one-hour market). Resolution compares the final exact one-hour Binance Spot kline close with the captured strike: `close > strike` is `UP`, and `close <= strike` (including equality) is `NOT_UP`. Provisioning is idempotent through a versioned `HourlyMarketJob.AutomationKey` and market slug. Known unopened legacy forward rows are retired only when their exact shape and lack of participant economics make unwind safe; their cancelled market and completed job remain as audit history under the legacy identity. Markets start without dormant complete-set inventory by default; collateral funds are locked only when participants mint complete sets. Operators can explicitly opt in to pre-minted inventory through configuration.

`PriceProvider:Mode` defaults to `Binance`, including when the setting is absent. Period-start capture queries `GET /api/v3/klines` for the current UTC hour through the same two official public hosts. A strike is accepted when both hosts return the same window identity and the same kline `open`; live `high`/`low`/`close`/`volume` may still differ on an in-progress candle. Resolution still requires both hosts to return the same full OHLCV values for exactly one UTC `1h` kline whose open and close timestamps match the requested window, and the configured provider plus returned candle identity both match `market.SourceProvider`. `Mock` is accepted only for an explicitly mock market/test fixture.

Missing, incomplete, malformed, mismatched, timeout, HTTP failure, and provider-identity mismatch results remain retryable indefinitely; automation never converts provider unavailability into a void result. A seeded active admin is required as the automated resolution actor; without one, the job also remains retryable.

For an exact kline, the request sends the canonical Binance symbol (`BTCUSDT` or `ETHUSDT`), `interval=1h`, the UTC window start in milliseconds, the inclusive final millisecond as `endTime`, `timeZone=0`, and `limit=1`. Market metadata keeps the user-facing symbols `BTC-USDT` and `ETH-USDT`. The captured strike is stored on `market.StrikePrice` and never changes. `market.ClosesAt` is the observation end; `market.TradingClosesAt` is the 70% betting cutoff. `close > strike` resolves to `UP`; `close <= strike`, including equality, resolves to `NOT_UP`. Legacy markets without a stored strike still compare `close` with the candle `open`.

The defaults follow the official [Binance Spot REST API](https://developers.binance.com/en/docs/products/spot/rest-api) host guidance and [`GET /api/v3/klines`](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md#klinecandlestick-data) response contract.

Useful environment overrides use standard .NET configuration names:

- `HourlyAutomation__Enabled`
- `HourlyAutomation__CycleSeconds` (default `30`)
- `HourlyAutomation__ForwardWindows` (kept for compatibility; automation no longer pre-creates future hours)
- `HourlyAutomation__CompleteSets` (default `0`; optional pre-minted inventory)
- `HourlyAutomation__CandleGraceMinutes` (default `3`)
- `HourlyAutomation__RetryMinutes` (default `2`)
- `HourlyAutomation__CreationGraceSeconds` (default `180`; clamp `30..300`)
- `HourlyAutomation__MaintenanceCycleDeadlineSeconds` (default `120`; clamp `30..900`) bounds one maintenance pass, including provider reads whose response body `HttpClient.Timeout` does not cover
- `MarketMaker__RefreshCycleDeadlineSeconds` (default `60`; clamp `10..600`) bounds one market-maker refresh batch
- `PriceProvider__Mode`, `PriceProvider__BinancePrimaryBaseUrl`, `PriceProvider__BinanceVerificationBaseUrl`, `PriceProvider__TimeoutSeconds`

The maintenance loop runs platform-safety reconciliation, hourly maintenance, scheduled lifecycle, market-maker refresh and settlement in series, each isolated: a failure or deadline in one step is logged and the later steps still run. Settlement is withheld for a tick only when the platform-safety state could not be read or is stopped.

Before a market-maker refresh reaches provider I/O, a short transaction persists its queue-attempt timestamp without renewing its quote heartbeat. After a batch deadline or Worker restart, other older markets are selected first; a slow provider cannot indefinitely occupy the head of the queue. All attempt locks are released before fetching data, and cancelled work still propagates cancellation and lets existing quotes expire by heartbeat TTL.

## Forex and CFD automation

Optional Forex/CFD automation supports the exact `EUR-USD` and `XAU-USD` Twelve Data allowlist and UTC `1h`, `1d`, `1mo`, and `1y` windows. It is disabled by default. It reuses the safe automation/lifecycle/settlement path above; trading ends at 70% of the actual calendar duration, while observation continues to the boundary. Missing provider data remains retryable rather than becoming an automatic void. See `docs/forex-cfd-market-contract.md` for the normative contract.

Final resolution uses the latest two adjacent non-empty full-window Twelve Data REST observations separated by `TwelveData:StabilityDelaySeconds`. Their ordered exact UTC 15-minute timestamp/OHLC fingerprints must match, and the accepted aggregate comes from the confirming REST observation. The bounded candidate pair survives Worker restarts; a changed observation resets it. WebSocket aggregates and REST-recovered quote candles remain immutable display/recovery history; they are not confirmation observations, do not need to equal the final REST OHLC, and are never overwritten to force a match. A changed, empty, malformed, timed-out, or quota-blocked REST observation remains retryable across Worker restarts.

For a local Worker, store the API key outside tracked configuration:

```powershell
dotnet user-secrets set "TwelveData:ApiKey" "<test-key>" --project src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj
```

Compose maps `TWELVE_DATA_API_KEY` to `TwelveData__ApiKey` in both `api` and `worker`. `FOREX_AUTOMATION_ENABLED=true` starts Forex automation in the Worker and enables the API's `ReferenceQuotes__Enabled` relay. Other overrides include `FOREX_AUTOMATION_COMPLETE_SETS`, `ForexAutomation__CreationGraceSeconds`, `ForexAutomation__CandleGraceMinutes`, `ForexAutomation__RetryMinutes`, `TwelveData__TimeoutSeconds`, `TwelveData__StabilityDelaySeconds`, `TwelveData__CreditsPerMinute`, and `TwelveData__CreditsPerDay`. The key is sent only in the REST authorization header or the required WebSocket connection query and is redacted from logs, evidence, errors, and persisted URLs. Before each REST request, its cost is atomically reserved in the PostgreSQL UTC-minute and UTC-day usage tables. Multi-request ranges reserve per chunk and stop before unsent chunks consume credits. Both caps survive Worker restarts and are shared by all processes using the database. Apply migrations and drain old Worker instances before enabling Forex automation.

The Worker's persisted subscription state is a lease: valid provider traffic refreshes it at most once per minute, a connected snapshot older than three minutes is failed in admin, and graceful shutdown uses an independent five-second deadline to record disconnection. Session failure text is redacted before persistence, including both raw and URI-escaped forms of the provider key.

Persisted `HourlyMarketJob` rows expose attempts, status, next retry, and the last error for the admin jobs view. Successful source observations are stored as immutable `ReferenceCandle` rows together with resolution evidence. Administrators can open an incident and propose an append-only correction or reaffirmation; a different administrator must confirm it. A pre-settlement correction restarts the five-minute dispute window, while a terminal correction pays only positive Treasury-funded compensation and never claws back an earlier payout. Automatic monitoring for a provider's later candle revision remains a separate operational enhancement.

## Natural markets automation

Optional automation for the two `natural` market families: monthly earthquake markets per country from the USGS FDSN catalogue, and daily maximum/minimum temperature markets per city from Open-Meteo. Both are disabled by default, because they write `MarketTemplate` and `ResolutionMethod` values an older binary cannot deserialise. Enable a family only after every API and Worker instance runs the new binary and the `NaturalMarkets` migration is applied. `docs/natural-market-contract.md` is the normative behavior contract; this section covers only runtime configuration.

Four independent Worker loops run in their own dependency-injection scope, each with its own interval, per-iteration deadline and session advisory lock:

| Loop | Advisory lock | Interval / deadline settings |
| --- | --- | --- |
| Earthquake ingestion | `prediction-market:natural-earthquake-ingestion:v1` | `NaturalEarthquake__IngestionCycleSeconds` (default `300`, clamp `30..3600`), `NaturalEarthquake__IngestionCycleDeadlineSeconds` (default `600`, clamp `30..7200`) |
| Earthquake markets | `prediction-market:natural-earthquake-market:v1` | `NaturalEarthquake__MarketCycleSeconds` (default `60`, clamp `15..3600`), `NaturalEarthquake__MarketCycleDeadlineSeconds` (default `120`, clamp `15..3600`) |
| Weather markets | `prediction-market:natural-weather-market:v1` | `NaturalWeather__MarketCycleSeconds` (default `60`, clamp `15..3600`), `NaturalWeather__MarketCycleDeadlineSeconds` (default `180`, clamp `15..3600`) |
| Weather settlement | `prediction-market:natural-weather-settlement:v1` | `NaturalWeather__SettlementCycleSeconds` (default `300`, clamp `30..3600`), `NaturalWeather__SettlementCycleDeadlineSeconds` (default `180`, clamp `15..3600`) |

Ingestion is separate from the market loop because a full history backfill walks 25 provider windows and must never delay closing or resolving a live market. The weather market interval has to stay well below the betting buffer, because betting closes only minutes before the local target day begins. Both market loops hold their cycle lock only for the provider-free close/betting pass and release it before any provider call; weather settlement takes its lock purely to elect a single writer and releases it before the first request. Earthquake ingestion holds its lock across the whole ingestion pass, including provider reads, but it guards only the ingestion ledger.

Country attribution uses a boundary dataset embedded in the Infrastructure assembly at `Automation/Geography/natural-earth-10m-countries-v1.json.gz`: Natural Earth Admin 0 boundaries trimmed to the sixteen supported countries, coordinates rounded to four decimals, 1,302 polygons with their holes. It is parsed and indexed once per process into a one-degree grid and shared as a singleton, so attribution performs no network or database I/O. Its `version` string is the `geoVersion` stored on every observation, ingestion window and occurrence and written into the published market rules; resolution refuses to run when the running binary ships a different one. Regenerate it with `scripts/build_polygons.py` (see its header comment) and bump the version — a new version is a new question basis.

### `NaturalEarthquake:*`

| Setting | Default | Bound |
| --- | --- | --- |
| `Enabled` | `false` | — |
| `Mode` | `Usgs` | `Mock` or `Usgs`; anything else fails startup |
| `PrimaryBaseUrl` | `https://earthquake.usgs.gov` | — |
| `VerificationBaseUrl` | `https://earthquake.usgs.gov` | second confirmation host; may equal the primary |
| `TimeoutSeconds` | `30` | clamp `2..120` |
| `UserAgent` | `PredictionMarket/1.0` | — |
| `MinimumMagnitude` | `3.0` | must be `0..9`; a plain invariant decimal, otherwise startup fails |
| `HistoryMonths` | `24` | clamp `6..120` |
| `CreationGraceMinutes` | `360` | clamp `5..4320` |
| `FinalSettlementDelayMinutes` | `720` | clamp `0..20160` |
| `RetrySeconds` | `300` | clamp `5..86400` |
| `StallAfterMinutes` | `2880` | clamp `10..40320` |
| `OpenWindowRefreshSeconds` | `3600` | clamp `60..86400` |
| `MaxWindowsPerCycle` | `6` | clamp `1..60` |
| `MaxOccurrencesPerCycle` | `100` | clamp `1..500` |
| `AllowFallbackThresholds` | `true` | `false` publishes no market until every `HistoryMonths` window is complete |
| `FallbackMagnitude` | `5` | clamp `1..12` |
| `FallbackCount` | `5` | clamp `1..100000` |

Both USGS clients accept a 48 MB response body, because a busy global month at M3.0 is a large GeoJSON document. A window that comes back at the provider's 20 000-event result limit is halved and re-read (up to six times) rather than stored as a complete month. A history whose rounded median magnitude or count falls below `1` does not open a market for that country-month.

### `NaturalWeather:*`

| Setting | Default | Bound |
| --- | --- | --- |
| `Enabled` | `false` | — |
| `Mode` | `OpenMeteo` | `Mock` or `OpenMeteo`; anything else fails startup |
| `ForecastBaseUrl` | `https://api.open-meteo.com` | threshold source, 4 MB response buffer |
| `EnsembleBaseUrl` | `https://ensemble-api.open-meteo.com` | probability source, 8 MB response buffer |
| `SettlementBaseUrl` | `https://historical-forecast-api.open-meteo.com` | settlement source, 4 MB response buffer |
| `SettlementVerificationBaseUrl` | `https://historical-forecast-api.open-meteo.com` | second settlement confirmation; may equal the primary |
| `TimeoutSeconds` | `20` | clamp `2..120` |
| `UserAgent` | `PredictionMarket/1.0` | — |
| `MarketCreationTimeLocal` | `12:00` | 24-hour `HH:mm`, `H:mm` or `HH:mm:ss`, otherwise startup fails |
| `BettingCloseBufferMinutes` | `5` | clamp `0..720` |
| `SettlementDelayMinutes` | `360` | clamp `30..4320` |
| `SettlementRetryMinutes` | `60` | clamp `1..1440` |
| `SettlementMaxRetries` | `24` | clamp `1..500`; the occurrence stalls afterwards and is never voided |
| `MinimumLeadMinutes` | `15` | clamp `1..1440` |
| `MinimumEnsembleMembers` | `10` | clamp `1..100` |
| `EnsembleModel` | `gfs_seamless` | ASCII letters, digits and `_`, at most 40 characters |
| `CellSelection` | `land` | `land`, `sea` or `nearest` |
| `MaxCitiesPerCycle` | `50` | clamp `1..200` |
| `MaxOccurrencesPerCycle` | `100` | clamp `1..500` |

Containers set both families through `NATURAL_EARTHQUAKE_ENABLED`, `NATURAL_EARTHQUAKE_MODE`, `NATURAL_WEATHER_ENABLED`, `NATURAL_WEATHER_MODE` and the matching base-URL variables in `.env.example`; every other key uses the standard `Section__Key` form.

### Running a family in `Mock` mode locally

`Mock` mode replaces only the provider. Boundary attribution, thresholds, probabilities, lifecycle, resolution and settlement run their real code paths, and mock evidence is accepted only when both the configured mode and the market's stored `sourceProvider` are `mock`. Switching a family's mode later therefore strands occurrences created by the previous provider rather than settling them from the wrong source; use a disposable database when you switch.

Both families need the migration applied, a seeded active administrator as the automation actor, and at least one active country or city. The migration seeds sixteen countries (all active) and twenty cities (Beijing, Washington D.C., Tokyo and Berlin active); change coverage through `PUT /api/admin/natural/countries/{code}` and `PUT /api/admin/natural/cities/{code}`.

Earthquakes:

```powershell
$env:NaturalEarthquake__Enabled = "true"
$env:NaturalEarthquake__Mode = "Mock"
$env:NaturalEarthquake__IngestionCycleSeconds = "30"
dotnet run --project src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj
```

The mock catalogue is deterministic, seeded per country and day, places one inland epicentre per supported country so the real locator classifies it, and never returns a quake in the future. History still has to be ingested before a month can be provisioned from measured data: `HistoryMonths` windows plus the open month at `MaxWindowsPerCycle` per cycle, so lower `IngestionCycleSeconds` while backfilling. Provisioning is still restricted to `CreationGraceMinutes` after a month starts, so a fresh local database mid-month will not create markets until the next month begins.

Temperature:

```powershell
$env:NaturalWeather__Enabled = "true"
$env:NaturalWeather__Mode = "Mock"
dotnet run --project src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj
```

The weather family has no backfill: the next local day is provisioned as soon as the city passes `MarketCreationTimeLocal` and there are still `MinimumLeadMinutes` before betting closes. Every active city must resolve its IANA time zone on the host; activation refuses a city that cannot, with `409 natural_city_time_zone_unavailable`. Settlement first runs `SettlementDelayMinutes` after the local day ends, so a same-session end-to-end run needs a shortened `SettlementDelayMinutes` and a target day that has already elapsed.

Admin visibility for both families is `GET /api/admin/natural/earthquakes`, `GET /api/admin/natural/weather` and `GET /api/admin/natural/config`, plus the `natural-earthquake` and `natural-weather` rows in the jobs snapshot. Both report `paused` while their family is disabled.

## Participant matching and collateral

The canonical economic unit is `10_000 atoms = 1 VUSD`. Contract prices use the inclusive range `100..9900 atoms`; domain validation and PostgreSQL constraints on orders and fills enforce the same boundary. Non-MarketMaker orders are rejected above `25 VUSD` (`250_000 atoms`) of limit-price notional before any reservation is made. Public order requests cannot select the internal `MarketMaker` source.

Direct BUY/SELL execution transfers an existing outcome position at the resting order's price. BUY reserves wallet atoms; SELL reserves owned free quantity. Commands take a PostgreSQL advisory lock by market and row-lock the affected market, users, wallets and positions in stable order; participant mint also locks market collateral.

Binary `ManualBinary` and `PriceDirection` BUY orders have a second execution path. A taker BUY can match a resting participant BUY on the opposite outcome when both limits sum to at least `10_000 atoms`:

- the resting buyer pays its original bid;
- the taker pays `10_000 − restingBid` atoms per token and receives any improvement from its higher limit;
- the collateral wallet receives exactly `10_000 atoms` per complete set;
- both outcome positions and `MarketCollateral.OutstandingSets` grow by the same quantity;
- two `FillKind.CompleteSetMint` rows share one `ExecutionGroupId` and are ordered by `MatchSequence` plus `ExecutionIndex`;
- balanced per-leg journals, mint movements, positions, collateral and order state commit together.

Direct SELL candidates and implied opposite-BUY candidates compete by effective taker price, followed by book sequence. Self-trade prevention applies to both paths and is persisted on the order so idempotent replay returns the same result. N-outcome basket matching and public split/merge commands are not part of the launch implementation.

## Market data and realtime

`GET /api/markets/{id}/history` derives contract-price OHLC from immutable fills in PostgreSQL. It reads at most 50,000 source fills, emits at most 500 points per outcome, supports `1h`, `1d`, `1w`, `1mo` and `all`, and returns `Cache-Control: no-store`. Carry-forward buckets have zero trades/volume and do not fabricate an execution. ClickHouse is not required for this bounded MVP query.

`GET /api/markets/{id}/book` is also `no-store`. It returns current `bookVersion`, native depth and the latest 50 fill legs in deterministic execution order. Market summaries expose an implied best ask for binary participant minting; the web client derives the full implied ladder from the opposite outcome's bids.

SignalR outbox payloads use web/camelCase JSON. Delivery is at least once and sequence-aware. `Realtime:OutboxMaxAttempts` defaults to 5. A failed row blocks later messages only while it remains retryable; after the threshold it remains durable with `ProcessedAt = null`, `Attempts` and `LastError`, is treated as a dead letter, and later rows continue. Admin dashboard/jobs/audit expose the dead-letter count and status.

Twelve Data live-reference ticks use a separate best-effort path. The Worker coalesces the latest valid production-symbol tick and relays it through PostgreSQL `NOTIFY`; the API reconnecting listener validates it, coalesces again, and sends `referencePriceEvent` to the `JoinReferenceSymbol(symbol)` SignalR group at most once per second. The same coalesced sample is upserted into `quote_display_ticks` so `GET /api/markets/{id}/reference-history` can replay the last-price line after a reload. Those rows are display-only, retained 26 hours, and never become `quote_candles`, strike, or resolution evidence. The Worker prune cycle still runs when the publish loop is quiet. History clips ticks to that 26-hour window and, for raw ranges, selects at most 3,600 newest rows. A persist failure is dropped so a rolling old schema cannot stop the live relay. Ticks must be no older than two minutes and no more than five seconds ahead of receive time, with freshness rechecked before each relay step. The API opens its relay when the non-secret `ReferenceQuotes:Enabled` mirror is enabled and never supplies strike or resolution evidence.

Useful overrides:

- `Realtime__OutboxPollMilliseconds` (default `250`)
- `Realtime__OutboxMaxAttempts` (default `5`)

## Lifecycle, resolution and settlement

The Worker runs its first cycle immediately. Hourly markets use `IHourlyMarketAutomationService`; non-hourly markets use `IMarketLifecycleAutomationService`. The generic lifecycle service:

- opens a due `Scheduled` market;
- moves a due active/suspended market through closing;
- expires up to 1,000 remaining orders per market/cycle through the same hold-release path as cancellation;
- closes only after no open/partially-filled order remains;
- processes a bounded market batch and isolates failures by market.

Automatic and manual market close use order status `Expired`; an explicit user cancellation remains `Cancelled`.

Manual resolution is proposed with evidence and confirmed by a different admin account. The proposing account receives `second_admin_required` if it tries to confirm its own resolution. Settlement requires the confirmed resolution to be at least five minutes old and rechecks the gate inside the settlement transaction. Eligible participants can submit one bonded dispute per event during that window; pending or accepted disputes block settlement until administrator review and, when accepted, a new confirmed resolution revision.

Settlement row-locks the market, collateral, positions and wallets, validates fully backed supply/collateral and writes one balanced idempotent settlement journal. The Worker continuously reconciles stable markets; any drift activates a persisted platform safe-stop under an exclusive PostgreSQL advisory lock. New orders, provisioning and payouts take the corresponding shared lock and fail closed until an administrator records a reasoned recovery after a clean reconciliation. Cancellation and expiration remain available while stopped.

Useful lifecycle overrides:

- `MarketLifecycle__CycleSeconds` (default `30`)
- `MarketLifecycle__MaxMarketsPerCycle` (default `100`)

## Launch economics and seeding

The single registration grant defaults to `10_000 VUSD` (`100_000_000 atoms`) via `Seed__WelcomeGrantVusd`; its ledger idempotency key is stable per user. VUSD is a virtual balance with no cash value.

With `Seed__Enabled=true`, the seeder creates only launch infrastructure: treasury and system collateral accounts, admin/demo identities and wallets, and the `crypto` category. Hourly automation exclusively owns event and launch-market creation; no Mars, sports, generic manual, or 30-day demo market is seeded. A fresh treasury defaults to `Seed__TreasuryBootstrapVusd=1000000` and the system collateral account to `Seed__SystemCollateralBootstrapVusd=10000`. These creation-time values are configurable and are not repeatedly topped up on restart.

`Seed__Enabled=false` makes the seeder a strict no-op. Provision equivalent treasury, system collateral, active admin and catalog infrastructure externally before enabling hourly automation, or keep `HourlyAutomation__Enabled=false`.

## System Market Maker launch gate

The central [Market Making contract](../../docs/market-making-contract.md) adds persisted `EXCHANGE_ONLY` (default) / `EXCHANGE_WITH_MM`, category permissions, versioned `risk_profiles`, aggregate event/global execution limits, UTC volume and realized P&L stops. `GET/PUT /api/admin/market-making` expose its snapshot/control; only `SUPER_ADMIN` may PUT, with CSRF and explicit activation/risk-increase confirmation. Per-market capital/fair-value/quote mutations also require an active SUPER_ADMIN, who can confirm their own exact saved proposal. No second administrator or additional 2FA is required for MM; the historical two-admin MM workflow below is superseded, while resolution/correction approval remains unchanged. Worker refresh and matching enforce the same central settings under the existing safety/market locks and persisted singleton settings row. Smart Liquidity subtracts competitively priced participant depth from the existing Quote Engine plan. Central OFF cancels only MM orders and preserves participant trading. Migrate with runtime disabled and update every API/Worker before activation; prior binaries do not enforce these controls. See [ADR 0003](../../docs/adr/0003-central-market-making.md).

`MarketMaker__Enabled` defaults to `false`. The seeder creates no MarketMaker configuration/quotes, public requests cannot submit MM-source orders, direct new MM commands are rejected, and admin cannot enable a per-market MM configuration while the runtime gate is off. The admin monitor exposes `runtimeEnabled` and presents the controls as a future feature.

The Worker still invokes the MM safety service when the runtime is disabled. It scans for stale open/partially-filled MM-source orders from the first cycle onward. For an affected market the service:

1. suspends an open market;
2. cancels all remaining open orders so reservations are released and no stale quote can execute;
3. activates the MM kill switch and records state error when configuration/state exist;
4. writes public lifecycle and system critical-incident outbox records.

The participant order path independently checks the same invariant under the market lock. If stale MM liquidity exists, it suspends and commits the incident before rejecting the participant command; no new reservation or cross occurs. Dormant MM planning/admin code remains for a separately approved future phase and must not be enabled without dedicated risk capital and maker/checker approval.

The [MM pilot](../../docs/market-maker-pilot.md) uses explicitly selected markets of every existing template with dedicated `MarketMakerRisk` wallets. Each market requires independently sourced, two-admin-approved probabilities for all 2–10 outcome IDs, totaling 10000 bps, valid for at most 15 minutes and no later than the trading cutoff. Automatic families and future occurrences do not inherit funding, quotes or probabilities. Treasury allocation, additional complete-set minting and quote parameters require a proposal and a different confirming admin. Confirmed funding leaves quotes stopped. `MaxLossAtoms` bounds worst terminal loss including adverse partial fills of remaining orders, independently of the operational `MaxCashBudgetAtoms` limit. Placement checks the bound again under transaction locks. After settlement the worker returns remaining cash to Treasury; finalized positive losses stay charged to the pilot envelope.

Runtime remains off by default. `MARKET_MAKER_MAX_PILOT_LOSS_ATOMS=0` maps to `MarketMaker:MaxPilotLossAtoms` on both API and Worker and blocks funding/quoting until an explicit positive envelope is configured. No automatic funding or future-market enablement occurs. Migrate with `MARKET_MAKER_ENABLED=false` and update every API/Worker before approving capital: older binaries cannot read the new wallet kind. Existing shared collateral positions and journals remain untouched. An active legacy MM order without approved capital is suspended/rejected on the participant command path and cleaned by the worker even with runtime enabled. The schema rollback fails closed after proposals or funding exist; use a compatible forward repair thereafter.

## Economic-calendar automation

Automated `EconomicRelease` markets are created by the Worker from `GET /api/forex/daily?day&month&year`. The process default is `EconomicCalendar:Enabled=false`. Compose builds the live [ForexFactoryScrapper](https://github.com/AtaCanYmc/ForexFactoryScrapper) image (`tools/forex-factory-scrapper/Dockerfile`, pinned `v2.0.0`), starts it as `economic-calendar`, and sets `EconomicCalendar__Enabled` from `ECONOMIC_CALENDAR_ENABLED` (default `true`). Compose pins `EconomicCalendar__Mode=ForexFactory`. The Worker does not wait for scraper health: hourly and lifecycle loops stay up if the calendar host is down, and discovery retries. That container fetches `https://www.forexfactory.com/calendar` through `forex-pytory` and exposes the daily JSON the Worker already parses. High-impact releases with numeric forecast and previous become one event with three binary markets. The in-repo fixture stays for tests only.

The scraper listens on `http://127.0.0.1:5055` on the host and `http://economic-calendar:5000` on the compose network. If Forex Factory returns 403/5xx, discovery stays retryable and does not invent a winner.

Useful overrides: `ECONOMIC_CALENDAR_ENABLED`, `EconomicCalendar__PrimaryBaseUrl`, `EconomicCalendar__VerificationBaseUrl`, `EconomicCalendar__SyncHorizonDays`.

## Football-odds automation

Automated `FootballMatch` markets are created by the Worker from The Odds API. The process default is `FootballOdds:Enabled=false`. Compose interpolates `FOOTBALL_ODDS_ENABLED` (default `false`) and `FOOTBALL_ODDS_MODE` (default `OddsApi`). Compose maps `ODDS_API_KEY` to `FootballOdds__ApiKey` in both `api` and `worker`. A missing key with `Mode=OddsApi` fails closed. `docs/football-odds-market-contract.md` is the normative behavior contract.

Two independent Worker loops run in their own dependency-injection scope:

| Loop | Advisory lock | Interval / deadline settings |
| --- | --- | --- |
| Sync | `prediction-market:football-odds-sync:v1` | `FootballOdds__SyncCycleSeconds` (default `60`, clamp `5..3600`), `FootballOdds__SyncCycleDeadlineSeconds` (default `300`, clamp `30..3600`) |
| Monitor | `prediction-market:football-odds-monitor:v1` | `FootballOdds__MonitorCycleSeconds` (default `60`, clamp `5..3600`), `FootballOdds__MonitorCycleDeadlineSeconds` (default `60`, clamp `5..3600`) |

Sync fetches the in-season fixture list of each active `football_leagues` row (MVP: Bundesliga and UEFA Champions League), then one batched `h2h` odds request for the nearest fixtures that still have a free active slot (`MaxActiveEvents`, default 20). Live Odds API paths are relative to `/v4/` and must not start with `/`. The events endpoint is free; odds cost one credit per configured region (`FootballOdds:Regions`, default `eu`) and scores with `daysFrom` cost two. The local monthly ledger reserves that estimate and then reconciles `x-requests-last`. Monitor closes due groups at kickoff even when the family is disabled. Live final scores do not distinguish regulation time. The operator records the official 90-minute result on one sibling and a different platform administrator confirms it for all three. See the [football protocol](../../docs/football-odds-market-contract.md#winner-and-evidence). Provider failure stays retryable and never invents a fixture or a winner.

Useful overrides: `FOOTBALL_ODDS_ENABLED`, `FOOTBALL_ODDS_MODE`, `FOOTBALL_ODDS_MAX_ACTIVE_EVENTS`, `ODDS_API_KEY`, `FootballOdds__Regions`, `FootballOdds__MonthlyCreditLimit`, `FootballOdds__SyncIntervalHours`, `FootballOdds__BettingCutoffMinutes`, `FootballOdds__ObservationDelayMinutes`.

## Admin accountability boundary

Manual market lifecycle changes and user block/unblock require a meaningful reason between 5 and 500 characters. Their system outbox audit payload records authenticated actor, entity, action, reason, before/after and timestamp. Resolution confirmation records both proposer and confirmer. Admin read models distinguish pending/retrying/success/dead-letter delivery.

This is not a complete production audit system: not every admin mutation uses the same reason envelope, the lifecycle action and its audit record are not always one atomic transaction, role separation is coarse, and no WORM sink exists.

## Automatic (Smart MM + P2P)

`AutomaticMarketMaking:Enabled` / `AUTOMATIC_MARKET_MAKING_ENABLED` defaults to false. The separate saved `automaticEnabled` also defaults to false. Use the existing Market Making administration page to configure Global → Category → Market, select a mode and explicitly fund a binary market. LMSR is independent from Classic valuation providers. Existing complete-set collateral, wallets, journals, safety and settlement services remain authoritative. See [the Automatic contract](../../docs/automatic-market-making-contract.md) and [ADR 0007](../../docs/adr/0007-smart-automatic-trading.md).

Deploy migration `20261104182518_SmartAutomaticTrading` with new modes/FOK disabled and drain all older API/Worker binaries before enabling. New history is immutable and rollback fails closed after use. Do not enable production flags as part of a code deployment without the operator's explicit activation decision.
