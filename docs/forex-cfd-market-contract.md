# Forex and CFD automated market contract

Optional automatic MM valuations follow [ADR 0005](adr/0005-automatic-market-maker-valuations.md): independent final candle history and a fresh provider WS price (or completed REST minute) feed the versioned lognormal baseline. Display ticks, the participant book and initial probabilities are not inputs. Approval/funding remains per occurrence; stale quotes, gaps, unavailable history and non-tradeable windows fail closed. Existing strike, lifecycle and settlement rules are unchanged.

This document is the normative behavior contract for automated `PriceDirection` markets sourced from Twelve Data. It extends the lifecycle, settlement, and economic invariants in `docs/api-contract.md` and reuses the existing automation job path described in `docs/hourly-market-contract.md`.

## Instruments, periods, and identity

The production allowlist for new markets, WebSocket subscriptions, and quote recovery is exact: `EUR-USD` and `XAU-USD`. Provider identity is `twelvedata`; the UI label is `Twelve Data`. No aliases or additional instruments are accepted. Existing markets and persisted history for the previous symbols remain readable, and their final resolution may still fetch matching REST evidence, but they are never provisioned or subscribed again and are excluded from background gap recovery.

Markets use exact half-open UTC calendar windows:

| Token | Window |
| --- | --- |
| `1h` | UTC hour |
| `1d` | UTC day |
| `1mo` | UTC calendar month |
| `1y` | UTC calendar year |

At each boundary, only the current window may be created and only within `ForexAutomation:CreationGraceSeconds` (default 180 seconds). Future windows and late creation are forbidden. Identity is versioned as `automatic:live-v1:{period}:{symbol}:{start}` and includes the period so overlapping hour/day/month/year markets do not collide.

The first Twelve Data WebSocket tick in `[start, creation deadline)` is the immutable `StrikePrice`. The public UI therefore shows that frozen strike separately from the resolution evidence `Open`, which is the first available REST 15-minute session candle and can differ from the live boundary tick. Resolution still compares the final price to the stored `StrikePrice`. Before `start + 1 minute`, automation waits for a live boundary tick and never polls REST for an in-progress minute. Once that exact first minute has closed, a symbol falls back to the open of the completed exact UTC one-minute REST candle when its subscription is failed, disconnected, still pending, absent from the current subscription state, late-acknowledged, or active but silent. Fallback symbols are fetched in one batch and the result is reused across coincident hour/day/month/year windows. A live symbol that already supplied a trustworthy boundary tick is not redundantly polled. Automation still refuses to create after the deadline; a provider-confirmed empty or unavailable boundary means no market is created. Provider I/O happens before the economic transaction and the clock is rechecked before save and relational commit.

## Quotes and recovery

Only the backend connects to Twelve Data. The browser reads persisted data from:

```text
GET /api/markets/{marketId}/reference-history?interval=15m|1h|4h|1d|1mo&from={UTC}&to={UTC}
```

The query range is half-open `[from,to)`, capped at 400 days, 2,000 candle `points`, and 3,600 last-price `ticks`. Candle `points` are only complete persisted OHLC rows. `ticks` are display-only `{ at, price }` samples of the same coalesced last-price series the live relay publishes; they are never an in-progress OHLC candle. Ticks older than the 26-hour retention window are not returned even if prune lagged. A range of two hours or less selects at most 3,600 newest raw ticks; longer ranges downsample to the last price of each UTC minute (up to five hours) or five-minute bucket after that retention clip. Responses are `no-store`. The endpoint is available only for a published Twelve Data market, so it cannot be used as an arbitrary symbol proxy. A missing `ticks` field is an empty list so an older API binary stays readable.

