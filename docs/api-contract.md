# HTTP and realtime contract (MVP)

## Client operations admin

The broker-style admin surface, `/api/admin/clients/*` DTOs, filters, pagination, KYC, support, sessions, risk rules and reporting definitions are specified in [Admin Panel contract](admin-panel-contract.md). Existing `/api/admin/users` remains backward compatible. All new administrative reads require Admin and are `no-store`; mutations also require CSRF. Payment records are requests only: provider execution and ledger mutations remain unavailable pending separately agreed financial rules. User-owned document/support APIs use `/api/account/verification` and `/api/account/support` with ownership checks.

`position_movements.RealizedPnlAtoms` is nullable for old history and populated atomically by new sell/settlement paths. Reports never present incomplete historical P/L as a complete total. Authentication now persists session/login observations; old cookies are adopted on first validation without fabricating previous activity.

The running API is rooted at `/api`. JSON uses camelCase, timestamps are ISO-8601 UTC, enums are serialized as strings, identifiers are GUIDs, and canonical economic values are integer atoms. `10_000` atoms equals `1 VUSD` and is the payout of one winning token. Derived `...Vusd` fields use this exact conversion and are never a separate balance.

VUSD is a virtual balance with no cash value: it cannot be purchased, withdrawn, exchanged, or automatically converted to money or cryptocurrency. Cookie-authenticated mutations require the antiforgery token returned by `GET /api/auth/csrf` (client surface) or `GET /api/admin/auth/csrf` (administrator surface, every `/api/admin/*` route) in the `X-CSRF-TOKEN` header. Each token is bound to the identity of its own cookie.

For endpoints marked `RequireAntiforgery()`, an endpoint filter rejects missing, invalid or wrong-identity token validation before invoking JSON command handlers (`400 csrf_validation_failed`). A new token is needed after signing in or changing identity. Metadata alone is insufficient: ASP.NET's middleware records its verdict but does not itself stop request execution, as described in [Microsoft's antiforgery documentation](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0). Web and admin localize this error. Authentication/authorization still run first (`401`/`403`).

## Automatic trading extension

The opt-in [Automatic trading contract](automatic-market-making-contract.md) adds `tradingMode` (`ClassicMm`, `P2POnly`, `Automatic`), `minimumOrderAtoms`, `maximumOrderAtoms` and `priceTickAtoms` to public market snapshots. Unconfigured markets retain the legacy 25 VUSD maximum. The fee view additionally carries `feeModel` (`ProbabilityWeighted` or `ExecutedNotional`) and `tradingFeeRate`; see [fee snapshots and previews](trading-fees-contract.md). `FillOrKill` is an atomic all-or-nothing time-in-force. A submitted price must obey the configured tick and order notional limits. New simple-fee orders retain their fee policy across later settings/mode changes.

Automatic snapshots with persisted LMSR state include nullable `smartMmQuote: { yesOutcomeId, noOutcomeId, yesMarginalPriceAtoms, noMarginalPriceAtoms, updatedAt }`. Marginal prices sum to 10,000 atoms; `updatedAt` is UTC. This indicative curve snapshot is separate from actual order-book depth and trade prices and remains visible when Smart execution is paused. It is null outside Automatic or before a state exists.

## Automatic Market Making administration

All routes below require platform `platform.market-making` permission, return `Cache-Control: no-store`, and use UTC ISO timestamps and integer atoms. Writes additionally require active SUPER_ADMIN and CSRF; the same administrator may approve explicit funding. These routes extend the existing Market Making page.

- `GET /api/admin/automatic-market-making` returns `{ revision, runtimeEnabled, canManage, defaults, centralCeilings, profiles, categories, markets, updatedAt }`. `centralCeilings` is nullable when no central profile was saved; categories include `inheritedOverrides` from existing category limits. `profiles` contain `{ scope, scopeId, revision, overrides, effective }`; scopes are `Global`, `Category`, `Market`. Each market includes identity/title/category/event, lifecycle/tradeability status, mode, Smart status, effective settings, quote/risk/scenario/capital/P&L/fee/volume metrics and blockers. `fundedCapitalAtoms` reports cumulative allocated funding; `hasOpenMmPositions` prevents editing an in-use LMSR parameter.
- `PUT /api/admin/automatic-market-making` accepts `{ expectedRevision, scope, scopeId, overrides, confirmActivation, reason }`. Global has null `scopeId`; other scopes name an existing category/market. Overrides replace the saved override map for that scope; omitted/null fields inherit. Unknown keys/types/ranges are rejected. Mode values are `ClassicMm`, `P2POnly`, `Automatic`; booleans are JSON booleans and rates are fractions. Any effective change that leaves Automatic enabled requires explicit confirmation, including activation and risk increases. Preparation with the runtime flag OFF is permitted but cannot execute or fund. The response is the full committed snapshot. An exclusive safety gate and expected revision serialize writes; audit/outbox are atomic.
- `POST /api/admin/automatic-market-making/markets/{marketId}/fund` accepts `{ expectedRevision, operationId, capitalAtoms, maxLossAtoms, completeSets, reason }`. Capital is the total approved funding, completeSets is an additional fully backed mint. It requires the Automatic mode, enabled runtime, tradeable binary market, available Treasury, positive authorized budget and aggregate headroom. The operation UUID is stable across retries; an exact replay returns the current snapshot without minting/transferring again. Conflicting replay is rejected. A pending Classic approval is preserved and blocks new funding.
- `GET /api/admin/automatic-market-making/history?marketId={guid}&source=P2P|SmartMM|None&offset=0&limit=50` returns `{ items, total, offset, limit }`; limit is 1–200. Items include order/account/fill/outcome identity, nullable `userId`, `outcomeLabel`, side, quantity, price/notional/fee atoms, before/after YES quote/risk, reason, Smart state and creation time. `None` records explain an unfilled/refused remainder. History is append-only.

Stable conflict codes include `automatic_settings_invalid`, `automatic_settings_revision_conflict`, `automatic_scope_not_found`, `automatic_activation_confirmation_required`, `automatic_binary_market_required`, `automatic_lmsr_state_in_use`, `automatic_runtime_disabled`, `automatic_mode_required`, `automatic_market_not_tradeable`, `automatic_funding_invalid`, `automatic_funding_idempotency_conflict`, `automatic_pending_capital_proposal`, `automatic_capital_limit`, `automatic_history_filter_invalid`, `automatic_order_limits_invalid`, plus the existing capital/safe-stop errors. An error never partially commits economic state. Resolution/settlement routes and their confirmation rules are unchanged.

## Public catalog and market data

The catalog is shared by every white label, and each white label shows only what its Trading Settings allow (ADR 0004). `GET /api/catalog/categories`, `GET /api/catalog/events`, `GET /api/home` and `GET /api/markets` omit hidden categories and events for the requested white label (`X-Premarex-White-Label`). A market or event reached by its ID stays readable, so a holder can always find and exit a position.

Public web indexing, canonical domains, sitemap behavior and search-operator setup are documented in [Search discovery](search-discovery.md). These web routes do not change the API payloads below.

- `GET /api` — gateway index JSON; it must not 301 to another host or port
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
- `GET /api/profiles/{handle}/equity` — public score history for the profile chart
- `GET /api/media/{objectName}`
- `GET /api/whitelabels/{slug}` — one served brand
- `GET /api/whitelabels/{slug}/theme.css?mode=dark|light` — that brand's palette as a stylesheet
- `GET /api/whitelabels/preview/{whiteLabelId}` — one brand by identifier, in any status unless an operator switched it off the site, with full palettes

The two slug-addressed white-label reads serve only an `Active` tenant; a draft or suspended brand is `404`, so a guessed slug cannot reveal an unpublished one. `GET /api/whitelabels/preview/{whiteLabelId}` is the exception and serves any status: the unguessable identifier is a preview capability handed to whoever built the brand, so that response deliberately carries no owner, host or fallback flag. `GET /api/whitelabels/{slug}` returns branding plus one `colorSchemes` entry per stored mode, each carrying the `cssUrl` for the route above. The stylesheet route answers `text/css; charset=utf-8` with a single `:root[data-theme="dark"]` or `:root[data-theme="light"]` rule, `Cache-Control: public, max-age=60` and an `ETag` derived from the scheme's own `updatedAt`, so `If-None-Match` yields `304`. An absent `mode` serves `dark`, matching the site default; an unparsable one is `400 unknown_colorscheme_mode`, and a mode the tenant has no palette for is `404`. The full contract, including the token-to-variable mapping, is `docs/white-label-contract.md`.

Public market details contain authored rules, template and lifecycle status, open/close/trading-close/resolution timestamps, source metadata, the frozen `strikePrice` for automated price-direction markets, outcomes, best bid/ask/last price, volume/trader/liquidity aggregates, recent fills, and public resolution evidence. Every market summary also carries `volume24hAtoms` — gross atoms of fills executed in the 24 hours before the read (a fill exactly 24 hours old is excluded) — and `priceChangeSince`, the later of `opensAt` and 24 hours before the read, or `null` before the market opens. Each outcome reports `priceChangeAtoms`: its last traded price minus the reference price at `priceChangeSince` (the last trade at or before that instant, else the initial probability in atoms), or `null` when the outcome has not traded since then. Quotes without a trade never change it. All markets of one response share one read instant. Draft markets are never public. The web application uses the GUID route as its canonical trading URL.

`template` is one of `ManualBinary`, `PriceDirection`, `MutuallyExclusive`, `EconomicRelease`, `NaturalEarthquake`, `NaturalWeather` or `FootballMatch`. An `EconomicRelease` market is one automated economic-calendar variant: `sourceProvider` is `forexfactory` or `mock`, `sourceSymbol` is the provider's release identifier, `sourceInterval` is `release`, `closesAt` is five minutes before publication, and `expectedResolutionAt` is the publication instant. One release publishes three such markets (`Increase`, `Decrease`, `Unchanged`) under one event; the variant is carried by the market slug suffix and by its authored title and rules. `strikePrice` stays null for them, because their frozen basis is the previous published value rather than a price.

