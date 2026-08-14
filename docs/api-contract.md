# HTTP and realtime contract (MVP)

The running API is rooted at `/api`. JSON uses camelCase, timestamps are ISO-8601 UTC, enums are serialized as strings, identifiers are GUIDs, and canonical economic values are integer atoms. `10_000` atoms equals `1 VUSD` and is the payout of one winning token. Derived `...Vusd` fields use this exact conversion and are never a separate balance.

VUSD is a virtual balance with no cash value: it cannot be purchased, withdrawn, exchanged, or automatically converted to money or cryptocurrency. Cookie-authenticated mutations require the antiforgery token returned by `GET /api/auth/csrf` in the `X-CSRF-TOKEN` header.

## Public catalog and market data

- `GET /api/home`
- `GET /api/catalog/categories`
- `GET /api/catalog/events?categoryId={guid}`
- `GET /api/markets`
- `GET /api/markets/{marketId}` — canonical exact lookup
- `GET /api/markets/by-slug/{slug}` — legacy lookup; ambiguous slugs are rejected
- `GET /api/markets/{marketId}/book`
- `GET /api/markets/{marketId}/history?range=1h|1d|1w|1mo|all`
- `GET /api/markets/{marketId}/reference-history?interval=15m|1h|4h|1d|1mo&from={UTC}&to={UTC}`
- `GET /api/leaderboard?period=week|month|all`
- `GET /api/profiles/{handle}`
- `GET /api/media/{objectName}`

Public market details contain authored rules, template and lifecycle status, open/close/trading-close/resolution timestamps, source metadata, the frozen `strikePrice` for automated price-direction markets, outcomes, best bid/ask/last price, volume/trader/liquidity aggregates, recent fills, and public resolution evidence. Draft markets are never public. The web application uses the GUID route as its canonical trading URL.

`template` is one of `ManualBinary`, `PriceDirection`, `MutuallyExclusive` or `EconomicRelease`. An `EconomicRelease` market is one automated economic-calendar variant: `sourceProvider` is `forexfactory` or `mock`, `sourceSymbol` is the provider's release identifier, `sourceInterval` is `release`, `closesAt` is five minutes before publication, and `expectedResolutionAt` is the publication instant. One release publishes three such markets (`Increase`, `Decrease`, `Unchanged`) under one event; the variant is carried by the market slug suffix and by its authored title and rules. `strikePrice` stays null for them, because their frozen basis is the previous published value rather than a price.

The public event catalog includes up to 500 events that own a scheduled, active, or resolution-pending market plus the 100 newest events. This keeps long-lived day/month/year markets discoverable even after newer event rows are created.

An event is one question occurrence, and it owns one or more markets. Every automated occurrence has its own event: one per hourly crypto symbol and window, one per Forex/CFD instrument, period and window, and one per economic release. Each catalog entry reports `grouping`, `seriesKey` and `marketCount`.

`grouping` is `None`, `Independent` or `MutuallyExclusive`. `None` is a plain container whose markets are surfaced individually; this covers every automated single-question event and the retained legacy container events. `Independent` groups unrelated questions of one topic. `MutuallyExclusive` groups answers where exactly one market resolves `yes`, which is what an economic release publishes. A client renders a grouped card only when `grouping` is not `None` **and** more than one market is visible, so a grouped event with one remaining market still reads as that market.

`seriesKey` names the recurring family the occurrence belongs to — `crypto-hourly:BTC-USDT`, `automatic:1h:EUR-USD`, `econ:forexfactory:US:cpi-y-y`. Because every occurrence owns its own event, this key is the only way to relate one window or release to the previous ones.

`GET /api/events/{eventId}` returns one event with `id`, `categoryId`, `slug`, `title`, `description`, `imageUrl`, `startsAt`, `grouping`, `seriesKey` and `markets`. Each entry of `markets` is the same market object the `/api/markets` routes return, so a client has one market shape everywhere. Draft markets are excluded, markets are ordered by close time and then slug, and an unknown event is `404`.