For the current production symbols only, the public web may join `JoinReferenceSymbol(symbol)` and leave with `LeaveReferenceSymbol(symbol)` on the existing SignalR hub. The backend emits `referencePriceEvent { provider: "twelvedata", symbol, at, price }`; `at` is the provider tick's UTC timestamp. The browser never connects to Twelve Data. Worker and API coalesce latest-received ticks to at most one delivery per second per symbol, accepting a later-received price with the same provider timestamp but rejecting a strictly older timestamp. Both processes reject ticks older than two minutes or more than five seconds in the future relative to receive time and recheck freshness before their next relay step; a rejected Worker tick also taints its receive-time 15-minute bucket for REST recovery. PostgreSQL `LISTEN`/`NOTIFY` remains an ephemeral cross-process relay: it creates no `quote_candles` row, outbox record, or resolution evidence. The Worker also upserts that same coalesced sample into `quote_display_ticks` so a reload can redraw the last-price line. Those rows are retained for 26 hours, last-write-wins on `(provider, symbol, at)`, and are never strike, 15-minute recovery, or resolution evidence. The one-second publish timer still runs prune when no tick arrived, and each cycle deletes expired rows in batches of 500 until the leftover set is smaller than one batch or a per-cycle bound is hit. A persist or prune failure is logged and dropped so a rolling old schema cannot take the live relay down. The `ReferenceQuotes:Enabled` switch controls the listener and publisher. Both ends use PostgreSQL keepalive and reconnect with bounded backoff. WebSocket connects and sends use the configured provider timeout. The aggregator accepts late boundary ticks through the two-minute freshness horizon; in-memory recovery queues retain at most the configured lookback. The chart draws only a last-price line in the same visual language as the crypto chart: each completed candle close is plotted at `end`, then persisted display ticks and every newly observed live tick continue that line. Completed OHLC rows remain the source of those closes and are not drawn as candlesticks. Persisted `ticks` replay the line after reload and are not labeled as a provisional live price. Transient ticks never invent an in-progress OHLC candle. Accepted live ticks accumulate in the browser into a bounded last-price trace, capped at 3,600 points and ordered by the same rules as the relay: a strictly older provider timestamp is rejected, an equal timestamp keeps the last received price, and a tick whose timestamp matches a persisted candle's start yields to that candle. The trace carries no OHLC fields. A gap longer than one 15-minute session bucket breaks the last-price path so a weekend, holiday, or missing bar is not drawn as movement; a quieter tick interval inside an open session stays on the line. The 30-second freshness window still gates the live badge, not the line. The in-tab live trace is discarded once the observation period completes; persisted `ticks` and candle `points` remain the reload source. A SignalR reconnect refetches those HTTP `points` and `ticks`. The visible window keeps the completed candle that contains its cutoff so a live tick never pushes the newest candle out of view. Clients rejoin after reconnect, accept at most five seconds of future clock skew, and reject stale, provider-mismatched, or symbol-mismatched ticks.

WebSocket ticks are aggregated into exact UTC 15-minute candles. A Worker start, delayed subscription acknowledgement, disconnect, inbound-liveness timeout, silent minute, or missing-symbol window taints the affected bucket; it is recovered through REST and is never persisted as partial WebSocket evidence. REST requests explicitly set `timezone=UTC`; Twelve Data may omit `meta.timezone`, but when that field is present it must equal `UTC`, and every returned timestamp must still be an aligned UTC value inside the requested window. A live tick can define the strike only when that symbol's acknowledged subscription continuously covered the exact boundary; a late acknowledgement or a silent active symbol falls back to the first completed exact UTC one-minute REST candle. Complete contiguous 15-minute candles may be rolled up to `1h`, `4h`, `1d`, and `1mo`; a gap never produces a partial rollup. Duplicate delivery is idempotent. Historical closed-window recovery covers both production symbols, rotates fairly so a closed session cannot starve later gaps, and pauses during every 15-minute boundary creation grace so boundary-price requests receive the limited REST credits first. Background recovery uses only reserved quota and yields while any Forex resolution awaits provider data.

Native provider daily/monthly timestamps are not used as UTC evidence. Daily, monthly, and yearly market results are aggregated from provider-available exact UTC 15-minute rows; there is no provider-native yearly candle dependency. Forex weekends, holidays, and commodity session breaks legitimately omit aligned rows. No missing interval is forward-filled: the final price is the close of the last available row inside `[start,end)`, and a window with no row remains retryable. Persisted quote candles remain immutable display and recovery evidence regardless of whether they came from WebSocket aggregation or REST recovery. They are not the final-resolution confirmation set and are never rewritten to resemble a later provider response.

There is no Binance-equivalent free public WebSocket for real `EUR-USD` or `XAU-USD`. Display and resolution stay on Twelve Data. A second feed may be added later only as a signed display overlay; it must not become strike, resolution, or settlement evidence.

## Trading, resolution, and settlement

Trading closes after exactly 70% of the actual window duration. Month and year cutoffs therefore use their real calendar lengths, including leap years. The market remains `Open` but read-only until observation ends; status alone never determines order acceptance.

Order acceptance rechecks the current time after wallet/user/position locks and before any reservation or match. Automatic resolution starts its five-minute challenge window from a fresh confirmation timestamp after provider and database waits, never from the maintenance-pass start. Replaying an already confirmed resolution preserves that timestamp.