`NaturalEarthquake` and `NaturalWeather` are the two automated natural-market families, both in the `natural` category. For `NaturalEarthquake`, `sourceProvider` is `usgs` or `mock`, `sourceSymbol` is `{country}-{yyyyMM}`, `sourceInterval` is `month`, `tradingClosesAt` is null because the month trades to its own end, `closesAt` is the first instant of the next month, and `expectedResolutionAt` is that instant plus the configured settlement delay. For `NaturalWeather`, `sourceProvider` is `openmeteo` or `mock`, `sourceSymbol` is `{city}-{yyyyMMdd}`, `sourceInterval` is `day`, `tradingClosesAt` is shortly before the local target day starts, `closesAt` is the end of that local day, and `expectedResolutionAt` is `closesAt` plus the configured settlement delay. One occurrence publishes exactly two binary markets under one event, and `strikePrice` stays null for both families. The full behavior contract is `docs/natural-market-contract.md`.

`FootballMatch` is one automated football match-winner variant in the `sports` category. `sourceProvider` is `oddsapi` or `mock`, `sourceSymbol` is the Odds API external event id (at most 32 alphanumeric characters), `sourceInterval` is `match`, `tradingClosesAt` is five minutes before kickoff, `closesAt` is kickoff, and `expectedResolutionAt` is kickoff plus the configured observation delay (default two hours). One fixture publishes three such markets (`Home`, `Draw`, `Away`) under one `MutuallyExclusive` event. `strikePrice` stays null. The full behavior contract is `docs/football-odds-market-contract.md`.

A natural market carries its structured facts so a client localises its own copy instead of parsing the authored Russian title. Exactly one of `naturalEarthquake` or `naturalWeather` is present, and both are absent on every other template. `naturalEarthquake` reports only the facts of its own question:

| Field | Type | Notes |
| --- | --- | --- |
| `kind` | `MaximumMagnitude` \| `EarthquakeCount` | which question this market asks |
| `countryCode`, `countryNameEn`, `countryNameRu` | string | ISO-3166 alpha-2 and both display names |
| `countryLocativeRu` | string | the complete Russian «в …»/«на …» phrase, so a client never inflects the country name |
| `periodStart`, `periodEnd` | UTC ISO-8601 | the traded month, half-open `[start, end)` |
| `threshold` | integer | the frozen magnitude or event count the market resolves at or above |
| `minimumMagnitude` | decimal | the catalogue magnitude filter both history and settlement used |
| `rawProbabilityBps`, `baseProbabilityBps` | integer basis points | the measured share of history months and the same value clamped to `500..9500`; `baseProbabilityBps` is the published initial `yes` probability |
| `thresholdSource` | `History` \| `LastKnownGood` \| `Default` | how the threshold was derived |
| `historyMonths` | integer | completed calendar months behind the threshold |
| `geoVersion` | string | the boundary dataset that decides which epicentres belong to the country |
| `conditionMetAt` | UTC ISO-8601, nullable | when a `yes` answer became determined; **not** a settlement, the market keeps trading |
| `observedMaximumMagnitude` | decimal, nullable | the confirmed period maximum; null before resolution |
| `observedCount` | integer, nullable | the confirmed period count; null before resolution |
| `result` | boolean, nullable | this market's realised answer; null before resolution |

Both observed values are reported on both kinds, because one confirmed reading of the period decides both questions. `naturalWeather` reports:

| Field | Type | Notes |
| --- | --- | --- |
| `kind` | `MaximumTemperature` \| `MinimumTemperature` | which question this market asks |
| `cityCode`, `cityNameEn`, `cityNameRu` | string | the frozen city identity |
| `cityLocativeRu` | string | the complete Russian «в …» phrase, so a client never inflects the city name |
| `countryCode`, `countryNameEn`, `countryNameRu` | string | the city's country, for display only |
| `targetDate` | `yyyy-MM-dd` | a plain calendar date in the city's zone, not a timestamp |
| `timeZoneId` | IANA string | the zone that defines the local day |
| `localDayStart`, `localDayEnd` | UTC ISO-8601 | the observed local day, half-open `[start, end)`; never inferred from the betting boundary |
| `thresholdCelsius` | integer | the rounded, frozen threshold, in °C |
| `forecastCelsius` | decimal | the unrounded forecast the threshold was rounded from |
| `rawProbabilityBps`, `baseProbabilityBps` | integer basis points | the ensemble share and the same value clamped to `500..9500` |
| `probabilitySource` | `Ensemble` \| `Fallback` | `Fallback` means no ensemble evidence backs the published probability |
| `fallbackReason` | `None` \| `EnsembleUnavailable` \| `EnsembleInsufficientMembers` | `None` on an ensemble probability; a stable code so a client can localise it |
| `fallbackDetail` | string, nullable | the provider diagnostic behind a fallback; English prose, never localised and never a contract value |
| `ensembleMembers` | integer | valid members counted, `0` for a fallback |
| `ensembleModel` | string | the frozen ensemble model identifier |
| `actualCelsius` | decimal, nullable | the **unrounded** settlement reading; null before resolution |
| `result` | boolean, nullable | this market's realised answer; null before resolution |

A maximum market resolves `yes` when `actualCelsius >= thresholdCelsius`, and a minimum market when `actualCelsius <= thresholdCelsius`. The actual is never rounded before that comparison, so `33.9` against a threshold of `34` is `no`.

A football market carries its structured facts on `footballMatch`. The field is present only for `FootballMatch` and is absent on every other template. `footballMatch` reports:

| Field | Type | Notes |
| --- | --- | --- |
| `variant` | `Home` \| `Draw` \| `Away` | which match-winner question this market asks |
| `sportKey` | string | Odds API sport key, always `soccer_…` |
| `leagueTitleEn`, `leagueTitleRu` | string | both display names of the frozen league |
| `homeTeam`, `awayTeam` | string | frozen team names |
| `commenceTime` | UTC ISO-8601 | frozen kickoff |
| `externalEventId` | string | Odds API fixture id, at most 32 alphanumeric characters |
| `probabilitySource` | `ConsensusOdds` \| `Fallback` | `Fallback` is the documented 40/20/40 split |
| `homeScore`, `awayScore` | integer, nullable | confirmed regular-time scores; null before resolution |
| `result` | `Home` \| `Draw` \| `Away`, nullable | the realised winner; null before resolution |

HOME wins when `homeScore > awayScore`, DRAW when the scores are equal, AWAY otherwise. Extra time and penalties are ignored.

The public event catalog includes up to 500 events that own a scheduled, active, or resolution-pending market plus the 100 newest events. This keeps long-lived day/month/year markets discoverable even after newer event rows are created.

Public discovery uses one card grid for standalone markets and grouped events: as many columns of at least 380px as fit (three on a desktop shell, one at phone widths). Above the grid a sticky toolbar holds the category chips, the search field and the sort select on every screen width — there is no separate filter drawer. Choosing Nature adds a second row with the natural family chips (Weather / Earthquakes); a city or country select appears whenever structured market facts provide locations. Changing the category or family resets the location filter. Chip counts represent visible cards before search and location filtering; the result count reflects all active filters. Sorting preserves the catalogue order by default, or orders whole cards by combined trading volume or earliest trading-close time. Group questions remain together unless the search matches only a subset. The shared home component applies this behaviour to white-label pages and both live and mock adapters.

Home cards never infer the market clock from lifecycle status alone. A countdown chip and the hourly timeline are derived from `status`, `opensAt`, `tradingClosesAt` and `closesAt` through the shared `marketPhase` helper (`apps/web/lib/market-trading.ts`): `trading` only while orders are accepted, `observation` between the betting cutoff and `closesAt`, then `awaiting_result`; a suspended market shows no countdown. All countdowns share one browser clock that starts after hydration, so the server render and the first client render agree. The hero states only values the catalogue really provides: open markets, the earliest betting close among markets that accept orders, and the 24-hour volume summed from `volume24hAtoms` of the listed markets. A card or pulse item shows a price change only from `priceChangeAtoms`, labelled by its period: since the window opened for a market younger than a day, otherwise over 24 hours.

An hourly price-direction card shows the underlying price of the current window against the frozen `strikePrice`; equality is shown as "at the strike", which the contract resolves to `NOT_UP`. The web adapter exposes the summary's `sourceProvider`, `sourceSymbol` and `sourceInterval` as `reference`, exactly as on the market detail. Feeds start at `opensAt` without a catalogue reload and stop at `closesAt`; unmount cancels timers, streams and requests, and late replies cannot update a stopped feed. BTC-USDT and ETH-USDT come from Binance directly in the browser, as on the market page: one stream and initial history read per symbol, independent of each other's success. Failed history reads retry after 5, 10, 20 and then at most every 30 seconds; a stream reconnect refreshes history. Forex/CFD markets use `/api/markets/{id}/reference-history` plus `referencePriceEvent` ticks, against the live API only. Each card reads history initially and on reconnect, and checks for recovery every 30 seconds when fresh live ticks are absent, with at most one request in flight per card. Completed Forex candle closes are plotted at the interval end; display ticks retain their provider timestamps. A slow history read preserves ticks received while it was in flight. An empty or failed initial response shows unavailable data and remains retryable; a failed refresh preserves the last real quotes with their freshness state. A single quote shows the price without inventing a line. The contract-price history stays on the market page: summaries carry no history, and `/history` is per market and rate limited.

An event is one question occurrence, and it owns one or more markets. Every automated occurrence has its own event: one per hourly crypto symbol and window, one per Forex/CFD instrument, period and window, one per economic release, and one per football fixture. Each catalog entry reports `grouping`, `seriesKey` and `marketCount`.