For a binary `ManualBinary`, `PriceDirection` or `EconomicRelease` market, outcome `bestAsk` includes executable implied liquidity from the best opposite participant bid: `10_000 − oppositeBid` atoms. This does not make Qanta the seller; the matching engine can mint one fully backed complete set from the two participant BUY orders.

`GET /book` is the reconnect/event recovery snapshot and sends `Cache-Control: no-store`. It returns:

- current `bookVersion`;
- up to 20 aggregated native bid and ask levels per outcome;
- the latest 50 immutable fill legs ordered by `createdAt`, `matchSequence`, `executionIndex`, then ID.

Each recent fill leg includes `kind` (`Trade` or `CompleteSetMint`) and `executionGroupId`. A binary complete-set execution has two `CompleteSetMint` legs with the same group ID. The raw book keeps opposite bids on their authored outcome; clients may derive the same implied ask used by the matcher.

Price history is derived only from this exchange's immutable fills, never generated or imported from another prediction market. The server chooses a bounded bucket size and returns per-outcome OHLC, traded notional, trade count, a baseline, `asOf`, and a truncation flag. Queries read at most 50,000 source fills and return at most 500 points per outcome. Empty buckets carry the last known price with zero volume/trades so low-liquidity markets remain readable without fabricating executions. This bounded PostgreSQL contract does not require ClickHouse for the current MVP.

Reference history is distinct from contract-price history. For a published Twelve Data market it returns complete server-persisted underlying OHLC candles in `points` and, separately, display-only last-price samples in `ticks` for the market's configured symbol. `from` and `to` form a UTC half-open range, at most 400 days; candle `points` are capped at 2,000 and `ticks` at 3,600. Responses use `Cache-Control: no-store`. The candles may originate from WebSocket aggregation or REST recovery and are not final-resolution confirmations. `ticks` are the same coalesced last-price series the live relay publishes: they carry `{ at, price }` only, never invent an in-progress OHLC candle, are retained for 26 hours, and are never strike, recovery, or resolution evidence. Ticks older than that retention window are not returned even if prune lagged. A range of two hours or less selects at most 3,600 newest raw ticks; longer ranges downsample after the retention clip. A missing `ticks` field is an empty list. The browser never receives provider credentials and never calls Twelve Data directly.

## Authentication and account

- `GET /api/auth/csrf`
- `POST /api/auth/register`
- `POST /api/auth/login`
- `GET /api/auth/google/start?returnUrl={local-path}&source={login|register}`
- `GET /api/auth/google/callback` — provider callback; not called directly by clients
- `GET /api/auth/google/complete` — internal completion endpoint
- `POST /api/auth/logout`
- `GET /api/auth/me`
- `GET /api/account/wallet`
- `GET /api/account/portfolio`
- `GET /api/account/orders?status={status}&take={1..200}`
- `GET /api/account/fills?take={1..200}`
- `GET /api/account/ledger?take={1..200}`
- `PUT /api/account/profile`
- `POST /api/account/avatar` (`multipart/form-data`, field `file`, JPEG/PNG/WebP/GIF, at most 5 MiB)

Google authentication uses the server-side authorization-code flow. The browser starts at `/api/auth/google/start`; Google returns to `/api/auth/google/callback`, and the authentication handler continues through `/api/auth/google/complete`. A provider subject that is already mapped signs in to its existing local account; an unmapped provider subject creates a new local user, wallet and welcome grant, then signs in. Both outcomes issue the same `prediction_market_session` cookie as password login and redirect to the local destination. The `source` value is stored in protected state and selects only whether a safe OAuth error returns to `/login` or `/register`; it never changes account resolution or creation. Missing or unknown source defaults to `login`. The completion request is bound to the protected provider state with a per-flow identifier. `returnUrl` is stored inside that protected state, may only be a local relative path, and defaults to `/portfolio`; absolute, protocol-relative and cross-origin return URLs are never accepted.

Google identity is resolved only by the provider's stable subject identifier, never by email. Because password-registration email is not verified, a password account and a Google account may safely coexist with the same displayed email as separate users, wallets and grants. They are not auto-linked; authenticated account linking is a separate future flow.