At observation end the existing safe lifecycle applies:

```text
HourlyMarketJob: Trading -> AwaitingCandle -> Resolving -> Completed
Market:          Open -> Closing -> Closed -> Resolving -> Settling -> Settled
```

The physical `hourly_market_jobs` table and existing advisory-lock namespace remain unchanged for rolling-deploy compatibility. Its new `Period` column defaults to `1h` for old binaries and rows; `ReferenceCandle.Interval` has the same compatibility default.

Resolution requires two non-empty, full-window delayed Twelve Data REST observations separated by at least `TwelveData:StabilityDelaySeconds`. Each observation consists of the provider-available exact UTC 15-minute session rows inside `[start,end)`. Their ordered timestamp sets and every OHLC value must produce the same canonical fingerprint; volume is not part of the winning-price comparison. The observations are persisted independently so the confirmation survives Worker retries and restarts. The accepted final OHLC is aggregated from the confirming REST observation, not from WebSocket or previously persisted quote candles.

The resolution path issues at most one full-window REST retrieval per attempt. This preserves the minute budget for long ranges such as `1y`, whose first observation may already require every configured per-minute credit. The next attempt waits for the stability delay before retrieving the second observation. Only the latest two adjacent observations can confirm; a changed fingerprint becomes the new candidate and requires a later matching observation. The store retains only that bounded candidate pair per symbol/window. Provider I/O finishes before a short transaction; its completion time is captured before any lock wait, and a versioned per-window PostgreSQL advisory lock then serializes the candidate decision across Worker processes. Lock contention never counts toward the provider stability delay. Missing quote-history rows use bounded multi-row PostgreSQL inserts rather than one database round trip per candle. The confirming observation, quote history, and rollup commit atomically, while an accepted pair is terminal and is never pruned. Provider errors, an empty session set, malformed data, or an unavailable credit reservation create no confirmation and remain retryable. Conflicting WebSocket or earlier REST quote rows are retained unchanged and do not block resolution.

- `final price > StrikePrice` resolves to `YES`;
- `final price <= StrikePrice` resolves to `NO`, including equality.

Missing, incomplete, malformed, timed-out, revised, or disagreeing data stays retryable. It never selects a winner or becomes an automatic cancellation/void. After confirmation, the normal five-minute challenge window, dispute/incident gates, and idempotent fully backed settlement still apply.

## Configuration and secrets

Forex automation is disabled by default. Useful environment settings:

- `FOREX_AUTOMATION_ENABLED` -> `ForexAutomation__Enabled`;
- `FOREX_AUTOMATION_COMPLETE_SETS` -> `ForexAutomation__CompleteSets`;
- `TWELVE_DATA_API_KEY` -> `TwelveData__ApiKey`;
- `ForexAutomation__CandleGraceMinutes`, `ForexAutomation__RetryMinutes`, `ForexAutomation__CreationGraceSeconds`;
- `TwelveData__TimeoutSeconds`, `TwelveData__StabilityDelaySeconds`, `TwelveData__CreditsPerMinute`, `TwelveData__CreditsPerDay`.

REST capacity is shared across scopes and Worker processes. UTC-minute and UTC-day capacity is reserved together in one PostgreSQL transaction before each provider request, so a restart or rolling overlap cannot reset either cap. Multi-request ranges reserve per chunk and stop at the first provider failure or unavailable reservation; credits for unsent chunks are never consumed. A declined reservation consumes neither daily nor minute credits. Multi-chunk final reads persist each verified response under its observation generation. A restart resumes the same generation. The independent confirmation generation fetches every chunk again after the first observation’s stability delay. A missing minute with valid provider metadata is rechecked at most once a minute per Worker while the creation grace is open. Market creation and resolution retain reserved minute/day capacity; incomplete and historical recovery use only the background allowance so recurring provider errors cannot starve a boundary strike or due resolution. Old usage rows are removed in bounded batches.