`grouping` is `None`, `Independent` or `MutuallyExclusive`. `None` is a plain container whose markets are surfaced individually; this covers every automated single-question event and the retained legacy container events. `Independent` groups unrelated questions of one topic. `MutuallyExclusive` groups answers where exactly one market resolves `yes`, which is what an economic release and a football fixture publish. A client renders a grouped card only when `grouping` is not `None` **and** more than one market is visible, so a grouped event with one remaining market still reads as that market. On that card and on the event page the client shows a family-level eyebrow (not one variant's label), a short per-market label composed from structured facts — not the full market title — and Yes/No links that open that market's ticket on the quoted side. On a discovery card, a mutually exclusive event also shows one stacked bar of its Yes prices (the markets have separate books, so the shares need not sum to exactly 100), and a football fixture shows three picks — Home, Draw, Away — each opening that variant's Yes ticket; its No links stay on the event page. Discovery search also matches those short labels.

`seriesKey` names the recurring family the occurrence belongs to — `crypto-hourly:BTC-USDT`, `automatic:1h:EUR-USD`, `econ:forexfactory:US:cpi-y-y`, `natural-earthquake:usgs:JP`, `natural-weather:openmeteo:tokyo`, `football:oddsapi:soccer_germany_bundesliga`. Because every occurrence owns its own event, this key is the only way to relate one window, release, month, day or fixture to the previous ones. A natural occurrence declares `grouping` `Independent`: its two markets describe the same month or day but settle on their own evidence, so they may both resolve `yes`, both resolve `no`, or disagree.

`GET /api/events/{eventId}` returns one event with `id`, `categoryId`, `slug`, `title`, `description`, `imageUrl`, `startsAt`, `grouping`, `seriesKey` and `markets`. Each entry of `markets` is the same market object the `/api/markets` routes return, so a client has one market shape everywhere. Draft markets are excluded, markets are ordered by close time and then slug, and an unknown event is `404`.

For a binary `ManualBinary`, `PriceDirection`, `EconomicRelease`, `NaturalEarthquake`, `NaturalWeather` or `FootballMatch` market, outcome `bestAsk` includes executable implied liquidity from the best opposite participant bid: `10_000 − oppositeBid` atoms. This does not make Premarex the seller; the matching engine can mint one fully backed complete set from the two participant BUY orders.

`GET /book` is the reconnect/event recovery snapshot and sends `Cache-Control: no-store`. It returns:

- current `bookVersion`;
- up to 20 aggregated native bid and ask levels per outcome;
- the latest 50 immutable fill legs ordered by `createdAt`, `matchSequence`, `executionIndex`, then ID.

Each recent fill leg includes `kind` (`Trade` or `CompleteSetMint`) and `executionGroupId`. A binary complete-set execution has two `CompleteSetMint` legs with the same group ID. The raw book keeps opposite bids on their authored outcome. Every level includes `participantQuantity`: the subset of `quantity` eligible for participant complete-set matching (non-MM BUY orders owned by an unblocked user on a supported binary template; zero for other levels). Clients derive opposite implied asks from this quantity only. MM orders remain in native bid/ask quantity and can execute through direct matching, but cannot fund a participant complementary BUY. A missing `participantQuantity` is treated as zero during rolling deployment, never as the whole level.

Price history is derived only from this exchange's immutable fills, never generated or imported from another prediction market. The server chooses a bounded bucket size and returns per-outcome OHLC, traded notional, trade count, a baseline, `asOf`, and a truncation flag. Queries read at most 50,000 source fills and return at most 500 points per outcome. Empty buckets carry the last known price with zero volume/trades so low-liquidity markets remain readable without fabricating executions. This bounded PostgreSQL contract does not require ClickHouse for the current MVP.

Reference history is distinct from contract-price history. For a published Twelve Data market it returns complete server-persisted underlying OHLC candles in `points` and, separately, display-only last-price samples in `ticks` for the market's configured symbol. `from` and `to` form a UTC half-open range, at most 400 days; candle `points` are capped at 2,000 and `ticks` at 3,600. Responses use `Cache-Control: no-store`. The candles may originate from WebSocket aggregation or REST recovery and are not final-resolution confirmations. `ticks` are the same coalesced last-price series the live relay publishes: they carry `{ at, price }` only, never invent an in-progress OHLC candle, are retained for 26 hours, and are never strike, recovery, or resolution evidence. Ticks older than that retention window are not returned even if prune lagged. A range of two hours or less selects at most 3,600 newest raw ticks; longer ranges downsample after the retention clip. A missing `ticks` field is an empty list. The browser never receives provider credentials and never calls Twelve Data directly.

### White-label constructor

A signed-in participant may build and preview a brand; only an operator may publish one.

- `POST /api/whitelabels/drafts` — creates a `Draft` owned by the caller
- `PUT /api/whitelabels/drafts/{whiteLabelId}` — replaces an own `Draft`

Both require the `User` role, CSRF, and pass a dedicated rate-limit policy. The request carries the brand and every palette together, so one save stores the whole brand or none of it; there is no field for status, host or the fallback flag, and a draft can never begin serving a domain. An empty palette list is `400 colorscheme_palette_required`, an undefined `mode` is `400 unknown_colorscheme_mode`, a repeated `mode` is `400 colorscheme_duplicate_mode`, and the per-author bound is `409 whitelabel_draft_limit_reached`. An explicit `slug` already in use is `409 whitelabel_slug_taken`; when omitted, the slug is derived from the brand name (Cyrillic transliterated) and disambiguated automatically. A draft the caller does not own, and one an operator has already published, are both `404`: the identifier is the only capability, so a distinct answer would confirm that somebody else's brand exists at that address.

Creation serializes the draft count and insertion under the author's PostgreSQL row lock. Draft edits, operator edits/publication and palette upserts lock the brand row before reading its state and hold it until commit; an author update that loses the race to publication returns `404` and changes neither the brand nor its palettes. Logo/favicon uploads return the unchanged `{ mediaUrl }` shape with an opaque immutable content-version URL. File I/O holds no database locks; ownership/status is re-read afterwards, and publication during the upload returns `404`. Attaching that URL still requires an editable draft. Previously published URLs retain their original bytes, including legacy URLs. Lock order and mixed-version rollout constraints are in `docs/white-label-contract.md`.

## Authentication and account

- `GET /api/auth/csrf`
- `POST /api/auth/register`
- `POST /api/auth/login`
- `POST /api/auth/join`
- `GET /api/auth/google/start?returnUrl={local-path}&source={login|register}&whiteLabel={whiteLabelId}`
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
- `POST /api/whitelabels/drafts/{whiteLabelId}/media/{logo|favicon}` (`multipart/form-data`, field `file`, JPEG/PNG/WebP/GIF, at most 5 MiB; only the draft's owner)

### White-label tenancy of clients (ADR 0004)

Every client belongs to one white label. Public requests name the white label they are made on in the `X-Premarex-White-Label` header: a white-label ID on brand pages (`/white-labels/{whiteLabelId}/…`) or `platform` on the platform pages; the web adapters always send it and the web proxy overwrites a browser-supplied value. An absent header selects the platform for catalog reads and registration, and applies no session check. The header is only a selector: it chooses the catalog filter, the leaderboard and profiles, and the registration target. Authenticated data is always selected by the session, whose client belongs to exactly one white label; a session of another white label is anonymous on that request (`401` on authenticated routes) and is not destroyed.

- A person has one login account (email and credentials) and one client per white label. `POST /api/auth/register` creates a new account and its client on the requested white label. When the email already has a password account: `409 email_already_registered` if it already has a client there, otherwise `409 account_exists_join_required`.
- `POST /api/auth/login` verifies the account and signs in to its client on the requested white label. An account without a client there is `409 white_label_join_required` and no session is issued.
- `POST /api/auth/join` `{ email, password, handle?, displayName? }` adds a client on the requested white label to an existing account; the account password is the proof. It returns `201` with the same body as `/api/auth/me`, creates the client's wallet and welcome grant, and is idempotent: an existing client is signed in instead. A wrong password is `401`; a requested handle taken on that white label is `409 handle_already_registered`; when no handle is given the account's first handle is reused if free, otherwise a generated one.
- Registration, sign-in and joining are refused on a suspended or switched-off white label with `404 white_label_unavailable`; a draft brand accepts them like its pages are shown. A session of a deactivated white label is rejected on its next request.
- Handles are unique within one white label. `GET /api/leaderboard` and `GET /api/profiles/{handle}` (and `/equity`) cover the requested white label only.
- `GET /api/auth/me` additionally reports `whiteLabelId`. A password change belongs to the account and invalidates every client session of that account.
- Every new client receives the welcome grant, including a further client of an existing account. Self-trade prevention remains per client.
- Google sign-in carries the white label in its protected state (`whiteLabel` query on `start`); a verified Google identity already linked to the account may create the missing client on that white label directly. OAuth errors return to the brand's own `/login` or `/register` page; `white_label_unavailable` is added to the allowlisted codes.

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

`GET /api/profiles/{handle}/equity` is `no-store` and uses the same visibility rule as the profile: a missing, private, or blocked handle is `404`. The body is `{ handle, points: [{ at, scoreAtoms }] }`. `points` starts at account creation with `scoreAtoms` 0, then adds one point per settled or cancelled market that profile traded, ordered by settlement time and then market id. Each `scoreAtoms` value is the cumulative realized result in atoms — the same settled and cancelled positions that produce `stats.scoreAtoms` — so the last point equals that score. A settlement earlier than account creation is reported at the creation instant, after the zero baseline. Open positions and wallet balances are not part of the series. An account with no settled markets returns only the zero baseline.

The first successful registration receives exactly one welcome grant of `10_000 VUSD` (`100_000_000` atoms). Its ledger journal has a stable per-user idempotency key, so retries cannot create a second grant. Wallet and authenticated-user responses expose canonical atom balances plus derived `availableVusd` and `reservedVusd` values.

The current list contract is intentionally bounded, not paginated: orders, fills and ledger accept `take` up to 200. Portfolio returns only positions with positive current quantity; a separate completed-position and paginated-history contract remains future work. Own fills include `feeAtoms`, `appliedFeeRate`, nullable `feeProfileId` and `feeProfileRevision`; these are the owner's actual fee and immutable applied profile. Own orders include `totalFeeAtoms`, `fillCount` and a bounded latest-200 `fills` detail list with the same fee provenance. The total/count cover all of that order's executions even when the inline detail list is truncated. Legacy fills expose their actual zero fee and absent profile.

## Trading commands

A BUY order on a market hidden for the client's white label is `409 market_not_available` before the order command runs. SELL of owned inventory and cancellation remain available on a hidden market, and settlement is unaffected.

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
- BUY reserves available VUSD atoms for limit notional plus a conservative fee bound; SELL reserves owned free position quantity and receives net proceeds after its actual fee. Naked shorting is rejected. Partial execution and cancellation return unused fee holds using the persisted order reserve; legacy notional-only holds stay compatible.
- New orders recheck the domain trading predicate with the current time after account/position locks and before reservation or matching. Waiting past the betting cutoff rejects the command without creating orders, fills, holds or outbox messages.
- A non-MarketMaker order may have at most `25 VUSD` (`250_000` atoms) of limit-price notional. Validation happens before funds or positions are reserved.
- Direct BUY/SELL matching uses price-time priority and executes at the resting order's price.
- Self-trade prevention applies before execution and its result is stable on idempotent replay.

For binary `ManualBinary`, `PriceDirection`, `EconomicRelease`, `NaturalEarthquake`, `NaturalWeather` and `FootballMatch` markets, a participant BUY can match either a direct SELL on the same outcome or a participant BUY on the opposite outcome. A complementary match is eligible when both BUY limits sum to at least `10_000` atoms. The resting buyer pays its authored price, the later taker pays the complement, and any excess in the submitted limit is released to the taker. Both positions, collateral, supply, balanced journals and linked fill legs are committed together.

`DELETE /api/orders/{orderId}` cancels an owned open/partially-filled order and releases only its remaining hold. Market-close automation and admin close use the same hold-release accounting path but record the terminal status as `Expired`; explicit user cancellation remains `Cancelled`.

## Trading fees

[Trading Fees contract](trading-fees-contract.md) supersedes the historical zero-fee launch policy for future fills. Each market exposes `tradingFees: { profileId, revision, takerFeeRate, makerFeeRate }` for its effective global/category profile. Default formula coefficients are taker `0.04`, maker `0`; rates are decimal `0..1`, up to six fractional digits. Actual fee atoms are `ceil(quantity × rate × priceAtoms × (10_000 − priceAtoms) / 10_000)` per executed side/fill. BUY and SELL, direct resale and complementary mint use the same maker/taker rules independently of MM. Unfilled orders and final settlement add no trading fee.

An order may add `expectedFeeProfileId` and `expectedFeeProfileRevision` from its expense preview. A stale preview rejects a new command before mutation with `409 trading_fee_profile_changed`; replay returns the original immutable execution. Other localized errors are `trading_fee_rate_invalid`, `trading_fee_category_invalid`, `trading_fee_settings_revision_conflict` and `trading_fee_super_admin_required`.

`GET /api/admin/trading-fees` requires Admin and `no-store`, returning `{ settings, revenue }`. `PUT` requires an active SUPER_ADMIN and CSRF, without another administrator or extra 2FA. Its body is `{ expectedRevision, takerFeeRate, makerFeeRate, categories: [{ categoryId, takerFeeRate, makerFeeRate }] }`; nullable overrides inherit globally and explicit zero means zero. The same response contains saved settings and revenue. Historical profiles, fill amounts/rates and separate `TradingFee` journals are immutable. `TradingFeeRevenue` is a dedicated system wallet kind, separate from Treasury and MM risk wallets.

Settings return `{ revision, takerFeeRate, makerFeeRate, canEdit, observedAt, categories }`, each category with ID/slug/title, nullable overrides and `effectiveTakerFeeRate`/`effectiveMakerFeeRate`. Revenue returns `{ todayRevenueAtoms, monthRevenueAtoms, totalRevenueAtoms, totalTradingVolumeAtoms, effectiveFeeRate, observedAt, todayStart, monthStart, categories }`; category rows include ID/title, revenue, volume and effective fee rate. Day/month boundaries are UTC, volume is gross executed fill notional without double-counting direct trade sides, and effective rate is actual revenue divided by volume (zero for empty volume). Fee income is distinct from MM P&L; opening fees enter position basis and sale fees reduce net proceeds.

The web ticket shows price, quantity, gross value, estimated fee and hint, total/net, payout and profit before submission. LIMIT displays a conservative maximum and explains execution/profile uncertainty. Own execution details show actual fee/rate/profile; adapters and mocks share the same frontend model and atom precision.

## Automation, resolution and settlement

The hourly worker owns the exact BTC/USDT and ETH/USDT UTC-window lifecycle. A market is created during a short grace after the current hour starts. The strike is the opening price of the in-progress one-hour Binance Spot kline, stored as `strikePrice`. `closesAt` is the observation end; `tradingClosesAt` is the 70% betting cutoff. The market remains `Open` until observation end. The public web catalogue lists only `Open` and `Scheduled` windows. Settled, resolving, and other historical rows stay off home; a participant opens them from the profile or portfolio. The web 24-hour volume figure sums `volume24hAtoms` of the listed markets. Once a resolution payout vector is confirmed, the market page shows 100/0 from that vector through Resolving, Settling, and Settled. A separate generic lifecycle cycle handles non-hourly scheduled markets: it opens due markets, transitions due markets through closing, expires open order remainders, releases holds, and closes only after no active orders remain. It is bounded and isolates a failed market from the rest of the cycle.

The economic-calendar worker owns automated `EconomicRelease` markets. The process default is `EconomicCalendar:Enabled=false`. Compose interpolates `ECONOMIC_CALENDAR_ENABLED` and defaults that variable to `true` when it is unset, then points the Worker at the live ForexFactoryScrapper service. Set `ECONOMIC_CALENDAR_ENABLED=false` in `.env` to pause discovery and resolution. Compose pins `EconomicCalendar:Mode` to `ForexFactory`. It reads that host one calendar day at a time, keeps only high-impact releases whose currency maps to `US`, `EU`, `JP`, `GB`, `CN`, `CA`, `AU` or `CH`, and stores each release with both the raw provider string and the normalised number for forecast, previous and actual. A release without a numeric forecast and previous is stored and never receives markets. For an eligible release it publishes one event with three binary variant markets, assigns the initial probability of each variant once from the classified event type and the sign of `forecast − previous`, and freezes the previous value. `closesAt` is `publishTime − 5 minutes`; `expectedResolutionAt` is `publishTime`. The full behavior contract is `docs/economic-calendar-contract.md`.

Economic-release resolution accepts an actual value only from two confirmations that agree on release identity, publish time, actual and previous. The direction compares the actual with the previous value frozen at market creation, never with the forecast, and a difference smaller than the configured epsilon resolves to `Unchanged`. Exactly one variant market resolves `yes` and the other two resolve `no`. Resolution method is `EconomicRelease`, or `MockEconomicRelease` for an explicitly mock market. A missing, non-numeric or disagreeing actual keeps the release on retry indefinitely and never becomes an automatic void; past `publishTime + 10 minutes` it is additionally reported as stalled.

The football-odds worker owns automated `FootballMatch` markets. The process default is `FootballOdds:Enabled=false`. Compose interpolates `FOOTBALL_ODDS_ENABLED` and defaults that variable to `false` when it is unset. Set `FOOTBALL_ODDS_ENABLED=true` and `ODDS_API_KEY` on the Worker to start discovery. Compose pins `FootballOdds:Mode` to `OddsApi` unless `FOOTBALL_ODDS_MODE` says otherwise. It reads only soccer, only the active `football_leagues` rows (MVP: Bundesliga and UEFA Champions League), and never more than `MaxActiveEvents` (default 20) live fixtures. Fixture lists are fetched at most once per six hours; h2h odds are requested once for the selected nearest event ids. One fixture publishes one event with three binary variant markets. Opening Yes probabilities come from the frozen consensus of those h2h prices, or from the documented 40/20/40 fallback. `tradingClosesAt` is kickoff minus five minutes; `closesAt` is kickoff; `expectedResolutionAt` is kickoff plus two hours. The full behavior contract is `docs/football-odds-market-contract.md`.

Football resolution accepts a completed score only from two confirmations that agree on fixture identity, both team names and both scores. HOME wins when the home score is strictly greater, DRAW when the scores are equal, AWAY otherwise. Extra time and penalties are ignored. Exactly one variant market resolves `yes` and the other two resolve `no`. Resolution method is `OddsApiScores`, or `MockOddsApiScores` for an explicitly mock market. A missing, incomplete or disagreeing score keeps the match on retry indefinitely and never becomes an automatic void; past `kickoff + StallAfter` it is additionally reported as stalled.

Four separate worker loops own automated natural markets, and both families are disabled by default through `NaturalEarthquake:Enabled` and `NaturalWeather:Enabled`. Earthquake ingestion reads the USGS FDSN catalogue window by window and classifies each epicentre against an embedded Natural Earth boundary dataset; the earthquake market loop provisions one month per active country during a short grace after the month starts, records that a `yes` answer is already determined, and runs the staged close at the month boundary. The weather market loop provisions the next local day for each active city from an Open-Meteo forecast and ensemble, and releases every resting order at the betting boundary because the market then observes a whole day with no possible match; the weather settlement loop reads the historical-forecast endpoint after the local day ends. Both families keep their provider-free lifecycle pass running while the family is disabled, so switching automation off never strands participant exposure, and the generic lifecycle cycle excludes natural markets.

Earthquake resolution accepts only a full re-read of the traded month confirmed by two reads that agree on event identity, origin time, magnitude and coordinates, and refuses to run when the running binary ships a boundary dataset version other than the published one. Weather settlement accepts only two historical-forecast reads that agree on the target date and on both extremes, and compares the unrounded actual with the frozen rounded threshold. Both markets of an occurrence resolve in one transaction. Resolution method is `UsgsEarthquake` or `OpenMeteoTemperature`, or `MockUsgsEarthquake` and `MockOpenMeteoTemperature` for an explicitly mock market. Provider timeout, missing or malformed data, provider-identity mismatch and disagreement between confirmations stay retryable indefinitely and never become an automatic void; past the configured budget the occurrence is additionally reported as stalled, and a confirmed reading that contradicts an already published determination stalls for an administrator rather than flipping.

Hourly resolution accepts only two matching final Binance Spot candles for the exact configured window and provider identity. Period-start capture accepts two klines whose window identity and `open` match, even if the still-forming `close` differs. The winner is `UP` when the candle close is strictly above the captured strike, and `NOT_UP` when the close is lower or equal. Provider failure or mismatch remains retryable and never causes an automatic void.

Twelve Data resolution separately requires the latest two adjacent non-empty full-window REST observations, retrieved at least `TwelveData:StabilityDelaySeconds` apart, to have the same ordered exact UTC 15-minute timestamp/OHLC fingerprint. The accepted aggregate and final price come from the confirming REST observation, and the bounded pair survives a Worker restart. Persisted WebSocket or REST-recovery quote candles remain immutable chart evidence; their OHLC does not have to equal the final REST observations and a conflict is never rewritten. An empty, missing, malformed, changed, timed-out, or quota-blocked observation remains retryable and cannot select a winner.

Manual resolution is a two-person flow:

1. `POST /api/admin/markets/{marketId}/resolution-preview` creates a proposed winner or equal void payout with evidence/source and records the proposing admin. The evidence must be a JSON object of at most 20,000 characters (`400 invalid_resolution_evidence`) and the optional source an absolute HTTP(S) URL without credentials of at most 2,048 characters (`400 invalid_resolution_source_url`), the same rules as corrections.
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

Administrators are separate accounts (ADR 0004). Every `/api/admin/*` route authenticates only with the administrator cookie `prediction_market_admin_session`, issued by:

- `GET /api/admin/auth/csrf`, `POST /api/admin/auth/login` `{ email, password }`, `POST /api/admin/auth/logout`, `GET /api/admin/auth/me`.

`me` and `login` return `{ id, email, displayName, role: "Admin", isSuperAdmin, whiteLabelId, whiteLabelName, isPlatform, adminRoleId, adminRoleKey, adminRoleName, permissions }`. A client session on an administrator route is `401`; a signed-in administrator without the route's permission is `403`. The administrator is re-read on every request, so disabling, a role or permission change, a password change or deactivating its white label applies immediately. Every route below also requires the permission named in [ADR 0004](adr/0004-white-label-tenancy.md); platform operations (market and resolution commands, disputes decisions, corrections, safe-stop, automation reads, jobs, audit, market making and fees) require platform-only permissions that only administrators of the platform white label hold. Mutations also require CSRF.

Client data is scoped: an administrator of a white label reads and changes only its own clients. A platform administrator sees every white label and may pass `whiteLabelId` to `/api/admin/clients/*` reads, `/api/admin/disputes` and `/api/admin/administrators` to narrow the view; the parameter is ignored for a white-label administrator. A client row, document, chat, session, payment or risk alert outside the scope is `404`, like a missing row. The market monitor identifies only the scope's own clients. Client rows additionally report `loginAccountId`, `whiteLabelId` and `whiteLabelName`; crosses add the `Account` match type for the same person's clients on other white labels, visible to platform administrators only.

- Permissions: `GET /api/admin/permissions` → `[{ key, section, nameRu, nameEn, platformOnly }]`; `GET /api/admin/white-label-options` → the white labels the administrator may see.
- Administrators: `GET /api/admin/administrators[?whiteLabelId]`, `POST /api/admin/administrators` `{ email, displayName, password, roleId, whiteLabelId? }`, `PUT /api/admin/administrators/{id}` `{ displayName?, roleId?, status? }`, `POST /api/admin/administrators/{id}/password` `{ password }`. Errors: `409 admin_email_taken`, `400 admin_password_weak`, `400 admin_role_not_found`, `400 admin_role_platform_only`, `403 admin_owner_super_admin_only`, `403 admin_permission_escalation`, `403 admin_target_more_privileged` (update or password reset of another administrator whose effective permissions exceed the actor's), `403 admin_super_admin_protected`, `409 admin_cannot_change_own_role`, `409 admin_cannot_change_own_status`.
- Roles: `GET /api/admin/roles[?whiteLabelId]` (system roles plus the white label's custom roles, each with `permissions` and `assignable`), `POST /api/admin/roles` `{ name, permissions, whiteLabelId? }`, `PUT /api/admin/roles/{id}`, `DELETE /api/admin/roles/{id}` (`409 admin_role_in_use`).
- Trading Settings: `GET /api/admin/whitelabels/{whiteLabelId}/catalog-access[?q]`, `PUT .../catalog-access/categories/{categoryId}` and `PUT .../catalog-access/events/{eventId}` with `{ allowedByPlatform?, enabledByTenant? }` (platform switch `403 catalog_access_platform_only`, tenant switch `403 catalog_access_forbidden`), `PUT /api/admin/whitelabels/{whiteLabelId}/markets-enabled` `{ enabled }`.
- Brand settings: a white-label administrator with `wl-settings.manage` reads and edits only its own brand; changing status or host is `403 whitelabel_publication_super_admin_only`, and `disable`/`enable` require the super admin. Suspending or switching off a white label cancels the active orders of its clients immediately and on every background pass.

All routes below are administrator routes as described above.

- CRUD commands: `POST|PUT /api/admin/categories`, `POST|PUT /api/admin/events`, `POST /api/admin/markets`
- Media: `POST /api/admin/events/{eventId}/image` (`multipart/form-data`, field `file`, JPEG/PNG/WebP/GIF, at most 5 MiB)
- Lifecycle: `POST /api/admin/markets/{marketId}/lifecycle/{schedule|open|suspend|resume|close}`
- Resolution: preview and second-admin confirmation described above
- Reconciliation: `GET /api/admin/markets/{marketId}/reconciliation` retains its existing result and diagnostics. Platform safety scans use the same validator with six batch projection reads for the whole published scope (excluding `Draft` and `Closing`), under the unchanged exclusive safety gate and transaction; see [ADR 0006](adr/0006-batched-safety-reconciliation.md). Recovery still rechecks every eligible market before clearing a stop.
- Platform safe-stop: `GET /api/admin/platform-safety`, `POST /api/admin/platform-safety/recover`
- Future market maker controls: eligible accounts, per-market config, state and kill switch under `/api/admin/market-maker` and `/api/admin/markets/{marketId}/market-maker`
- Natural market coverage: `PUT /api/admin/natural/countries/{code}`, `PUT /api/admin/natural/cities/{code}`
- Read models: `/api/admin/dashboard`, `/events`, `/markets/{marketId}/monitor`, `/resolutions/pending`, `/users`, `/jobs`, `/audit`, `/economic-calendar`, `/football-odds`, `/natural/earthquakes`, `/natural/weather`, `/natural/config`
- Admin event read models additionally report `grouping` and `seriesKey` per event
- `GET /api/admin/events?type={hourly|forex|economic|natural|football|manual}` returns the 200 newest events of one automation family. The catalog is intentionally bounded, not paginated; without `type`, finished hourly windows crowd out every other family. `hourly` is every `PriceDirection` market whose `sourceInterval` is `1h` (crypto and Forex/CFD hour windows). `forex` is the remaining `PriceDirection` periods (`1d`, `1mo`, `1y`). `economic` is `EconomicRelease`. `natural` is `NaturalEarthquake` and `NaturalWeather`. `football` is `FootballMatch`. `manual` is `ManualBinary` and `MutuallyExclusive`. An omitted, empty or `all` `type` returns every family. An unknown value is `400 unknown_event_type`.
- User access: `POST /api/admin/users/{userId}/block|unblock`
- Retired: `POST /api/admin/users/{userId}/promote-admin` returns `410 admin_promotion_retired`; administrators are created through `/api/admin/administrators`
- White label: `GET /api/admin/whitelabels`, `GET /api/admin/whitelabels/{whiteLabelId}`, `POST /api/admin/whitelabels`, `PUT /api/admin/whitelabels/{whiteLabelId}`, `POST /api/admin/whitelabels/{whiteLabelId}/colorschemes`, `POST /api/admin/whitelabels/{whiteLabelId}/media/{logo|logo-dark|favicon}` (`multipart/form-data`, field `file`, JPEG/PNG/WebP/GIF, at most 5 MiB), `POST /api/admin/whitelabels/{whiteLabelId}/disable|enable`

White-label validation rejects unknown numeric modes/statuses with `400 unknown_colorscheme_mode` / `400 unknown_whitelabel_status`. Override keys that collide after trimming and case folding return `400 colorscheme_token_invalid`, naming the second key. A draft without a host cannot be suspended (`400` domain rejection). Rejected commands leave persisted tenant/palette state unchanged.

Every white-label **publishing** write is admin-only and CSRF-guarded: it claims a slug and a host, or repaints a live site. Self-service drafts are the one participant-writable path, described under the constructor above. `POST /api/admin/whitelabels` always creates a `Draft` tenant, because activation starts serving a host to real visitors; `PUT` carries the full mutable representation including the target status, and refuses to rewind a served tenant to `Draft` with `409 whitelabel_cannot_return_to_draft`. A taken slug or host is `409 whitelabel_slug_taken` / `409 whitelabel_host_taken` — pre-checked for a clear message and enforced by the unique indexes under concurrency. `POST .../colorschemes` is an upsert on `mode`: a tenant holds exactly one palette per theme mode, and the response reports `created` to distinguish the first save from a replacement. Colour overrides are accepted as a `extraTokens` object of CSS variable names to colour literals, and a value that is not a hex or `rgb()`/`rgba()` literal is `400 colorscheme_token_invalid`. `GET /api/admin/whitelabels` returns every status with the full palettes, bounded by `limit` alongside the true `total`; it is intentionally not paginated. Each row also reports `ownerUserId`, `ownerHandle` and `ownerDisplayName` — null for an operator-created tenant, set for a brand built in the constructor — and a `previewPath` for the brand page. `GET /api/admin/whitelabels/{whiteLabelId}` returns one row of exactly that shape in any status, or `404`. The admin media upload stores the image as an immutable content version (the same key scheme as constructor drafts; equal bytes reuse a key, changed bytes never overwrite one) and returns `{ mediaUrl }` without changing the brand; the URL takes effect only when the operator saves it through `PUT`, so an unsaved upload never repaints a live brand. An unknown asset or tenant is `404`. Every admin row also carries `disabledAt` (UTC ISO-8601, or `null` while the brand is shown). `POST .../disable` switches a brand off the site in any status and `POST .../enable` restores it; both are idempotent and return `{ id, disabledAt }`. A switched-off brand is `404` on `GET /api/whitelabels/{slug}`, its `theme.css` and `GET /api/whitelabels/preview/{whiteLabelId}`, like an unknown one. Switching off the default brand is `409 whitelabel_default_cannot_be_disabled`; an unknown brand is `404`.

The admin jobs snapshot carries a `reference-quotes` row and, when the subscription is degraded, the dashboard gains a `reference-quotes` queue. Both are derived from the Worker's mirrored `reference_subscription_health` row: `healthy` when every allowlisted symbol streams, `warning` when some fell back to REST or the Worker has not reported yet, and `failed` when there is no session or the Worker has not refreshed a connected snapshot for more than three minutes. A healthy acknowledged session refreshes this lease at most once per minute on valid provider traffic; shutdown attempts a bounded disconnected write. Both stay `healthy` while the API's non-secret `ReferenceQuotes:Enabled` observability mirror is false. Container deployment derives that mirror from the same `FOREX_AUTOMATION_ENABLED` value that controls the Worker; the API never receives the Twelve Data credential. Provider failure reasons are redacted before persistence.

Manual resolution is refused for an `EconomicRelease` market: both the preview and the confirmation return `409 economic_release_group_resolution_required`, because a release resolves its three variant markets in one transaction so exactly one of them pays out.
`GET /api/admin/resolutions/pending` therefore excludes economic-release variants: they remain visible in the calendar and market monitoring read models, but the manual workspace never offers an impossible single-variant preview.
The per-market lifecycle route likewise returns `409 economic_release_group_lifecycle_required` for `schedule`, `open`, `suspend`, `resume` and `close`; changing order acceptance or status on one variant would split the release. This is fail-closed containment, not a group operator workflow: production activation still requires an atomic three-market lifecycle command for interventions such as suspension after provider schedule drift.
Generic `POST /api/admin/markets` returns `409 economic_release_automation_only` when its requested template is `EconomicRelease`. Only the calendar automation may create this template, together with its release row, event, three variants and links; the generic endpoint must never create an orphan single variant.

Natural markets are refused by the same manual surfaces, for the same containment reason: their threshold, probability, title and boundaries are derived from provider evidence and frozen at creation, and their automation cycle also owns the betting boundary and the resting-order release.

- `POST /api/admin/markets` returns `409 natural_market_automation_only` for the `NaturalEarthquake` and `NaturalWeather` templates; a hand-made market would have no occurrence behind it and nothing to settle it.
- `POST /api/admin/markets/{marketId}/lifecycle/{schedule|open|suspend|resume|close}` returns `409 natural_market_lifecycle_automation_only` for a natural market.
- `POST /api/admin/markets/{marketId}/resolution-preview` and `POST /api/admin/resolutions/{resolutionId}/confirm` return `409 natural_market_resolution_automation_only`. Confirmation is guarded as well as the proposal, so a proposal that predates this rule cannot be confirmed into a half-resolved occurrence.
- `GET /api/admin/resolutions/pending` excludes natural markets, so the manual workspace never offers an impossible single-market action.

Football match-winner markets are refused by the same manual surfaces: one fixture owns three binary variants that must close and resolve together from two agreeing Odds API scores.

- `POST /api/admin/markets` returns `409 football_match_automation_only` for the `FootballMatch` template.
- `POST /api/admin/markets/{marketId}/lifecycle/{schedule|open|suspend|resume|close}` returns `409 football_match_group_lifecycle_required` for a football market.
- `POST /api/admin/markets/{marketId}/resolution-preview` and `POST /api/admin/resolutions/{resolutionId}/confirm` return `409 football_match_group_resolution_required`.
- `GET /api/admin/resolutions/pending` excludes football variants.

Single-variant resolution corrections are refused for the same containment reason as economic releases. `POST /api/admin/markets/{marketId}/resolution-corrections/preview` and `POST /api/admin/resolution-corrections/{correctionId}/confirm` return `409 football_match_group_correction_required` for a football market and `409 economic_release_group_correction_required` for an economic-release variant. Correcting one question would leave two payout vectors from the original group decision and one from the fix; settlement uses the active correction of that market and does not re-check that exactly one sibling pays out. `reject` remains available so a leftover proposal can be cleared.

`PUT /api/admin/natural/countries/{code}` and `PUT /api/admin/natural/cities/{code}` are the only natural mutations. Both accept `{ "isActive": true, "reason": "Источник проверен оператором" }` with the same 5–500 character reason rule as every other admin mutation, write the same system audit payload, and return `{ "code": "JP", "isActive": true }`. The country code is matched upper-case and the city code lower-case; an unknown code is `404`. Activating a city whose IANA time zone this host cannot resolve returns `409 natural_city_time_zone_unavailable`, because markets would otherwise be created against an unusable local calendar. Deactivation only decides whether the **next** occurrence opens: occurrences that already exist keep running to settlement, so turning coverage off never strands participant exposure.

`GET /api/admin/natural/earthquakes?status={NaturalOccurrenceStatus}&limit={1..500}` returns `occurrences` ordered by period start descending, the 30 newest `ingestion` ledger windows, and the total `observationCount`. Each occurrence carries provider and country identity, the traded period, both thresholds with the magnitude filter, the raw and published probability of each question, both threshold sources, the history window and month count, `geoVersion`, status, event id, both condition-met timestamps with the magnitude trigger event id, the confirmed observed maximum and count, both results, both confirmation URLs, creation and resolution timestamps, and retry accounting with the last error. Each ingestion row carries its window, `geoVersion`, magnitude filter, events stored, completion and last-success timestamps, attempts, next attempt and last error.

`GET /api/admin/natural/weather?status={NaturalOccurrenceStatus}&limit={1..500}` returns `occurrences` ordered by target date descending. Each carries provider and city identity, the target date with its time zone and local day bounds, the frozen point (latitude, longitude, elevation, cell selection, temperature unit, ensemble model), both forecasts and both rounded thresholds, the raw and published probability of each question, the probability source, the `fallbackReason` code (`None` on an ensemble probability), the untranslated `fallbackDetail` diagnostic, the valid member count, status, event id, both actual readings with their observation time, both results, the forecast/ensemble/settlement/verification URLs, creation and resolution timestamps, and retry accounting.

Both accept `MarketsCreated`, `AwaitingObservation`, `Stalled` and `Resolved`; an unknown status returns `400 unknown_occurrence_status`. `GET /api/admin/natural/config` returns the running binary's `geoVersion` plus the two coverage tables an operator can toggle: countries with code, both display names, active flag and sort order, and cities with code, both city and country display names, country code, the Open-Meteo location id, latitude, longitude, elevation, time zone, active flag and sort order.

The admin jobs snapshot also carries a `natural-earthquake` and a `natural-weather` row. Each is `paused` while its family is disabled. `natural-earthquake` is `warning` on any stalled occurrence or any ingestion window carrying a last error, and reports unresolved occurrences as its queue. `natural-weather` is `warning` on any stalled occurrence and also on any occurrence whose probability source is `Fallback`, because that is a published market carrying no ensemble evidence even though nothing failed afterwards.

The admin `football-odds` job is `paused` while `FootballOdds:Enabled` is false. It is `warning` on any stalled match or any sync state carrying a last error or retry attempts, and reports unresolved matches with markets as its queue. It is `healthy` only while enabled with a current successful sync and no stalled matches.

`GET /api/admin/football-odds?status={FootballMatchStatus}&limit={1..500}` returns the football automation state: `leagues` ordered by sort order, one `sync` entry per provider, the latest `credits` reading from the Odds API request log, and `matches` ordered by update time descending. Each match carries provider identity, sport key, frozen teams and kickoff, status (`Discovered`, `MarketsCreated`, `AwaitingScore`, `Stalled`, `Resolved`), the realised `result` (`Home`, `Draw`, `Away`), both scores, the probability source, the skip reason when it never received markets, `providerDriftNote` when the source later disagreed with the frozen basis, retry accounting, both confirmation URLs, and its three variant markets. An unknown status returns `400 unknown_football_status`.

The admin `economic-calendar` job is `paused` while `EconomicCalendar:Enabled` is false. Compose defaults the flag to true against the live scraper unless `.env` sets `ECONOMIC_CALENDAR_ENABLED=false`, so the job is `warning` until the configured provider has completed the current weekly sync epoch, and remains `warning` for sync errors, retry attempts or stalled releases. The Worker does not wait for the scraper to become healthy; a down feed retries on the next tick. It is `healthy` only after a current successful sync with no such issues; its last-run timestamp comes from the provider sync state.

Manual lifecycle and user block/unblock mutations require a JSON body such as:

```json
{ "reason": "Источник проверен оператором" }
```

`GET /api/admin/economic-calendar?status={ReleaseStatus}&limit={1..500}` returns the calendar automation state: one `sync` entry per provider with the completed weekly epoch and last error, and `releases` ordered by publication time descending. Each release carries provider identity, event name, country, currency, classified event type, publish time, the raw and normalised forecast/previous/actual, the separately recorded observed previous value, status (`Discovered`, `MarketsCreated`, `AwaitingActual`, `Stalled`, `Resolved`), the realised `result` (`Up`, `Down`, `Unchanged`), the applied epsilon, the skip reason when it never received markets, `providerDriftNote` when the source later disagreed with the frozen basis, retry accounting, both confirmation URLs, and its three variant markets. An unknown status returns `400 unknown_release_status`.

The reason must be meaningful and 5–500 characters. Their audit records contain authenticated actor, entity, action, reason, before/after and timestamp. Audit/jobs/dashboard distinguish `pending`, `retrying`, `success` and `dead_letter` delivery states. This is not yet a complete WORM audit contract for every admin command.

`GET /api/admin/users?q=...` is a platform read of client rows (up to 200 newest matching), with string `role` (`User`, or `Admin` for a legacy client row of a former administrator) and boolean `passwordLoginEnabled` alongside the existing balance/activity fields. It never returns password hashes.

Admin-created markets are provisioned before schedule/open: initial complete-set inventory is fully backed by market collateral. The System MM implementation is retained for a separately approved future phase, but `MarketMaker:Enabled` defaults to `false`. Enabling a per-market config while the runtime is off returns `409 market_maker_runtime_disabled`.

While the runtime is off, the worker still scans for stale active MarketMaker orders. Detection suspends the affected market, cancels active orders, activates the MM kill switch/error state, and writes lifecycle plus critical-incident events. The order command path also suspends and rejects immediately if such stale liquidity is present, so it cannot cross a participant order.

The MM pilot selects individual markets; no event/type rule or inheritance funds future markets. Each market requires separate Treasury-funded risk capital and explicit SUPER_ADMIN approval of its exact parameters and sourced fair value before quoting. As of 2026-10-09 the same SUPER_ADMIN may confirm their saved MM proposal; a second administrator and extra 2FA are not required. The central OFF-by-default category/global gate applies in addition. Runtime defaults remain disabled and `MarketMaker:MaxPilotLossAtoms` defaults to zero. See [the central contract](market-making-contract.md), [the historical pilot scope](market-maker-pilot.md) and [ADR 0001](adr/0001-trading-and-collateral.md).

`GET /api/admin/markets/{marketId}/market-maker` is a `no-store`, transactionally consistent monitor snapshot. Alongside `config`, nullable persisted `state` and `runtimeEnabled`, it returns `refreshSeconds`, `activeQuotes`, `reservedQuoteAtoms` (remaining MM BUY holds for this market), `inventories` (`outcomeId`, `title`, `sortOrder`, `quantity`, `reservedQuantity`), the domain `acceptsOrders` predicate, and UTC `observedAt`. The heartbeat is `state.lastRefreshAt`, not the time of the HTTP request. `state.lastError` and `consecutiveErrors` remain visible until a successful refresh. No configuration returns `404`.

`PUT /api/admin/markets/{marketId}/market-maker` and `POST /api/admin/markets/{marketId}/market-maker/kill-switch` return `{ marketId, refreshed, halted, quotesPlaced, quotesCancelled, error }`. HTTP 200 alone does not confirm active quoting: clients inspect `error`/`halted` and reload the persisted monitor. `enabled: false` and `{ active: true }` serialize with refresh and cancel only that account's MM orders; they remain available during platform safe-stop. Resuming requires an enabled runtime, an operational safety gate and active approved capital within the global pilot limit. After approval, PUT may toggle `enabled` only with the already approved quote parameters. It cannot change the wallet. First capital confirmation binds the configuration once to a new dedicated wallet; subsequent funding retains that wallet.

Quote replacement commits cancellations, reservations, fills, refresh state and outbox atomically under the existing safety/market lock order. Each placement rechecks enabled config, kill switch, account ownership and trading time. A failed replacement rolls back, then a separate locked cleanup cancels old MM quotes, activates the kill switch and persists the error. Quotes use the common `100..9900` price bounds. Worker batching prioritizes missing/oldest persisted refresh state, so a configured market is not permanently skipped when the batch limit is smaller than the catalog.

### MM capital API

MM safety policy (extended 2026-10-07): every existing market template can be configured independently, including automated binary markets and `MutuallyExclusive` markets with 2–10 outcomes. Capital proposals may include `fairValue: { source, observedAt, validUntil, probabilitiesBps: { "<outcome UUID>": integer } }`. The source is 5..1000 characters, all exact market outcome IDs are required, each probability is 100..9900 bps and their sum is 10000. Observation cannot be in the future; validity is exclusive, at most 15 minutes from observation and no later than the trading cutoff. A supplied value is checked at proposal and confirmation. `capital.fairValue` is the approved value or null. Existing proposals without evidence remain readable/confirmable but cannot authorize quotes. Renewal uses a new exact SUPER_ADMIN-confirmed proposal (unchanged total funding and zero additional sets when no funding change is intended); the same proposer may confirm. Worker cannot refresh the evidence's age. No participant-book, last-fill, reference-ticker or initial-probability fallback is used. Market families, grouped events and future occurrences do not inherit capital or enabled state.

The MM monitor additionally returns nullable `fairValueValidUntil` for every template; it is null when approved evidence is absent. PUT and kill-switch requests accept `reason`. Starting or releasing the kill switch requires 5..1000 characters. Empty reason on stop or kill is recorded as `Emergency MM stop`. Both routes derive the actor from the session and commit `admin.mm-switch` with actorId, entityId, reason, before/after serialized configuration and timestamp in the same transaction as state/cancellation.

Immediately before matching, after waiting for market/wallet/user/position locks, MM makers require enabled runtime/config, inactive kill switch, approved capital/evidence, and both heartbeat and order creation strictly younger than `max(15, refreshSeconds * 3)` seconds and not in the future. Invalid MM makers are excluded; participant liquidity remains available. MM placement fails closed. Explicit cancellation stays available. Extra stable errors: `mm_quote_lease_expired`, `mm_fair_value_required`, `mm_fair_value_expired`, `mm_switch_reason_required`. The legacy `mm_family_not_allowed` code remains localized for older responses and audit history; updated binaries do not reject a market by template.

`GET /api/admin/jobs`: the `market-maker` row has status `disabled | idle | stale | error | healthy`. It checks all configured, enabled, currently tradeable markets (including halted configurations); error/kill dominates freshness, disabled runtime dominates all. `lastRunAt` is the oldest required persisted heartbeat, or null if any is missing/no enabled market. `nextRunAt` is null without an enabled runtime and known heartbeat; otherwise heartbeat + actual interval (an estimate, not a Worker schedule guarantee). `cadence` is `<refreshSeconds> s`. The public admin `JobSummary` accepts nullable last/next timestamps and these statuses alongside the existing statuses for other jobs. Mock MM is disabled with null timestamps.

The GET route below requires Admin authentication. All MM mutations (capital POST, configuration PUT and kill-switch POST) require an active SUPER_ADMIN and the authenticated CSRF token. Amounts are integer atoms; timestamps are UTC ISO-8601. The actor comes from the session, never from the request body. The same SUPER_ADMIN may propose and confirm; no second-person/extra-2FA requirement applies to MM.

- `GET /api/admin/markets/{marketId}/market-maker/capital`: `no-store`, repeatable-read snapshot `{ capital, pendingProposal, pilotMaxLossAtoms, pilotUsedRiskAtoms, runtimeEnabled }`. A missing market is 404; a market without capital returns `capital: null`. `pendingProposal` is nullable.
- `capital`: `{ accountId, fundedAtoms, maxLossAtoms, reservedRiskAtoms, revision, approvedProposalId, availableAtoms, reservedAtoms, returnedAtoms, finalLossAtoms, returnedAt, risk }`. `fundedAtoms` is lifetime allocated capital, not the current BUY budget. `returnedAt` is nullable. `risk` is `{ worstLossAtoms, outcomes: [{ outcomeId, terminalAtoms, profitLossAtoms }] }`, including adverse remaining order fills and already returned cash. `reservedRiskAtoms` can exceed a newly lowered `maxLossAtoms` when existing exposure remains; finalized positive losses continue to consume the global budget.
- `POST .../capital/proposals`: `{ id, capitalAtoms, maxLossAtoms, completeSets, spreadAtoms, levels, levelSpacingAtoms, quoteSize, maxCashBudgetAtoms, maxInventoryPerOutcome, reason }`. `id` is a client-generated UUID retained on retry. `capitalAtoms` is the new TOTAL lifetime allocation and cannot decrease; `0 <= maxLossAtoms <= capitalAtoms`. `completeSets` is the additional one-time mint quantity (0..10000), not a target inventory. Reason is 5..1000 characters. Existing quote parameter bounds apply. Proposing changes no funds or active quote parameters and is allowed with runtime disabled. Replacing a pending proposal cancels it atomically.
- `POST .../capital/proposals/{proposalId}/confirm`: empty body `{}`. Requires an active SUPER_ADMIN (the proposer is permitted), the exact pending proposal and unchanged budget revision, enabled pilot with a positive global limit, a currently tradeable provisioned market, operational platform safety and sufficient Treasury/risk cash. Cancels prior MM orders, funds only the approved increase, mints the approved additional sets, updates quote settings and capital, and records confirmation atomically. The config is left disabled; an existing kill switch remains active. The same confirming SUPER_ADMIN may retry without additional funding/minting. Complete-set position basis is allocated using the approved probability weights rather than zero-cost minting.
- Both POSTs return `{ id, proposedBy, confirmedBy, expectedRevision, createdAt, confirmedAt, cancelledAt, request }`, where `request` is the exact saved proposal. Nullable IDs/times are JSON null. No client-supplied system account is accepted for funding.

Automatic model valuations ([ADR 0005](adr/0005-automatic-market-maker-valuations.md)):

`capital.valuation` is nullable and has the same shape as the preview's `valuation` below. It exposes the actual approved initial or renewed evidence for inspection after reload; manual approvals return null. `capital.fairValue` remains the authoritative exact probability vector. A changed binding/known result invalidates automatic evidence.

- `POST /api/admin/markets/{marketId}/market-maker/valuation`, body `{}`, requires active SUPER_ADMIN and authenticated CSRF. Response is `no-store`, HTTP 200 `{ available, error, valuation }`. Unavailable has a stable error and `valuation: null`, including `mm_model_market_not_found`. Success has `error: null` and `valuation: { id, marketId, model, bindingHash, inputHash, evidenceJson, fairValue, createdAt }`. `evidenceJson` is a JSON string with inputs and assumptions; hashes are lowercase SHA-256. `fairValue` retains the existing shape and UUID probability keys. Preview saves evidence but never funds, mints or enables quotes.
- Capital proposals may add `automaticModel` (exact version string) and `valuationId` (preview UUID), together with its exact `fairValue`. Absent fields are omitted to preserve manual idempotency. Proposal/confirmation verify question/source/outcomes/model and freshness. Quotes remain disabled after confirmation. Worker renewal binds to that exact confirmed proposal; the initial request/evidence stays immutable. Manual evidence cannot be renewed by Worker.
- Admin can explicitly refresh an unconfirmed automatic proposal: preview, then `POST /api/admin/markets/{marketId}/market-maker/capital/proposals/{proposalId}/valuation` with a complete replacement `MarketMakerCapitalRequest` and a new request/valuation ID. The SUPER_ADMIN/CSRF-protected, `no-store` route sets `replacesProposalId` to the path ID. Under the existing safety/market lock, Propose requires that exact proposal to remain pending at its original capital revision and permits changes only to request ID, valuation ID and fair value. Concurrent confirmation/replacement fails `mm_capital_proposal_stale`; changed financial/quote fields, reason or model fail `mm_capital_invalid_proposal`. The optional `replacesProposalId` is persisted in request JSON and omitted when null, preserving legacy request bytes. Refresh never confirms, funds, mints or enables quotes. The replacement is displayed for review; expired evidence disables confirmation until refreshed. Manual proposals still require manually supplied evidence. Deploy API before admin; older API versions return 404 on this distinct route rather than accepting an unconditional replacement. Roll back API/admin together.
- Versions: `price-lognormal-v1`, `football-no-vig-v1`, `weather-ensemble-v1`, `earthquake-predictive-v1`, `economy-errors-v1`. These are baseline forecasts, not calibrated probabilities. Failure uses the existing halt path. Future markets inherit neither funding nor approval.
- Stable failures: `mm_model_unsupported`, `mm_model_market_not_found`, `mm_model_insufficient_data`, `mm_model_source_unavailable`, `mm_model_stale_source`, `mm_model_result_known`, `mm_model_extreme_probability`, `mm_model_approval_required`, `mm_model_binding_changed`, `mm_model_invalid_evidence`. Preview returns them in `error`; proposal/confirmation retain the DomainException HTTP mapping. Admin localizes exact codes in both languages. Browser mocks report insufficient data instead of inventing evidence.

Domain rejection is HTTP 400 Problem Details with a stable `detail`: `mm_capital_second_admin_required`, `mm_capital_admin_required`, `mm_capital_proposal_not_found`, `mm_capital_proposal_conflict`, `mm_capital_proposal_stale`, `mm_capital_invalid_proposal`, `mm_capital_pilot_disabled`, `mm_capital_pilot_limit_exceeded`, `mm_capital_market_closed`, `mm_capital_provisioning_required`, `mm_capital_cannot_withdraw`, `mm_capital_insufficient_funds`, `mm_capital_account_mismatch`, `mm_capital_reservations_remain`, `mm_capital_approval_required`, `mm_capital_settings_require_approval`, or `mm_capital_risk_limit`. Existing quote validation and platform-safe-stop errors retain their existing Problem Details text. Quote refresh may instead return HTTP 200 with `halted: true` and `error` containing the risk code; clients display the localized reason.

After settlement, including a void settlement that ends the market as `Cancelled`, the worker sweeps remaining MM cash to Treasury even if MM runtime is disabled, subject to platform safety. A market that cannot be swept yet (remaining positions, reservations or orders) is retried later and does not hold back the other markets in the batch. Sweeps and approvals use the same Treasury wallet lock to serialize global risk accounting. `MarketMakerRisk` is a new string wallet kind in admin actor rows; public participant wallet models are unchanged. Mock mode keeps runtime disabled and capital unallocated, and may prepare a proposal without pretending to fund or quote.

### Central Market Making API

`GET /api/admin/market-making` is an Admin-authenticated, `no-store`, repeatable-read snapshot. `PUT /api/admin/market-making` additionally requires an active `SUPER_ADMIN` and authenticated CSRF. The actor is taken from the session. MM control/funding has no second-admin or extra-2FA requirement; isolated capital and exact sourced fair-value approval remain prerequisites and the same SUPER_ADMIN may confirm their own proposal.

The snapshot is `{ settings, metrics, categories, activationBlockers, runtimeEnabled, canManage, updatedAt }`:

- `settings`: `{ mode, revision, limits, quoteLevels, baseQuoteSize, stopReason, dailyPausedUntil }`; mode is `EXCHANGE_ONLY | EXCHANGE_WITH_MM`, defaults to `EXCHANGE_ONLY`, depth defaults to 3 levels and 4 contracts. Nullable reason/pause are JSON null.
- `limits`: `{ capitalAtoms, globalRiskLimitAtoms, eventRiskLimitAtoms, dailyVolumeLimitAtoms, monthlyVolumeLimitAtoms, maxOrderSizeAtoms, dailyStopLossAtoms, monthlyStopLossAtoms }`; all are nonnegative integer atoms, at most `10_000_000_000_000_000`. No independent VUSD balances are transmitted.
- `metrics`: `{ status, availableCapitalAtoms, currentRiskAtoms, dailyVolumeAtoms, monthlyVolumeAtoms, dailyPnlAtoms, monthlyPnlAtoms, activeMmOrders, dailyPeriodStart, monthlyPeriodStart }`. Status is `OFF | ON | DAILY_PAUSED | STOPPED`; period starts and `updatedAt` are UTC ISO-8601. Volume is executed MM gross notional; realized P&L comes from recorded MM sale/settlement position movements. Funding and Treasury returns are not P&L; participant-only fills are not MM volume.
- `categories`: rows include `{ categoryId, slug, title, enabled, overrides, effectiveLimits, currentRiskAtoms, dailyVolumeAtoms, monthlyVolumeAtoms, dailyPnlAtoms, monthlyPnlAtoms, activeMmOrders, stopReason, dailyPausedUntil }`. `overrides` has the same monetary keys with nullable values; null inherits globally. Effective values cannot exceed global limits, which bind all categories together. New/omitted categories are disabled.
- `activationBlockers` is a list of stable readiness codes. `runtimeEnabled` describes the operational runtime gate, `canManage` the current persisted user permission. A central ON setting still does not authorize unapproved, stale or halted market quotes.

PUT body is `{ expectedRevision, mode, limits, quoteLevels, baseQuoteSize, categories: [{ categoryId, enabled, overrides }], confirmActivation, confirmRiskIncrease, reason }`. Quote levels are 1..10; base size is 1..1_000_000 contracts; reason is 5..500 trimmed characters containing at least three letters/digits. Categories must be unique, known and active when enabled. Enabling (including newly selected categories) requires `confirmActivation`; an increased effective monetary limit requires `confirmRiskIncrease`. The confirmation is from the same SUPER_ADMIN reviewing the settings. Decreases take effect before new fills. PUT creates immutable global/category profile versions and history, increments revision, emits audit/outbox and cancels active MM quotes atomically; Worker replans using the new limits. Participant orders and historical fills/positions remain intact.

Readiness checks cover runtime/pilot envelope, platform safety, selected categories, positive activation limits, sufficiently funded isolated wallets, compatible approved fair value, healthy Worker heartbeat and a valid Quote Engine preflight. Failures do not activate MM. Daily stop-loss latches until a manual update after the UTC day; monthly/critical stops require manual re-enabling. Runtime restarts and elapsed time do not automatically activate MM.

Domain failures return HTTP 409 `{ error, detail }`, where `error` is the first stable code and `detail` can list multiple blockers separated by `; `. A concurrent revision returns `mm_settings_revision_conflict`. Stable controls include `mm_settings_invalid`, `mm_super_admin_required`, `mm_category_invalid`, `mm_activation_confirmation_required`, `mm_risk_increase_confirmation_required`, `mm_daily_pause_active`, `mm_categories_required`, `mm_positive_limits_required`, `mm_runtime_risk_limit_exceeded`, `mm_settings_unavailable`, `mm_risk_engine_not_ready`, `mm_components_unhealthy`, `mm_quote_preflight_failed`, `mm_worker_heartbeat_stale`, `mm_daily_stop_loss_reached` and `mm_monthly_stop_loss_reached`; existing runtime/capital/fair-value/platform failures retain their codes. Authorization/CSRF failures preserve the ordinary middleware status.

Legacy MM capital has a persisted P&L-basis version of zero after upgrade; newly funded wallets use version one with full complete-set cost assigned to the approved outcome weights. Legacy basis or unknown current-month realized movements fails closed with `mm_pnl_basis_legacy`, `mm_pnl_basis_reconciliation_required`, `mm_pnl_history_incomplete` or `mm_pnl_history_unavailable`, depending on the activation/execution/automatic-stop boundary. History is preserved; old wallets must reach safe terminal reconciliation before reuse.

Per-execution controls run atomically under the existing safety/market protocol plus the persisted singleton settings row before the common Matching Engine mutates money or tokens. MM settlement shares that row so realized losses cannot race new fills; Treasury remains in deterministic wallet order for transfers. Controls can clip only MM-related quantity; participant matching keeps price-time priority and a participant GTC remainder remains in the book. A refresh that latches a stop commits already permitted partial fills and cancels MM remainders. See [the central operating contract](market-making-contract.md) and [ADR 0003](adr/0003-central-market-making.md).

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

- `GET /health` — gateway alias of `/health/live`; it must not 301 to another host or port
- `GET /health/live`
- `GET /health/ready`

`Seed:Enabled=false` is a strict no-op. An operator using it must provision treasury, system collateral account, an active admin and the required catalog externally, or also disable hourly automation.

The Compose profile is a local single-node demo bound to loopback. TLS termination, durable backups, HA, WORM audit storage and real-money compliance are explicitly outside the current MVP implementation. Bonded disputes and the persisted reconciliation safe-stop are implemented in the application and PostgreSQL schema.