OAuth failures redirect to the originating login or registration page with one allowlisted `oauth_error` code; raw provider errors are not exposed:

- `google_not_configured` — Google credentials or the canonical public URL are unavailable;
- `oauth_failed` — the provider flow, state validation or callback failed;
- `google_account_not_found` — a short-lived compatibility response for a pre-universal cached login flow that did not permit account creation;
- `email_not_verified` — Google did not provide a verified email;
- `account_blocked` — the resolved local account is blocked;
- `admin_link_forbidden` — public Google sign-in is unavailable for administrator accounts;
- `registration_unavailable` — the welcome-grant treasury cannot fund a new account right now.

Public profiles never expose email, wallet balance, orders, fills, ledger entries, or open positions.

The first successful registration receives exactly one welcome grant of `10_000 VUSD` (`100_000_000` atoms). Its ledger journal has a stable per-user idempotency key, so retries cannot create a second grant. Wallet and authenticated-user responses expose canonical atom balances plus derived `availableVusd` and `reservedVusd` values.

The current list contract is intentionally bounded, not paginated: orders, fills and ledger accept `take` up to 200. Portfolio returns only positions with positive current quantity; a separate completed-position and fee-history contract remains future work.

## Trading commands

`POST /api/orders` accepts:

```json
{
  "marketId": "00000000-0000-0000-0000-000000000000",
  "outcomeId": "00000000-0000-0000-0000-000000000000",
  "side": "Buy",
  "timeInForce": "GoodTillCancelled",
  "limitPriceAtoms": 5700,
  "quantity": 10,
  "clientOrderId": "00000000-0000-0000-0000-000000000000"
}
```

- Side is `Buy` or `Sell`.
- Time in force is `GoodTillCancelled` or `ImmediateOrCancel`.
- Price is constrained to the inclusive range `100..9900` atoms (`0.01..0.99 VUSD`). The same bounds are enforced by the domain boundary and PostgreSQL constraints for orders and fills.
- `(accountId, clientOrderId)` is idempotent. A replay must have the same market, outcome, side, TIF, source, price and quantity; otherwise it is rejected.
- BUY reserves available VUSD atoms; SELL reserves owned free position quantity. Naked shorting is rejected.
- A non-MarketMaker order may have at most `25 VUSD` (`250_000` atoms) of limit-price notional. Validation happens before funds or positions are reserved.
- Direct BUY/SELL matching uses price-time priority and executes at the resting order's price.
- Self-trade prevention applies before execution and its result is stable on idempotent replay.

For binary `ManualBinary`, `PriceDirection` and `EconomicRelease` markets, a participant BUY can match either a direct SELL on the same outcome or a participant BUY on the opposite outcome. A complementary match is eligible when both BUY limits sum to at least `10_000` atoms. The resting buyer pays its authored price, the later taker pays the complement, and any excess in the submitted limit is released to the taker. Both positions, collateral, supply, balanced journals and linked fill legs are committed together.

`DELETE /api/orders/{orderId}` cancels an owned open/partially-filled order and releases only its remaining hold. Market-close automation and admin close use the same hold-release accounting path but record the terminal status as `Expired`; explicit user cancellation remains `Cancelled`.

## Automation, resolution and settlement

The hourly worker owns the exact BTC/USDT and ETH/USDT UTC-window lifecycle. A market is created during a short grace after the current hour starts. The strike is the opening price of the in-progress one-hour Binance Spot kline, stored as `strikePrice`. `closesAt` is the observation end; `tradingClosesAt` is the 70% betting cutoff. The market remains `Open` (and therefore on home discovery) until observation end. A separate generic lifecycle cycle handles non-hourly scheduled markets: it opens due markets, transitions due markets through closing, expires open order remainders, releases holds, and closes only after no active orders remain. It is bounded and isolates a failed market from the rest of the cycle.