Compose supplies the key to `api` and `worker`. The API can request missing candles for model previews. Update the deployment secret and recreate both containers when rotating it. Follow the [provider rotation procedure](../src/backend/README.md#rotate-provider-keys). For local non-container Worker runs, store the key with .NET Secret Manager as `TwelveData:ApiKey`. Keep the key out of committed settings, URLs, logs, evidence and exception messages. Worker startup requires the key when Forex automation is enabled.

Each instrument, period and window owns its own `PredictionEvent`:

```text
EventSlug = automatic-{periodToken}-{symbol}-{yyyyMMdd-HHmmss}
SeriesKey = automatic:{periodToken}:{SYMBOL}
```

`Grouping` is `None`, so the event carries one question and its market is surfaced directly. The previous single `forex-automatic` container event is no longer created; existing rows keep it and keep reading as individual markets. Authored event title, market title, and rules persist in Russian, matching hourly and economic-calendar markets. English UI copy is derived at the adapter.

`ForexAutomation:Enabled` is also the first-release activation gate. Keep it `false` while the migration and new API/Worker binaries initially roll out, drain every previous API and Worker instance, and only then enable Forex automation. A previous API binary does not know the new `TwelveDataTimeSeries` resolution enum value, and a previous Worker does not understand Forex jobs; neither may overlap enabled Forex automation. Subsequent CI deploys perform read-only Compose/nginx validation and build the images before stopping the existing Worker; once stopped, it remains stopped on every deploy failure and the new Worker starts only through the final prebuilt-image `compose up`. If service replacement may already have begun, failure cleanup also refreshes nginx best-effort; after a successful `compose up`, nginx is refreshed and the public web, admin, and API readiness routes are proven before any provider wait. This fail-closed fence narrows downtime without allowing an older enabled Worker to provision during migration/cutover or leaving nginx pinned to addresses of replaced containers. When Forex automation is enabled, CI then waits up to 90 seconds for a new-session `2 active, 0 REST fallback` subscription acknowledgement; it deliberately does not require a price tick, because a valid provider session may be quiet while a market is closed. A missing acknowledgement is a warning rather than a deploy failure: a provider that cannot stream a symbol degrades that symbol to REST, so reference data goes stale or missing while the rest of the platform keeps running. The deploy prints the Twelve Data lines the Worker logged, and the Worker mirrors the subscription state into `reference_subscription_health` so the admin dashboard and the jobs page raise the alert with the affected symbols. Holding the release back would not restore the data.

A subscription acknowledgement is read for the allowlisted symbols only. The provider echoes the whole subscription set of the session, so an entry naming a symbol outside `EUR-USD` and `XAU-USD` is ignored instead of discarding the acknowledgement; discarding it would also lose the REST-fallback bookkeeping for the two symbols that matter. Twelve Data may encode an empty `success` or `fails` collection as either `[]`, `null`, or an omitted property; all three mean an empty collection. A structurally malformed non-null entry remains invalid.

The API does not receive the Worker-only provider secret or the `ForexAutomation:Enabled` activation flag, because enabling that infrastructure flag also makes the API require the secret at startup. Compose instead mirrors the activation state as the non-secret `ReferenceQuotes:Enabled` setting used by the relay and admin observability. This mirror must equal `FOREX_AUTOMATION_ENABLED`; otherwise a degraded or missing Worker subscription can be hidden from the dashboard.

An acknowledged subscription is a bounded lease, not an everlasting healthy flag. The Worker refreshes the persisted lease at most once per minute while valid provider traffic continues, records disconnect best-effort with an independent five-second shutdown deadline, and the API reports a connected snapshot older than three minutes as failed. Raw and URI-escaped forms of the provider key are redacted before a session failure reason can be persisted or shown to an administrator.

## Regression map

- calendar boundaries, actual 70% cutoffs, identities, and copy: `AutomatedMarketPeriodTests`;
- all 8 new-year windows (two symbols by four periods), current-only/idempotent provisioning, frozen strike, equality: `ForexMarketAutomationTests`;
- strict symbols, WebSocket/REST parsing, quotas, redaction, sparse/empty sessions: `TwelveDataProtocolTests` and `TwelveDataDailyCreditLedgerTests`;
- tick aggregation, restart/disconnect tainting, fair recovery, rollups, duplicate delivery: Twelve Data quote-candle tests;
- restart-safe two-REST timestamp/OHLC stability, immutable WebSocket disagreement, boundary fallback, router compatibility: `TwelveDataReferencePriceProviderTests`;
- public backend-only history, display-tick replay, quiet-session prune, retention-clipped history, and transient SignalR chart contract: `ReferenceHistoryQueryServiceTests`, `QuoteDisplayTickTests`, `PublicMarketContractTests`, and web `reference-history.test.ts` plus `reference-realtime.test.ts`;
- schema upgrade defaults, durable quota storage, and fail-closed rollback: `ForexCfdMigrationTests` plus real PostgreSQL execution when `ConnectionStrings__Postgres` is supplied.
