# Economic-calendar market contract

This document is the normative behavior contract for automated `EconomicRelease` markets built from the ForexFactory economic calendar. Implementation detail belongs in code; changes to the behavior below require matching tests and documentation updates.

The source requirement document is «ТЗ — Экономический календарь и автоматическое создание рынков по экономическим событиям». Where that document conflicts with `AGENTS.md`, `docs/adr/0001-trading-and-collateral.md` or `docs/api-contract.md`, the deviation is recorded in «Deviations from the source requirement» below and the platform invariant wins.

## Source of data

The only calendar provider is a reachable [ForexFactoryScrapper](https://github.com/AtaCanYmc/ForexFactoryScrapper) instance. No paid third-party API is used.

- One request per calendar day against `GET /api/forex/daily?day&month&year`. `/api/bundle` is deliberately not used: it swallows per-day failures and returns `HTTP 200` with a silently shortened list, which would be indistinguishable from "no events that day".
- The `day`/`month`/`year` parameters address a ForexFactory page, whose calendar day and clock are `America/New_York`. The provider therefore iterates New York calendar dates and converts each `Time` field from `dd/MM/yyyy HH:mm` in `America/New_York` to UTC.
- An entry whose local time is invalid (spring-forward gap) or ambiguous (fall-back overlap) is not convertible to a single UTC instant and is rejected as unparsable.
- `Mock` mode exists for development and tests and is valid only when the configured provider mode and the stored release provider are both `mock`.

Provider timeout, transport failure, malformed payload, identity mismatch, or disagreement between the two confirmations is retryable. It never selects a direction and never becomes an automatic void.

A single row whose instant cannot be placed on a timeline is different: it is dropped from that day's reading and counted, so no market is ever created from it. Dropping it cannot select a winner, and failing the whole day instead would let one permanently malformed row block every other release on it. During observation the same row is simply absent from both confirmations, which is already retryable and eventually stalls. Dropped rows are logged per day.

## Filters

A calendar entry is stored only when all of the following hold. Entries failing any of these are ignored entirely and never persisted.

- Impact is `high`. `low` and `medium` are ignored.
- Currency maps to an allowed country: `USD→US`, `EUR→EU`, `JPY→JP`, `GBP→GB`, `CNY→CN`, `CAD→CA`, `AUD→AU`, `CHF→CH`. Any other currency is ignored.
- The event name is present and is Latin-script English text.

A stored release becomes a market group only when, additionally:

- both `Forecast` and `Previous` are present and each parses to a number;
- the release is not already linked to markets;
- the publish time is far enough in the future (see «Timeline and boundaries»).

A stored release that fails these market-creation conditions stays in status `Discovered` with a recorded `SkipReason` and never receives markets. This is the required behavior: the event is kept, the market is not created.

## Numeric normalisation

Both the raw string and the normalised number are persisted for forecast, previous and actual. Raw is for display and audit; the number is for comparison.

`EconomicValueParser` accepts an optional sign, digits with an optional single decimal point, optional `,` thousands separators, an optional trailing `%`, and an optional magnitude suffix `K`, `M`, `B` or `T` (`10^3`, `10^6`, `10^9`, `10^12`). A percent sign is dropped without rescaling, so `0.2%` normalises to `0.2` and stays comparable with `-0.3%`. Everything else — including `n/a`, an empty string, ranges, and `<`/`>` bounds — is unparsable.

Comparability is only ever assumed within one indicator, never across indicators.

## Timeline and boundaries

For a release publishing at `PublishTime` (UTC):

| Time | Required behavior |
| --- | --- |
| Weekly sync | The calendar for the next `SyncHorizonDays` days is fetched, filtered and upserted. Markets are created for eligible releases. |
| Market creation | Allowed only while `now + MinimumLead < PublishTime - BettingCutoff`. A late release never receives a market. |
| `[OpensAt, ClosesAt)` | Orders are accepted. `OpensAt` is the creation instant. |
| `ClosesAt = PublishTime - BettingCutoff` | Order acceptance ends. The first maintenance pass at or after the boundary transitions `Open -> Closing`, expires active remainders through `IOrderCommandService`, rechecks under lock that none remain, then transitions to `Closed`. |
| `ExpectedResolutionAt = PublishTime` | Resolution becomes possible. Nothing may resolve, be previewed, be confirmed, or settle before this instant. |
| `[PublishTime - BettingCutoff, PublishTime + StallAfter]` | The monitoring pass polls the provider for the actual value. The fetch is skipped before `ExpectedResolutionAt` because a value cannot exist yet. |
| After `PublishTime + StallAfter` | Without a valid actual the release becomes `Stalled`. It is not settled and not voided; it keeps being retried with backoff until an actual arrives. |
| After resolution | Settlement additionally waits the active five-minute challenge window and all dispute/incident gates, exactly like every other market. |

Boundary semantics are half-open: order acceptance is allowed before `ClosesAt` and forbidden exactly at it; resolution guards allow work at `ExpectedResolutionAt` and never before it.

`MarketStatus.Open` does not mean orders are accepted. Backend commands use `Market.AcceptsOrdersAt`; frontend presentation uses the shared time-aware tradeability helper.

Defaults: `BettingCutoff` 5 minutes, `StallAfter` 10 minutes, `MinimumLead` 15 minutes, `SyncHorizonDays` 28, weekly sync at Monday 05:00 UTC.

## Market group shape

One economic release produces one `PredictionEvent` containing exactly **three binary `EconomicRelease` markets**, one per variant:

| Variant | Market slug suffix | Outcomes |
| --- | --- | --- |
| `Increase` | `-increase` | `yes` / `no` |
| `Decrease` | `-decrease` | `yes` / `no` |
| `Unchanged` | `-unchanged` | `yes` / `no` |

`Increase` and `Decrease` describe the movement of the economic indicator itself relative to its previously published value. They never describe a currency, a sentiment, or an instrument price.

The three markets are created, closed and resolved as one unit. A release is never left with some variants resolved and others not.

The comparison tolerance is frozen together with the previous value when the market group is created, and resolution uses only the frozen value. Re-reading it from configuration would let an operator change the published rules of a market that is already trading.

A release is only ever observed and resolved by the provider that created it, because mock evidence must not settle a live market. Switching `EconomicCalendar:Mode` therefore strands releases created by the previous provider; the monitor reports them on every pass so the condition is visible.

An `EconomicRelease` market cannot be resolved or corrected one variant at a time. The resolution-correction workflow refuses it for the same reason. `POST /api/admin/markets/{id}/resolution-preview` and `POST /api/admin/resolutions/{id}/confirm` return `409 economic_release_group_resolution_required`, because resolving one variant by hand would settle it while its siblings stay closed.

The three markets live under one `PredictionEvent` whose `Grouping` is `MutuallyExclusive` and whose `SeriesKey` is `econ:{provider}:{country}:{indicator}`. That declaration is what makes the release browsable as one grouped event; the series key is what relates this occurrence to earlier readings of the same indicator, because the provider's release id is unique per occurrence.

## Frozen previous value

`PreviousValueNum` is captured when the market group is created and is immutable afterwards. Resolution compares the actual against this frozen value.

This is required because ForexFactory revises `Previous` in place, without a version or a timestamp, at the moment a release publishes. An observed revision (`-0.3% → -0.1%` for the same `data-event-id`) would otherwise silently change the resolution basis after participants have already traded.

The value reported by the provider alongside the actual is persisted separately as `ObservedPreviousValueRaw`/`ObservedPreviousValueNum`. When it differs from the frozen value the difference is recorded in the resolution evidence and logged; it never changes the outcome.

This mirrors the immutable period-start strike of hourly markets.

Measured provider behavior on 2026-08-13: `USD CB Leading Index m/m` was scheduled for 13:30:00 UTC, its actual appeared in the scrape 28 seconds later, and the same update silently moved `Previous` from `-0.5%` to `-0.4%`. The 12:30 UTC batch revised three more series in place. See `docs/research/forexfactory-scraper-feasibility.md`.

## Frozen publish time

`PublishTime` is equally immutable once the market group exists, because every published boundary derives from it. A later sync that reports a different publish time for a release with markets records the difference in `ProviderDriftNote` and surfaces it to admins; it never moves `ClosesAt` or `ExpectedResolutionAt`. Drift has its own column so a retry message cannot overwrite it. Schedule drift is real: on 2026-08-13 `USD Mortgage Delinquencies` moved from `09:30` to `10:30` and then to `10:29` on the page before its actual appeared.

The residual risk is a release that is rescheduled **earlier** than its frozen boundary: participants could keep trading until the frozen cutoff even though the value is already public. Resolution still cannot happen before the frozen `ExpectedResolutionAt`, so no rule is broken, but the drift is reported so an operator can suspend the markets. High-impact releases are rarely rescheduled and the weekly sync refreshes every release that has no markets yet.

## Initial probabilities

Probabilities are assigned once, at creation, from the release's classified event type and the sign of `Forecast - Previous`. They are never recomputed from the actual value; afterwards the price moves only through participant trading.

The three variant probabilities sum to `1.00`. Within each binary market, `yes` receives the variant probability and `no` receives the complement, so each market independently sums to `10_000` basis points.

| Event type | `Forecast = Previous` | `Forecast > Previous` | `Forecast < Previous` |
| --- | --- | --- | --- |
| `RateDecision` | 0.05 / 0.05 / 0.90 | 0.85 / 0.05 / 0.10 | 0.05 / 0.85 / 0.10 |
| `InflationCpiYoY` | 0.275 / 0.275 / 0.45 | 0.60 / 0.20 / 0.20 | 0.20 / 0.60 / 0.20 |
| `UnemploymentRate` | 0.275 / 0.275 / 0.45 | 0.60 / 0.20 / 0.20 | 0.20 / 0.60 / 0.20 |
| `Other` | 0.25 / 0.25 / 0.50 | 0.60 / 0.20 / 0.20 | 0.20 / 0.60 / 0.20 |

Order is `Increase / Decrease / Unchanged`.

Classification is name-based and conservative: `RateDecision` for policy-rate decisions, `InflationCpiYoY` for year-over-year CPI only (`CPI m/m` is `Other`), `UnemploymentRate` for the unemployment rate, `Other` for everything else.

## Winner and evidence

The actual value is accepted only from two confirmations that agree on the release identity, the publish time, the raw actual and the raw previous. Requiring agreement on `Previous` is what prevents reading a page mid-revision.

Direction is decided against the frozen previous value with a configured epsilon:

- `abs(actual - previous) < epsilon` resolves to `Unchanged`;
- otherwise `actual > previous` resolves to `Up` and `actual < previous` resolves to `Down`.

Epsilon exists for floating-point safety, is centrally configured, and may be overridden per event type. The epsilon actually applied is persisted in the evidence.

The forecast is not used in resolution. Ever.

Payouts per variant market:

| Direction | `Increase` | `Decrease` | `Unchanged` |
| --- | --- | --- | --- |
| `Up` | `yes` | `no` | `no` |
| `Down` | `no` | `yes` | `no` |
| `Unchanged` | `no` | `no` | `yes` |

Exactly one variant market resolves `yes`. The winning outcome receives `10_000` atoms and the loser `0`.

Accepted evidence is persisted immutably on each resolution: provider, external id, publish time, raw and normalised forecast/previous/actual, frozen versus observed previous, epsilon, direction, and both confirmation URLs.

## Normal state flow

```text
EconomicRelease: Discovered -> MarketsCreated -> AwaitingActual -> Resolved
Market (x3):     Open -> Closing -> Closed -> Resolving -> Settling -> Settled
```

`Stalled` is entered from `AwaitingActual` when the actual has not arrived by `PublishTime + StallAfter`, and is left again for `Resolved` once a valid actual is confirmed. `Discovered` is terminal for a release that never qualified for markets.

While `EconomicCalendar:Enabled` is true, the calendar monitor is the only pass that closes these markets; the generic scheduled lifecycle cycle skips them so the boundary is not worked twice. When the flag is switched off while markets already exist, the generic cycle takes them back and still performs the staged close, because closing releases risk and must stay available even with the owning automation disabled. Observation and resolution remain the calendar's own responsibility and simply wait.

`Resolved` is the terminal automation state. The markets reach `Settled` through the ordinary `IMarketSettlementService` batch, which enforces the challenge window, dispute and incident gates, and platform safe-stop.

## Identity, restart, and rolling deploy

```text
Release identity: (Provider, ExternalId)                unique
AutomationKey:    economic-release:v1:{provider}:{externalId}
Event slug:       econ-{provider}-{externalId}
Market slug:      econ-{provider}-{externalId}-{variant}
Variant link:     (ReleaseId, Variant) unique, MarketId unique
```

The ForexFactory `data-event-id` is unique per release occurrence, not per indicator series: the weekly `USD Unemployment Claims` carries `147008`, `147009`, `147010` on consecutive weeks. It is therefore a valid idempotency key on its own.

Synchronisation and market creation are idempotent through these unique keys, transactions and advisory locks. Re-running a sync updates existing releases and never creates a duplicate release, event, market or link.

The automation adds the enum values `MarketTemplate.EconomicRelease` and `ResolutionMethod.EconomicRelease`, which an older binary cannot deserialise. The automation is therefore **disabled by default** (`EconomicCalendar:Enabled=false`). It must only be enabled after every API and worker instance runs a binary that knows the new values, so no row carrying them can exist during the rollout window.

Existing release rows are economic and audit history and are never deleted to free an identity.

## Deviations from the source requirement

1. **Three binary markets instead of one three-outcome market.** The requirement asks for one market per event with `Increase`/`Decrease`/`Unchanged`, each having `YES` and `NO`. The trading engine mints participant complete sets only from two complementary BUY legs on a binary market (`EfOrderCommandService`, `OrderMatchingEngine.IsCompatibleCompleteSet`), and ADR 0001 places N-outcome basket matching outside launch scope. A single three-outcome market would therefore be untradeable without System MM inventory, which `AGENTS.md` forbids. Three binary markets give each variant its own real `YES`/`NO` book with participant-to-participant minting, and reproduce the required settlement table exactly. The "one event, at most one market group" idempotency requirement is preserved through the unique release identity and the unique `(ReleaseId, Variant)` link.
2. **Close is staged, not instantaneous.** The requirement sets `status = closed` at `PublishTime - 5 minutes`. Closing a tradeable market here is the platform's staged operation: `Open -> Closing`, expire remainders, recheck under lock, then `Closed`. Order acceptance stops exactly at the boundary, which is the observable requirement.
3. **Settlement keeps the platform gates.** The requirement settles as soon as the actual arrives. Resolution is automatic and immediate, but payout still waits the five-minute challenge window and the dispute/incident/safe-stop gates that apply to every market.
4. **Resolution uses the frozen previous value.** The requirement compares the actual with `previous_value_num` without stating which reading wins when the provider revises it. Freezing at creation is the only choice that keeps the basis participants traded on. See «Frozen previous value».
5. **Titles are Russian with the English indicator name preserved.** The requirement specifies an English question template and then asks for translation to Russian. The English question is stored verbatim in the prediction-event description and in each market's rules; the displayed titles are Russian and embed the untranslated English indicator name, because indicator names cannot be machine-translated reliably.
6. **`/api/forex/daily` per day instead of `/api/bundle`.** See «Source of data».
7. **Both confirmations may read the same instance.** The requirement names one scrapper. When `EconomicCalendar:VerificationBaseUrl` equals the primary URL, the guarantee is two independent reads of the same host rather than two independent hosts, which is what protects against reading a page mid-revision. Pointing the two URLs at separate scrapper instances strengthens it to independent hosts.
8. **Market rules are shown in Russian in the admin UI.** Public web copy is fully bilingual because the API reports the release facts as structured fields. The admin catalogue reconstructs titles in English from the authored shape but leaves the authored rules text as-is, exactly as it already does for manual markets.

## Regression map

At minimum, preserve these suites when changing this contract:

- value parsing, country mapping, event-type classification, probability tables, direction and epsilon, copy, and identity keys: `EconomicCalendarPlannerTests`;
- release entity invariants, frozen previous, status machine, retry accounting: `EconomicReleaseEntityTests`;
- provider parsing, timezone conversion, dual confirmation, retryable failures: `ForexFactoryCalendarProviderTests`;
- sync filtering, idempotency, market-group creation, safe-stop, minimum lead: `EconomicCalendarSyncTests`;
- betting cutoff, order expiry, staged close: `EconomicCalendarLifecycleTests`;
- actual observation, frozen-previous resolution, three-market atomicity, equality and epsilon, stall handling: `EconomicCalendarResolutionTests`;
- schema shape, migration registration, fail-closed rollback: `EconomicCalendarConfigurationTests`;
- HTTP contract and admin surface: `PublicMarketContractTests`, `AdminReadContractTests`;
- schema shape on real PostgreSQL, upgrade from the previous schema with existing market rows, and fail-closed rollback: `PostgresEconomicCalendarSchemaTests` with `ConnectionStrings__Postgres` set;
- migration chain application on real PostgreSQL: `PostgresTradingRaceTests` with `ConnectionStrings__Postgres` set.

`LiveEconomicCalendarEndToEndTests` runs the whole pipeline against a real ForexFactoryScrapper instance and a real PostgreSQL database. It is opt-in through `ECONOMIC_CALENDAR_E2E_BASE_URL` and is not part of CI, because it depends on live third-party data. Run it after any change to the provider, the filters or the resolution path:

```sh
ECONOMIC_CALENDAR_E2E_BASE_URL=http://127.0.0.1:5055 \
 ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=prediction_market_tests;Username=postgres;Password=postgres' \
 dotnet test tests/backend/PredictionMarket.Infrastructure.Tests --filter FullyQualifiedName~LiveEconomicCalendar
```

New time behavior requires tests immediately before, exactly at, and immediately after the boundary.
