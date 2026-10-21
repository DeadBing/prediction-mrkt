# Football Odds market contract

Automatic MM evidence is independent of the initial publication probability: [ADR 0005](adr/0005-automatic-market-maker-valuations.md) requires a fresh matching fixture and two complete three-way bookmaker keys, removes margin within each book, then averages. The model requires explicit market-level update times; legacy bookmaker-level fallback timestamps remain usable for initial publication only. Worker batches odds per league. Missing/stale quotes never become MM fallback probabilities.

This document is the normative behavior contract for automated `FootballMatch` markets built from The Odds API. Implementation detail belongs in code; changes to the behavior below require matching tests and documentation updates.

The source requirement document is «ТЗ — подключение спортивных событий Football». Where that document conflicts with `AGENTS.md`, `docs/adr/0001-trading-and-collateral.md` or `docs/api-contract.md`, the deviation is recorded in «Deviations from the source requirement» below and the platform invariant wins.

## Source of data

The only live fixture and score provider is [The Odds API](https://the-odds-api.com/) `v4` at `https://api.the-odds-api.com/v4`. The Worker is the only process that holds `FootballOdds:ApiKey` / `ODDS_API_KEY`.

- Soccer only. The accepted sport keys start with `soccer_`. The MVP seeds Bundesliga (`soccer_germany_bundesliga`) and UEFA Champions League (`soccer_uefa_champs_league`) in `football_leagues`. The table can grow without a code change.
- Fixture list: `GET /v4/sports/{sport}/events` once per active league. The events endpoint is free and is never called per match. Live request paths are relative to `https://api.the-odds-api.com/v4/` and must not start with `/`; a leading slash would drop the `/v4` prefix.
- Odds: `GET /v4/sports/{sport}/odds` with `markets=h2h` for the selected nearest event ids in one request per league. Never one odds request per fixture.
- Scores: two independent reads of the scores endpoint. A fixture is accepted only when both confirmations agree on external id, sport key, both team names, completion and both scores.
- `Mock` mode exists for development and tests and is valid only when the configured provider mode and the stored match provider are both `mock`. The mock catalogue stamps each external id with the UTC calendar day and looks back through `daysFrom` previous days for scores, so an overnight fixture keeps the kickoff it was published with after midnight. A sliding hourly catalogue, or a stable id whose kickoff is recomputed from today's midnight, would never become eligible to resolve.

Provider timeout, transport failure, malformed payload, identity mismatch, or disagreement between the two score confirmations is retryable. It never selects a winner and never becomes an automatic void.

The credit-audit request log stores an API-key-free endpoint preview of at most 400 characters, ending in `...` when shortened. Batched `eventIds` can exceed this display limit; logging must still record the result and credit cost without aborting discovery or score confirmation. Outbound requests and the source URLs returned for resolution evidence retain the complete event-id list.

The monthly credit budget is 500 by default. Header values `x-requests-remaining`, `x-requests-used` and `x-requests-last` are the source of truth when present. A request is reserved in `football_odds_monthly_credit_usage` before it is sent. Odds reservations multiply the h2h cost by the number of configured `FootballOdds:Regions` (default `eu`). After the response, `x-requests-last` is reconciled against the UTC month of that reservation, including when the Worker clock has crossed midnight on the first of the month: extra billed credits are reserved or recorded on that same month even past the local cap so later requests in the month fail closed, and an over-reserve is released from that month. A missing `FootballOdds:ApiKey` with `Mode=OddsApi` fails closed.

## Filters

A fixture is stored only when all of the following hold:

- the sport key is an active row in `football_leagues`;
- the external id is at most 32 ASCII letters or digits;
- home and away teams are present and different;
- kickoff is UTC.

A stored fixture becomes a market group only when, additionally:

- the match is not already linked to markets;
- `TryPlan` succeeds: `now + MinimumLead < kickoff - BettingCutoff`;
- the number of active football events (`MarketsCreated`, `AwaitingScore`, `Stalled`) is below `MaxActiveEvents` (default 20).

A stored fixture that fails these market-creation conditions stays in status `Discovered` with a recorded `SkipReason` and never receives markets. The automation never invents teams, kickoff times or a result.

## Timeline and boundaries

For a fixture kicking off at `CommenceTime` (UTC):

| Time | Required behavior |
| --- | --- |
| Sync | The in-season fixture lists of active leagues are fetched at most once per `SyncIntervalHours` (default 6). The nearest eligible fixtures that still have a free active slot receive one batched h2h odds request. |
| Market creation | Allowed only while `now + MinimumLead < CommenceTime - BettingCutoff`. A late fixture never receives a market. |
| `[OpensAt, TradingClosesAt)` | Orders are accepted. `OpensAt` is the creation instant. |
| `TradingClosesAt = CommenceTime - BettingCutoff` | Order acceptance ends. Defaults to five minutes before kickoff. |
| `ClosesAt = CommenceTime` | The monitor transitions `Open\|Suspended -> Closing`, expires active remainders through `IOrderCommandService`, rechecks under lock that none remain, then transitions to `Closed`. |
| `ExpectedResolutionAt = CommenceTime + ObservationDelay` | Resolution becomes possible. Defaults to two hours after kickoff. Nothing may resolve, be previewed, be confirmed, or settle before this instant. `TradingClosesAt` is not a resolution boundary. |
| After `CommenceTime + StallAfter` | Without a confirmed score the match becomes `Stalled`. It is not settled and not voided; it keeps being retried with backoff until two readings agree. |
| After resolution | Settlement additionally waits the active five-minute challenge window and all dispute/incident gates, exactly like every other market. |

Boundary semantics are half-open: order acceptance is allowed before `TradingClosesAt` and forbidden exactly at it; resolution guards allow work at `ExpectedResolutionAt` and never before it.

`MarketStatus.Open` does not mean orders are accepted. Backend commands use `Market.AcceptsOrdersAt`; frontend presentation uses the shared time-aware tradeability helper.

Defaults: `BettingCutoff` 5 minutes, `MinimumLead` 15 minutes, `ObservationDelay` 120 minutes, `StallAfter` 24 hours, `SyncInterval` 6 hours, `MaxActiveEvents` 20, `MonthlyCreditLimit` 500.

## Market group shape

One fixture publishes one `PredictionEvent` (`Grouping = MutuallyExclusive`) and exactly three binary `FootballMatch` markets: `Home`, `Draw`, `Away`. Each market is a yes/no question. Exactly one variant settles as Yes after full time.

- Category slug `sports`, title «Спорт».
- Event slug `fb-{provider}-{externalId}`.
- Market slug `{event}-home|draw|away`.
- Series key `football:{provider}:{sportKey}`.
- Automation key `football-match:v1:{provider}:{externalEventId}`.
- Source interval `match`. Provider is `oddsapi` or `mock`.

HOME is a home win in regular time, DRAW is a draw, AWAY is an away win. Extra time and penalties are ignored. Score equality belongs to DRAW.

## Frozen fixture and frozen odds

After the market group is published the teams, kickoff, league, market type and outcomes do not change. A later provider revision is recorded as `ProviderDriftNote` and never rewrites the traded question.

h2h prices are used once to set the opening Yes probabilities (median implied probability per outcome, normalised to 10,000 bps). Each published Yes value stays in `500..9500`, and the three mutually exclusive Yes values are reallocated so they always sum to 10,000. Missing or unusable prices use the documented fallback `4000 / 2000 / 4000`. Later odds never change structure or probabilities.

## Winner and evidence

Resolution requires:

- elapsed `ExpectedResolutionAt`;
- every variant `Closed`;
- two agreeing Odds API score readings;
- identity match on external id, sport key, home team and away team;
- a seeded active administrator as the automation actor.

`Close > Strike` is not used. `HomeScore > AwayScore -> Home`; equality -> `Draw`; otherwise `Away`. Exactly one variant market resolves `yes` and the other two resolve `no`. Resolution method is `OddsApiScores`, or `MockOddsApiScores` for an explicitly mock market.

## Normal state flow

```text
Discovered -> MarketsCreated -> AwaitingScore -> Resolved
                    \                \
                     \                -> Stalled (still retried)
                      -> remains Discovered with SkipReason
```

The football monitor is always the only pass that closes these markets; the generic scheduled lifecycle cycle excludes them even when `FootballOdds:Enabled` is false, because its per-market close path would split the three-market unit. Switching the flag off disables discovery, odds, observation and resolution, but the monitor still performs the provider-free group close for existing matches.

Football discovery and football monitoring run in independent Worker loops and dependency-injection scopes. A slow events or odds fetch cannot postpone an already-created match's kickoff close or score observation. No provider request runs while a PostgreSQL advisory, row or transaction lock is held. Discovery fetches events (and selected odds) first; only then does it take the session advisory lock, recheck the sync interval and persist. Monitoring uses its cycle advisory lock only for the provider-free group-close pass and releases the connection before confirmed score reads. Observed scores and the `Stalled` transition are then loaded with `FOR UPDATE`, rechecked, and saved in one short transaction so a second Worker cannot overwrite a score or move an already-resolved match back to an active status.

`Resolved` is the terminal automation state. The markets reach `Settled` through the ordinary `IMarketSettlementService` batch.

Manual preview, confirmation and single-variant resolution corrections are refused. `POST /api/admin/markets/{marketId}/resolution-corrections/preview` and `POST /api/admin/resolution-corrections/{correctionId}/confirm` return `409 football_match_group_correction_required`. Settlement uses the active correction of one market and does not re-check that exactly one sibling pays out, so a lone Draw correction after an automated Home win would leave two Yes vectors.

## Identity, restart, and rolling deploy

```text
Match identity:   (Provider, ExternalEventId)           unique
AutomationKey:    football-match:v1:{provider}:{externalEventId}
Event slug:       fb-{provider}-{externalEventId}
Market slug:      fb-{provider}-{externalEventId}-{variant}
Variant link:     (MatchId, Variant) unique, MarketId unique
League identity:  SportKey unique
```

Synchronisation and market creation are idempotent through these unique keys, transactions and advisory locks. Re-running a sync updates existing fixtures and never creates a duplicate match, event, market or link.

The automation adds the enum values `MarketTemplate.FootballMatch` and `ResolutionMethod.OddsApiScores` / `MockOddsApiScores`, which an older binary cannot deserialise. The process-level default remains `FootballOdds:Enabled=false`. Do not enable a bare Worker against a database that older API instances still serve.

Existing match rows are economic and audit history and are never deleted to free an identity. Rolling back `FootballOddsMarkets` fails closed once any `markets."Template" = 'FootballMatch'` row exists.

## Deviations from the source requirement

1. **Three binary markets instead of one three-outcome Match Winner market.** The requirement asks for one market with HOME / DRAW / AWAY. The trading engine mints participant complete sets only from two complementary BUY legs on a binary market, and ADR 0001 places N-outcome basket matching outside launch scope. A single three-outcome market would therefore be untradeable without System MM inventory, which `AGENTS.md` forbids. Three binary markets give each variant its own real `YES`/`NO` book with participant-to-participant minting.
2. **Close is staged, not instantaneous.** Closing a tradeable market here is the platform's staged operation: `Open -> Closing`, expire remainders, recheck under lock, then `Closed`.
3. **Settlement keeps the platform gates.** Resolution is automatic once two scores agree, but payout still waits the five-minute challenge window and the dispute/incident/safe-stop gates that apply to every market.
4. **Odds do not keep updating the market.** The requirement stores bookmaker prices. Those quotes are persisted for audit, but they never rewrite published structure or probabilities.
5. **No invented fixtures on provider failure.** The requirement's fallback keeps the last successful state. A failed events fetch records the error, retries later, and never creates teams, kickoff times or a result.
6. **MVP leagues are Bundesliga and UCL, not Premier League.** The requirement's example used Premier League; the agreed MVP catalogue is the two seeded `football_leagues` rows.
7. **`event_type = football` is an admin catalog family, not a separate event column.** The public event is a `PredictionEvent` with `Grouping = MutuallyExclusive`. Structured facts travel on each market as `footballMatch`.

## Regression map

At minimum, preserve these suites when changing this contract:

- planner, probabilities, slugs, resolver and copy: `FootballOddsPlannerTests`;
- match entity invariants, frozen fixture, status machine: `FootballMatchEntityTests`;
- provider parsing, `/v4` request URIs, region credit estimates, mock catalogue across midnight: `FootballOddsProviderTests`;
- sync, cap, immutability, staged close, dual-confirm resolution, fallback odds: `FootballOddsAutomationTests`;
- independent discovery/monitor loops and scopes: `FootballOddsWorkerLoopTests`;
- schema shape, migration registration, fail-closed rollback: `FootballOddsConfigurationTests`;
- monthly credit reservation and header reconcile: `OddsApiCreditLedgerTests`;
- HTTP contract and admin surface: `FootballOddsAdminContractTests`, `AdminReadContractTests`;
- schema shape on real PostgreSQL, upgrade from the previous schema with existing market rows, unique identity, enum round-trip, concurrent sync, concurrent score persistence, concurrent stall versus resolve and fail-closed rollback: `PostgresFootballOddsSchemaTests` with `ConnectionStrings__Postgres` set.

New time behavior requires tests immediately before, exactly at, and immediately after the boundary.