The economic-calendar worker owns automated `EconomicRelease` markets. The process default is `EconomicCalendar:Enabled=false`. Compose interpolates `ECONOMIC_CALENDAR_ENABLED` and defaults that variable to `true` when it is unset, then points the Worker at the live ForexFactoryScrapper service. Set `ECONOMIC_CALENDAR_ENABLED=false` in `.env` to pause discovery and resolution. Compose pins `EconomicCalendar:Mode` to `ForexFactory`. It reads that host one calendar day at a time, keeps only high-impact releases whose currency maps to `US`, `EU`, `JP`, `GB`, `CN`, `CA`, `AU` or `CH`, and stores each release with both the raw provider string and the normalised number for forecast, previous and actual. A release without a numeric forecast and previous is stored and never receives markets. For an eligible release it publishes one event with three binary variant markets, assigns the initial probability of each variant once from the classified event type and the sign of `forecast − previous`, and freezes the previous value. `closesAt` is `publishTime − 5 minutes`; `expectedResolutionAt` is `publishTime`. The full behavior contract is `docs/economic-calendar-contract.md`.

Economic-release resolution accepts an actual value only from two confirmations that agree on release identity, publish time, actual and previous. The direction compares the actual with the previous value frozen at market creation, never with the forecast, and a difference smaller than the configured epsilon resolves to `Unchanged`. Exactly one variant market resolves `yes` and the other two resolve `no`. Resolution method is `EconomicRelease`, or `MockEconomicRelease` for an explicitly mock market. A missing, non-numeric or disagreeing actual keeps the release on retry indefinitely and never becomes an automatic void; past `publishTime + 10 minutes` it is additionally reported as stalled.

Hourly resolution accepts only two matching final Binance Spot candles for the exact configured window and provider identity. Period-start capture accepts two klines whose window identity and `open` match, even if the still-forming `close` differs. The winner is `UP` when the candle close is strictly above the captured strike, and `NOT_UP` when the close is lower or equal. Provider failure or mismatch remains retryable and never causes an automatic void.

Twelve Data resolution separately requires the latest two adjacent non-empty full-window REST observations, retrieved at least `TwelveData:StabilityDelaySeconds` apart, to have the same ordered exact UTC 15-minute timestamp/OHLC fingerprint. The accepted aggregate and final price come from the confirming REST observation, and the bounded pair survives a Worker restart. Persisted WebSocket or REST-recovery quote candles remain immutable chart evidence; their OHLC does not have to equal the final REST observations and a conflict is never rewritten. An empty, missing, malformed, changed, timed-out, or quota-blocked observation remains retryable and cannot select a winner.

Manual resolution is a two-person flow:

1. `POST /api/admin/markets/{marketId}/resolution-preview` creates a proposed winner or equal void payout with evidence/source and records the proposing admin.
2. `POST /api/admin/resolutions/{resolutionId}/confirm` requires a different authenticated admin. The proposing admin receives `409 second_admin_required` if attempting self-confirmation.

Settlement requires a confirmed resolution and cannot execute until at least five minutes after the applicable proposal/confirmation boundary. During that window an authenticated participant with a positive close-position may submit one bonded dispute per event. A pending or accepted dispute and its open resolution incident block payout. Rejected disputes forfeit the bond to Treasury; accepted disputes release it and require a new two-admin correction or reaffirmation before settlement can resume.

User dispute routes:

- `GET /api/markets/{marketId}/dispute-eligibility`
- `POST /api/markets/{marketId}/disputes`
- `GET /api/account/disputes`

Admin dispute routes:

- `GET /api/admin/disputes`
- `POST /api/admin/disputes/{disputeId}/accept`
- `POST /api/admin/disputes/{disputeId}/reject`

Resolution correction routes:

- `GET /api/admin/resolution-incidents`
- `GET /api/admin/resolution-corrections`
- `POST /api/admin/markets/{marketId}/resolution-corrections/preview`
- `POST /api/admin/resolution-corrections/{correctionId}/confirm`
- `POST /api/admin/resolution-corrections/{correctionId}/reject`

Corrections are append-only and confirmation requires an administrator other than the proposer. Before settlement, a confirmed correction becomes the active payout vector and starts a new five-minute challenge window. After a terminal settlement, confirmation atomically pays only the additional positive entitlement from the Treasury; previously credited balances are never clawed back. Insufficient Treasury balance leaves the correction proposed and makes no partial payment.

## Admin API

All routes below require the `Admin` role. Mutations also require CSRF.

- CRUD commands: `POST|PUT /api/admin/categories`, `POST|PUT /api/admin/events`, `POST /api/admin/markets`
- Media: `POST /api/admin/events/{eventId}/image` (`multipart/form-data`, field `file`, JPEG/PNG/WebP/GIF, at most 5 MiB)
- Lifecycle: `POST /api/admin/markets/{marketId}/lifecycle/{schedule|open|suspend|resume|close}`
- Resolution: preview and second-admin confirmation described above
- Reconciliation: `GET /api/admin/markets/{marketId}/reconciliation`
- Platform safe-stop: `GET /api/admin/platform-safety`, `POST /api/admin/platform-safety/recover`
- Future market maker controls: eligible accounts, per-market config, state and kill switch under `/api/admin/market-maker` and `/api/admin/markets/{marketId}/market-maker`
- Read models: `/api/admin/dashboard`, `/events`, `/markets/{marketId}/monitor`, `/resolutions/pending`, `/users`, `/jobs`, `/audit`, `/economic-calendar`
- Admin event read models additionally report `grouping` and `seriesKey` per event
- User access: `POST /api/admin/users/{userId}/block|unblock`

The admin jobs snapshot carries a `reference-quotes` row and, when the subscription is degraded, the dashboard gains a `reference-quotes` queue. Both are derived from the Worker's mirrored `reference_subscription_health` row: `healthy` when every allowlisted symbol streams, `warning` when some fell back to REST or the Worker has not reported yet, and `failed` when there is no session or the Worker has not refreshed a connected snapshot for more than three minutes. A healthy acknowledged session refreshes this lease at most once per minute on valid provider traffic; shutdown attempts a bounded disconnected write. Both stay `healthy` while the API's non-secret `ReferenceQuotes:Enabled` observability mirror is false. Container deployment derives that mirror from the same `FOREX_AUTOMATION_ENABLED` value that controls the Worker; the API never receives the Twelve Data credential. Provider failure reasons are redacted before persistence.

Manual resolution is refused for an `EconomicRelease` market: both the preview and the confirmation return `409 economic_release_group_resolution_required`, because a release resolves its three variant markets in one transaction so exactly one of them pays out.
`GET /api/admin/resolutions/pending` therefore excludes economic-release variants: they remain visible in the calendar and market monitoring read models, but the manual workspace never offers an impossible single-variant preview.
The per-market lifecycle route likewise returns `409 economic_release_group_lifecycle_required` for `schedule`, `open`, `suspend`, `resume` and `close`; changing order acceptance or status on one variant would split the release. This is fail-closed containment, not a group operator workflow: production activation still requires an atomic three-market lifecycle command for interventions such as suspension after provider schedule drift.
Generic `POST /api/admin/markets` returns `409 economic_release_automation_only` when its requested template is `EconomicRelease`. Only the calendar automation may create this template, together with its release row, event, three variants and links; the generic endpoint must never create an orphan single variant.

The admin `economic-calendar` job is `paused` while `EconomicCalendar:Enabled` is false. Compose defaults the flag to true against the live scraper unless `.env` sets `ECONOMIC_CALENDAR_ENABLED=false`, so the job is `warning` until the configured provider has completed the current weekly sync epoch, and remains `warning` for sync errors, retry attempts or stalled releases. The Worker does not wait for the scraper to become healthy; a down feed retries on the next tick. It is `healthy` only after a current successful sync with no such issues; its last-run timestamp comes from the provider sync state.

Manual lifecycle and user block/unblock mutations require a JSON body such as:

```json
{ "reason": "Источник проверен оператором" }
```

`GET /api/admin/economic-calendar?status={ReleaseStatus}&limit={1..500}` returns the calendar automation state: one `sync` entry per provider with the completed weekly epoch and last error, and `releases` ordered by publication time descending. Each release carries provider identity, event name, country, currency, classified event type, publish time, the raw and normalised forecast/previous/actual, the separately recorded observed previous value, status (`Discovered`, `MarketsCreated`, `AwaitingActual`, `Stalled`, `Resolved`), the realised `result` (`Up`, `Down`, `Unchanged`), the applied epsilon, the skip reason when it never received markets, `providerDriftNote` when the source later disagreed with the frozen basis, retry accounting, both confirmation URLs, and its three variant markets. An unknown status returns `400 unknown_release_status`.

The reason must be meaningful and 5–500 characters. Their audit records contain authenticated actor, entity, action, reason, before/after and timestamp. Audit/jobs/dashboard distinguish `pending`, `retrying`, `success` and `dead_letter` delivery states. This is not yet a complete WORM audit contract for every admin command.

Admin-created markets are provisioned before schedule/open: initial complete-set inventory is fully backed by market collateral. The System MM implementation is retained for a separately approved future phase, but `MarketMaker:Enabled` defaults to `false`. Enabling a per-market config while the runtime is off returns `409 market_maker_runtime_disabled`.

While the runtime is off, the worker still scans for stale active MarketMaker orders. Detection suspends the affected market, cancels active orders, activates the MM kill switch/error state, and writes lifecycle plus critical-incident events. The order command path also suspends and rejects immediately if such stale liquidity is present, so it cannot cross a participant order.

## Realtime

SignalR is exposed at `/hubs/market`.

- `JoinMarket(marketId)` / `LeaveMarket(marketId)` manage public market groups.
- `marketEvent` carries a sequenced public envelope.
- `JoinReferenceSymbol(symbol)` / `LeaveReferenceSymbol(symbol)` manage public live-reference groups for the exact `EUR-USD` and `XAU-USD` allowlist.
- `referencePriceEvent` carries an unsequenced transient `{ provider: "twelvedata", symbol, at, price }` tick. `at` is the provider tick's UTC timestamp and `price` is a positive JSON number. The backend accepts only timestamps from two minutes before through five seconds after receive time and rechecks freshness before broadcast. Clients validate the provider/symbol, accept at most five seconds of future clock skew, reject 30-second-old ticks, and rejoin after reconnect. Persisted reference history is authoritative for completed chart OHLC candles in `points` and for replay of the last-price line from `ticks`; final resolution uses the separate delayed REST confirmation contract. Live ticks continue the same last-price line as those candle closes and persisted display ticks: the trace carries no OHLC fields, yields to a persisted candle with the same start timestamp, and is never rendered as a candle.
- Authenticated connections are automatically placed in the private group derived from their cookie claim; there is no client-supplied user-group method.
- `privateEvent` carries user-specific order/portfolio notifications.
- Non-order public/private payloads use the common web JSON profile and camelCase fields. Trade events preserve fill grouping and execution order.

Durable outbox delivery is at least once. Clients deduplicate those events by `sequence`, use `bookVersion` for book freshness, and reload HTTP snapshots after a gap or reconnect. Live-reference delivery is instead best-effort and latest-wins: it is coalesced to at most one tick per second per symbol and has no SignalR sequence. Reconnect and reload recovery come from persisted HTTP history: completed OHLC `points` plus the display-only `ticks` that replay the last-price line. The Forex chart refetches that history when the SignalR hub reconnects. Persisted `ticks` are not labeled as a provisional live price.

The durable outbox retries in sequence. A retryable failure temporarily stops later delivery to preserve order. At `Realtime:OutboxMaxAttempts` (default 5), the row remains unprocessed with `Attempts` and `LastError` as a dead letter, is skipped by later batches, and no longer poisons subsequent events.

## Health and operational boundary

- `GET /health/live`
- `GET /health/ready`

`Seed:Enabled=false` is a strict no-op. An operator using it must provision treasury, system collateral account, an active admin and the required catalog externally, or also disable hourly automation.

The Compose profile is a local single-node demo bound to loopback. TLS termination, durable backups, HA, WORM audit storage and real-money compliance are explicitly outside the current MVP implementation. Bonded disputes and the persisted reconciliation safe-stop are implemented in the application and PostgreSQL schema.
