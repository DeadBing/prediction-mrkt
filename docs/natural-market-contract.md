# Natural market contract

Optional automatic MM valuations follow [ADR 0005](adr/0005-automatic-market-maker-valuations.md), separately from publication probabilities. Weather needs at least 20 distinct valid members and provider-returned grid/time-zone/elevation metadata matching the frozen location; pricing stops at local observation-day start. Earthquakes need at least 36 frozen history months, the exact published GeoVersion and a fresh complete current-period catalogue. Already met conditions stop quotes. Publication fallback probabilities never feed MM. The baseline forecasts are not claimed to be calibrated and preserve the settlement rules below.

This document is the normative behavior contract for the automated `NaturalEarthquake` and `NaturalWeather` market families. Implementation detail belongs in code; changes to the behavior below require matching tests and documentation updates.

The source requirement document is «ТЗ — Natural Markets». Where that document conflicts with `AGENTS.md`, `docs/adr/0001-trading-and-collateral.md` or `docs/api-contract.md`, the deviation is recorded in «Deviations from the source requirement» below and the platform invariant wins.

## Scope

One catalogue category `natural` (`Природа`, created by automation on first use) holds both families. Each family owns its own occurrence table, its own provider, its own thresholds and its own settlement evidence, and shares nothing except the category and the generic `PredictionEvent` → `Market` → `yes`/`no` → resolution shape:

| Family | Template | Occurrence | Two questions |
| --- | --- | --- | --- |
| Earthquakes | `NaturalEarthquake` | one country and one UTC calendar month | `MaximumMagnitude`, `EarthquakeCount` |
| Daily temperature | `NaturalWeather` | one city and one local calendar day | `MaximumTemperature`, `MinimumTemperature` |

A third family is added by adding its own occurrence table, planner, provider abstraction and automation service, and by reusing `NaturalMarketOperations` for category creation, market infrastructure, the betting boundary and the staged close. Nothing in the shared code names earthquakes or temperature. The family is carried in the market template and in the structured market facts, not in the category, so the category never has to be split.

Both families are **disabled by default** and both write enum values (`MarketTemplate`, `ResolutionMethod`) that an older binary cannot deserialise. See «Identity, restart, and rolling deploy».

## Source of data

### USGS earthquake catalogue

The provider is the USGS FDSN event service, read as `GET fdsnws/event/1/query?format=geojson&starttime&endtime&minmagnitude&orderby=time-asc&limit=20000`.

- Windows are half-open `[start, end)`. The provider's `endtime` is **inclusive**, so the request is issued for `end - 1 ms`, and every parsed reading is re-checked against the half-open window afterwards. A quake exactly on a month boundary therefore belongs to exactly one month and can never be counted twice.
- Only features whose `properties.type` is `earthquake` are counted. Explicit non-earthquake types such as quarry blasts are skipped. A missing, blank or non-string type marks the snapshot incomplete and prevents withdrawals and final resolution from that snapshot.
- A feature whose origin time falls outside the requested half-open window was read but belongs to the neighbouring window; it is skipped and is not an unreadable row.
- A feature that cannot be read unambiguously (no id, no properties/geometry, unparsable magnitude, time or coordinates) is counted as an unreadable row and logged. Because it may be a quake of the window, it never silently lowers a count: a confirmed resolution read with any unreadable row is retryable, and an ended history window is not completed from such a read.
- `limit=20000` is the provider's result cap. A response holding that many features is treated as **truncated and retryable**, never as a complete window. Truncation would silently lower a count. `HTTP 400`, which the catalogue answers when a window exceeds its limit, is retryable for the same reason. So are `429`, any `5xx`, a timeout, a transport failure, malformed JSON and a payload whose `metadata.status` is not `200`.
- Ingestion reads a window once. History thresholds are published before anything can be traded on them, so a single confirmation is sufficient there.
- Resolution reads the complete period **twice** (`FetchConfirmedWindowAsync`), concurrently, and accepts the reading only when both confirmations describe the same catalogue.

Only the deciding facts are compared between confirmations: `id`, origin time, magnitude, latitude and longitude. `updated` is deliberately excluded, because the catalogue moves it whenever felt reports or products arrive without changing the origin, magnitude or location; comparing it would retry forever on an otherwise stable event.

A disagreement retries the **whole window** instead of dropping the disagreeing event. A count is an aggregate: removing one quake would answer the count question with a lower number, which is a silently different result rather than a missing row. This is the opposite of the economic-calendar rule, where one unplaceable calendar row is dropped because it cannot select a winner.

Both confirmations may point at the same host. When `NaturalEarthquake:VerificationBaseUrl` equals the primary URL, the guarantee is two independent reads rather than two independent hosts, which is what protects against reading the catalogue mid-revision.

### Open-Meteo temperature

Three endpoints are used, on three configurable hosts:

| Purpose | Endpoint | Default host |
| --- | --- | --- |
| Threshold | `v1/forecast` | `https://api.open-meteo.com` |
| Probability | `v1/ensemble?...&models={ensembleModel}` | `https://ensemble-api.open-meteo.com` |
| Settlement | `v1/forecast` | `https://historical-forecast-api.open-meteo.com` |

All three send the identical parameter set, built by one function:

```text
latitude, longitude, elevation,
daily=temperature_2m_max,temperature_2m_min,
timezone={city time zone}, temperature_unit=celsius,
cell_selection={land|sea|nearest},
start_date=end_date={target date}
```

Creation and settlement must describe the same question, so the coordinates, elevation, unit, time zone, cell selection and calendar day are read from the frozen occurrence row at settlement, never re-derived from the city configuration. `daily.time[0]` must equal the target date on every response; a payload reporting a different day is unusable.

A reading is unusable — and therefore retryable, or a reason not to create the market — when the payload shape is wrong, `error: true` is reported, the daily block or either series is missing, the minimum exceeds the maximum, or either value falls outside the plausible `-95 °C..65 °C` range.

Settlement reads the historical-forecast endpoint **twice** and requires both confirmations to report the same target date and exactly the same maximum and minimum. A value observed mid-revision must not decide a payout.

`Mock` mode exists for development and tests. Mock evidence is valid only when the configured provider mode and the stored occurrence provider are both `mock`; see «Lifecycle and resolution».

## Country attribution

Epicentres are assigned to a country from country boundaries embedded in the Infrastructure assembly as `natural-earth-10m-countries-v1.json.gz`: Natural Earth Admin 0 (public domain), trimmed to the sixteen supported countries, coordinates rounded to four decimals, 1 302 polygons with their holes and bounding boxes. The dataset declares its own identity, `natural-earth-10m-v1`, and that string is the `geoVersion` used everywhere.

The shipped dataset's `source` field reads `Natural Earth 1:10m Admin 0 Countries (public domain)`. `scripts/build_polygons.py` derives that label from the input file name (`10m` vs `50m`), so a regeneration from a different resolution updates provenance automatically. Changing the geometry still requires a new `geoVersion`.

- The dataset is parsed and indexed once per process into a one-degree grid, and the singleton is shared. Attribution performs no network or database I/O.
- `geoVersion` is stored on every observation, every ingestion ledger row and every occurrence, and it is written into the published market rules. Both history and settlement classify with the same version, so a published market stays reproducible even if a future release ships different boundaries.
- The USGS `place` string is never used to determine a country. It is stored on the observation for display and audit only.
- Attribution is **land only**, using the crossing-number rule with holes subtracted. An epicentre offshore of a supported country — including one the provider labels with that country's name — is attributed to no country and never enters any monthly maximum or count. Territorial waters and exclusive economic zones are not part of the published rule.
- Resolution refuses to run when the running binary's `geoVersion` differs from the one the occurrence was published with. The occurrence is moved to `AwaitingObservation`, a retry is scheduled with that reason, and an administrator must reconcile it. Automation never re-answers a published question against a different boundary set.
- A country that is active in configuration but absent from the dataset produces no market; the condition is logged on every provisioning pass.

Regenerate the dataset with `scripts/build_polygons.py` (see its header comment), replace the embedded resource, and bump the `version` string. A new version is a new question basis: markets published against the old version keep resolving only on a binary that still ships it.

## Earthquake thresholds and probabilities

Both thresholds come from the same history window: the `HistoryMonths` (default 24) **fully completed** UTC calendar months ending exactly where the traded month begins. Ingestion records the time each read starts. A read that starts before midnight and finishes in the new month stays provisional until another complete read starts at or after month end. An authoritative, fully readable refresh marks absent events withdrawn, retains their stored values for audit, and reactivates them if the provider reports them again. Counts, maxima and early conditions use active observations at the provider’s full magnitude precision.

Per history month, per country, over observations of the configured provider and `geoVersion` whose magnitude is at least `MinimumMagnitude`:

- `monthlyMaximumMagnitude` is the largest magnitude observed. A month with no qualifying quake contributes **0**, not a gap.
- `monthlyEarthquakeCount` is the number of distinct qualifying events, deduplicated by provider event id.

Bucketing happens in memory against explicit month boundaries rather than through a database date function, so the result cannot depend on a connection time zone.

Each threshold is then the median of its `HistoryMonths` values, rounded half-up. `NaturalRounding.RoundHalfUp` is `floor(value + 0.5)`: a half always rounds **towards positive infinity**, so `6.5 → 7` and `-3.5 → -3`. This is deliberately *not* "away from zero", which would give `-3.5 → -4`. An even sample averages the two central values, which is why a median of `7.5` exists and has to be rounded at all.

Each probability is the share of history months that would have satisfied the published threshold — `count(monthlyMaximumMagnitude >= calculatedMagnitude)` and `count(monthlyEarthquakeCount >= calculatedCount)`, each over the number of history months — converted to integer basis points with the same half-up rounding, then clamped to `500..9500` bps (5 %..95 %). It is never defaulted to 50 %.

Both values are stored: the raw ratio (legitimately `0` or `10 000`) and the published clamped value. The published rules state both, so a clamp is always visible.

The `no` outcome receives `10 000 − yesBps`, so each binary market sums to `10 000` basis points on its own.

### Threshold source

`NaturalThresholdSource` is stored per question and named in the published rules:

| Source | When | Values |
| --- | --- | --- |
| `History` | every one of the 24 history windows is recorded complete for this provider, `geoVersion` and magnitude filter | computed as above; the 24-value series are persisted as JSON with the occurrence |
| `LastKnownGood` | history is incomplete and this country has an earlier occurrence from the same provider, geography version, magnitude filter and history length whose thresholds were both `History` | the newest such occurrence's thresholds and both probabilities are reused verbatim; the series are stored empty |
| `Default` | history is incomplete and no earlier successful calculation exists | `FallbackMagnitude` (5), `FallbackCount` (5), raw and published probability `5 000` bps each |

A fallback never overwrites the stored successful calculation it was derived from. `NaturalEarthquake:AllowFallbackThresholds=false` turns both fallback paths off, in which case no market is created until the history is complete.

A history whose rounded median magnitude or count falls below `1` is not a tradeable question: `NaturalEarthquakeThresholds.FromHistory` returns null and the country is skipped for that month. Publishing "magnitude 0 or higher" would be true by construction, and clamping the attached probability to 5 % would be actively misleading. The persistence check constraints therefore enforce `CalculatedMagnitude BETWEEN 1 AND 12` and `CalculatedCount >= 1` on every stored occurrence. `LastKnownGood` and `Default` still use the configured fallback floor of `1`, because those paths never publish a computed-zero threshold.

## Weather thresholds and probabilities

The threshold is the deterministic forecast for the target date, rounded half-up: `max_temperature_threshold = roundHalfUp(temperature_2m_max)` and `min_temperature_threshold = roundHalfUp(temperature_2m_min)`. The unrounded forecast is persisted next to it.

If the forecast is missing, unavailable, reports a different day, is malformed, or is implausible, **the markets are simply not created**. No random threshold, no fixed threshold and no previous day's forecast is substituted. The next provisioning cycle retries.

The probability comes from the ensemble of the configured model (`gfs_seamless` by default), read for the same point and day:

- a member's series is `temperature_2m_max_memberNN` / `temperature_2m_min_memberNN`; the **unsuffixed** `temperature_2m_max` / `temperature_2m_min` series is the control member and is counted under the synthetic name `member00`;
- a member is **invalid**, and is excluded from both the numerator and the denominator, when either extreme is missing, is not a number, falls outside `-95 °C..65 °C`, or when its minimum exceeds its maximum — an internally inconsistent member cannot be trusted for either question, so it is discarded for both rather than half-used;
- `P(yes)` for the maximum question is the share of valid members with `member_max >= max_temperature_threshold`; for the minimum question it is the share with `member_min <= min_temperature_threshold`. The comparison operators match how the two markets resolve;
- both raw and clamped (`500..9500` bps) values are stored, exactly as for earthquakes.

When the ensemble is unavailable or returns fewer than `MinimumEnsembleMembers` (default 10) valid members, the request is retried **once** within the same provisioning attempt. If it still fails, the declared fallback is used: an even split of `5 000` bps for both questions, `probabilitySource = Fallback`, `ensembleMembers = 0`, `fallbackReason` of `EnsembleUnavailable` or `EnsembleInsufficientMembers`, and `fallbackDetail` holding the provider diagnostic (never localised, never a contract value). `fallbackReason` is `None` on an ensemble probability. A `Fallback` row with `None`, or an ensemble row with any other reason, is rejected by the database. A fallback is never presented as an ensemble reading: the published rules localise the reason code, and the admin `natural-weather` job turns `warning` while any fallback occurrence exists.

An ensemble failure does **not** prevent market creation — the threshold came from a usable forecast, which is what the market resolves on.

## Timeline and boundaries

Boundary semantics are half-open everywhere: order acceptance is allowed before the betting boundary and forbidden exactly at it; resolution guards allow work at `expectedResolutionAt` and never before it. `MarketStatus.Open` does not mean orders are accepted — backend commands use `Market.AcceptsOrdersAt`, and frontend presentation uses the shared time-aware tradeability helper.

### Earthquakes

For a traded month `[M0, M1)`:

| Time | Required behavior |
| --- | --- |
| Continuously | The ingestion loop reads the 24 history windows plus the open month. A closed window is read to completion once; the open month is re-read every `OpenWindowRefreshSeconds` (default 3 600). |
| `[M0, M0 + CreationGrace)` | The only window in which the month may be provisioned. Default grace is 6 hours. The clock is re-read inside the creation transaction, so a slow catalogue read cannot open a month whose grace has already expired. |
| `opensAt` | The creation instant. There is no scheduled market ahead of `M0`. |
| `tradingClosesAt` | Null. `BettingClosesAt` therefore equals `closesAt`: the month trades to its own end. |
| `closesAt = M1` | Order acceptance ends. The first market pass at or after the boundary transitions `Open|Suspended -> Closing`, expires active remainders through `IOrderCommandService`, rechecks under lock that none remain, then transitions to `Closed`. |
| `expectedResolutionAt = M1 + FinalSettlementDelay` | Resolution becomes possible. Default delay is 12 hours. Nothing resolves or settles before this instant. |
| After `expectedResolutionAt` | Both markets must be `Closed` and past their own `expectedResolutionAt`; then one confirmed re-read of `[M0, M1)` decides both questions in one transaction. |
| Failure | Every failure schedules a retry `RetrySeconds` (default 300) later. Nothing is voided. |
| After `M1 + FinalSettlementDelay + StallAfter` | Without a confirmed reading the occurrence becomes `Stalled` (default `StallAfter` 48 hours). It keeps retrying and waits for an administrator. |
| After resolution | Settlement additionally waits the five-minute challenge window and all dispute/incident/safe-stop gates, exactly like every other market. |

Worked example — Japan, April 2026, with defaults:

```text
history window        2024-04-01T00:00:00Z .. 2026-04-01T00:00:00Z   (April 2024 .. March 2026)
traded period         2026-04-01T00:00:00Z .. 2026-05-01T00:00:00Z
creation window       2026-04-01T00:00:00Z .. 2026-04-01T06:00:00Z
opensAt               the creation instant inside that window
tradingClosesAt       (none)
closesAt              2026-05-01T00:00:00Z
expectedResolutionAt  2026-05-01T12:00:00Z
stall boundary        2026-05-03T12:00:00Z
```

### Daily temperature

For a city time zone `Z` and a local target date `D`:

| Time | Required behavior |
| --- | --- |
| From `MarketCreationTimeLocal` on `D − 1` (default 12:00 local) | The city becomes eligible to publish `D`. Only the next local day is ever created, never a later one and never one that has already started. |
| Creation cut-off | Creation stops once `tradingClosesAt − now < MinimumLeadMinutes` (default 15). Both the clock and the window are re-derived inside the creation transaction. |
| `opensAt` | The creation instant. |
| `tradingClosesAt = localDayStart − BettingCloseBufferMinutes` (default 5) | Order acceptance ends. The first lifecycle pass at or after the boundary records `TradingEndedAt` and expires every resting order, because the market then observes the whole day with no possible match and holding reservations for another day would be unjustified. |
| `(tradingClosesAt, closesAt)` | Observation. The market stays `Open` and discoverable but read-only. |
| `closesAt = localDayEnd` | The staged close runs: `Open|Suspended -> Closing`, expire remainders, recheck under lock, `Closed`. |
| `expectedResolutionAt = localDayEnd + SettlementDelayMinutes` (default 360) | Settlement may first read the historical-forecast endpoint. |
| Failure | A retry is scheduled `SettlementRetryMinutes` (default 60) later. |
| After `SettlementMaxRetries` attempts (default 24) | The occurrence becomes `Stalled` and waits for an administrator. It is never voided. |
| After resolution | The same challenge window and gates as every other market. |

`localDayStart` and `localDayEnd` are computed from the city's stored IANA time zone. When local midnight does not exist because the clock jumped forward, the first instant that does exist on that date is used; an ambiguous wall clock resolves to its first occurrence, so a day still starts at the earliest instant showing that reading.

Worked example — Tokyo, 5 August 2026, with defaults:

```text
eligible from         2026-08-04 12:00 Asia/Tokyo  = 2026-08-04T03:00:00Z
last creation instant 2026-08-04 23:40 Asia/Tokyo  = 2026-08-04T14:40:00Z
localDayStart         2026-08-05 00:00 Asia/Tokyo  = 2026-08-04T15:00:00Z
tradingClosesAt       2026-08-04 23:55 Asia/Tokyo  = 2026-08-04T14:55:00Z
closesAt (localDayEnd)2026-08-06 00:00 Asia/Tokyo  = 2026-08-05T15:00:00Z
expectedResolutionAt  2026-08-06 06:00 Asia/Tokyo  = 2026-08-05T21:00:00Z
stall boundary        24 failed settlement attempts, one hour apart
```

## Market group shape

One occurrence produces one `PredictionEvent` containing exactly **two binary markets**, one per question:

| Family | Market slug suffix | Outcomes |
| --- | --- | --- |
| `MaximumMagnitude` | `-magnitude` | `yes` / `no` |
| `EarthquakeCount` | `-count` | `yes` / `no` |
| `MaximumTemperature` | `-max` | `yes` / `no` |
| `MinimumTemperature` | `-min` | `yes` / `no` |

The event declares `Grouping = Independent`: the two questions describe the same occurrence but settle on their own evidence and can both be `yes`, both be `no`, or disagree. Its `SeriesKey` relates this occurrence to earlier ones of the same country or city.

Both markets are created in one transaction together with the occurrence, the event, the collateral wallet, the market-maker configuration rows (created disabled, as for every automated family) and the `market.created` outbox messages. The event's `startsAt` is the period start (earthquakes) or the local day start (temperature).

Titles and rules are generated from the structured facts, in Russian, and each market's rules carry the specification's English question verbatim on the last line for audit. The rules also state the data source, the country/point definition, the threshold derivation and its source, both the raw and the published probability, the betting boundary and the resolution boundary.

## Lifecycle and resolution

The provider-free lifecycle pass of each family runs **even while the family is disabled**. Switching automation off must never strand participant exposure in `Open` or `Closing`, and must never leave weather reservations locked past the betting boundary. Disabling stops ingestion, provisioning, condition tracking and resolution only.

The generic scheduled lifecycle cycle explicitly excludes natural markets, so exactly one pass owns each of them.

### Earthquake condition tracking

While the month is open, the market pass records that a `yes` answer has already been determined. Stored observations of that country, `geoVersion` and month that pass the magnitude filter are ordered by origin time and then event id, and:

- the magnitude condition is met at the origin time of the earliest of them whose magnitude reaches the published threshold; that event's id is stored as the trigger;
- the count condition is met at the origin time of the `calculatedCount`-th of them. No single event is the trigger, so no trigger id is stored.

Only the first confirmation of each is kept, so a later provider revision cannot rewrite *when* the answer was determined. A met condition must fall inside the traded period. **This is not a resolution.** The market keeps trading until the month ends and pays out only after the confirmed full-period re-read.

### Resolution

An occurrence is resolved only when, re-checked under its row lock inside the transaction:

- its status is not already `Resolved`, and its scheduled retry is due;
- the traded period has ended (earthquakes) or the local day has ended (temperature);
- for earthquakes, the running `geoVersion` equals the published one; for temperature, the settlement reading describes the traded target date;
- the automation actor is still an active, unblocked administrator;
- the occurrence owns exactly one market per question;
- both markets are `Closed` and `now >= expectedResolutionAt` for both;
- neither market already carries a `MarketResolution`.

The provider identity is validated against the stored `Market.SourceProvider`, which must be exactly `usgs` or `mock` (earthquakes) or `openmeteo` or `mock` (temperature) and must equal the configured provider. This chooses the resolution method and is what makes mock evidence valid only for an explicitly mock market. Switching a family's `Mode` therefore strands occurrences created by the previous provider rather than settling them from the wrong source.

Winner selection:

- magnitude: `yes` when the confirmed maximum magnitude of the period is at least `calculatedMagnitude`. A period with no qualifying quake has a maximum of `0`, which is a valid `no`;
- count: `yes` when the confirmed number of distinct qualifying, in-country, in-period events is at least `calculatedCount`;
- maximum temperature: `yes` when `actual_temperature_2m_max >= max_temperature_threshold`;
- minimum temperature: `yes` when `actual_temperature_2m_min <= min_temperature_threshold`.

The actual temperature is compared **unrounded**. Rounding belongs to threshold creation only: an actual of `33.9 °C` against a threshold of `34 °C` is `no`, and rounding it first would turn a loss into a win.

Both markets of an occurrence are resolved in one transaction, each with its own confirmed resolution, payout vector (`10 000` atoms to the winner, `0` to the loser) and `market.resolution-confirmed` outbox message. An occurrence can never be left with one question paying out and the other still open.

The persisted evidence records the family, provider, occurrence identity, boundaries, thresholds and their sources, both probabilities, the observed values, both results, both confirmation URLs, the confirmation count, and — for earthquakes — the deciding event list and any recorded early determination. Earthquake occurrences store the full list ordered by UTC occurrence time and ordinal external ID. Each market resolution records the occurrence ID and the uppercase SHA-256 digest in `usgs-events-v1` format. Each UTF-8 line contains external ID, UTC timestamp (round-trip form with seven fractional digits and Z), magnitude, latitude and longitude joined by `|` and terminated by LF. Decimal values use invariant G29 formatting. This allows verification after PostgreSQL JSONB normalizes the source JSON. A busy month has the same two confirmed resolutions as a quiet one.

If the confirmed catalogue contradicts a published early determination (a condition was recorded as met, but the re-read reports a lower maximum or a smaller count), nothing is resolved. The occurrence is marked `Stalled` and a new contradiction is logged at critical level. An identical contradiction doubles the previous persisted retry interval up to six hours (or the configured retry delay if longer). A changed finding starts at the normal delay. Administrators can review immediately during this interval. Automation never silently flips a determination it has already published.

From either earthquake market's admin monitor, a platform administrator may propose accepting the final catalogue for both siblings with a written reason. This works for occurrences already marked `Stalled` by earlier versions. Proposal and confirmation independently repeat the complete two-source lookup before taking locks. Both use the occurrence's original location dataset, period, minimum magnitude and thresholds. A different active platform administrator confirms the same source URLs, early trigger facts, ordered event digest, count, maximum and derived results. A changed catalogue requires a new proposal. Both manual baselines, the full event evidence, the review signatures, the occurrence and the outbox commit together under the ordinary market locks and safety gate. The early timestamps survive for audit. An ordinary later catalogue that again supports the early determination can resolve the group automatically and retire a pending proposal.

Provider timeout, missing data, malformed data, identity mismatch, disagreement between confirmations, a missing administrator, an unclosed market and an unreached resolution boundary are all retryable. None of them ever selects a winner and none of them becomes an automatic void.

### Manual intervention

`POST /api/admin/markets` refuses the `NaturalEarthquake` and `NaturalWeather` templates with `409 natural_market_automation_only`: a hand-made market would have no occurrence behind it and nothing to settle it.

The per-market lifecycle route refuses `schedule`, `open`, `suspend`, `resume` and `close` with `409 natural_market_lifecycle_automation_only`, because the automation cycle also owns the betting boundary and the resting-order release.

`POST /api/admin/markets/{id}/resolution-preview` and `POST /api/admin/resolutions/{id}/confirm` refuse a natural market with `409 natural_market_resolution_automation_only` — confirmation as well as the proposal, so a proposal that predates the rule cannot be confirmed into a half-resolved occurrence — and `GET /api/admin/resolutions/pending` excludes natural markets so the manual workspace never offers an impossible single-market action.

For an already confirmed natural-market baseline, the append-only correction routes remain available. A stalled earthquake with no baseline uses the group review described above.

Activating a city whose IANA time zone this host cannot resolve returns `409 natural_city_time_zone_unavailable`; markets would otherwise be created against an unusable local calendar.

Deactivating a country or a city only decides whether the **next** occurrence opens. Occurrences that already exist keep running to settlement, because turning coverage off must never strand participant exposure.

After provider reads and calculations, publication rechecks the country or city under a shared lock on its coverage row. A committed deactivation prevents publication even when the worker had already selected the location. If creation acquires that lock first, the coverage change takes effect after the in-flight occurrence commits.

## Immutability

Everything a participant traded on is written once, in the creation transaction, and has no mutator afterwards.

| Frozen | Earthquakes | Daily temperature |
| --- | --- | --- |
| Question basis | `CalculatedMagnitude`, `CalculatedCount`, `MinimumMagnitude`, `GeoVersion`, `MonthlyMaximumMagnitudesJson`, `MonthlyCountsJson` | `MaximumThresholdCelsius`, `MinimumThresholdCelsius`, `ForecastMaximumCelsius`, `ForecastMinimumCelsius`, `EnsembleModel`, `CellSelection`, `TemperatureUnit` |
| Probability | raw and published bps per question, `MagnitudeThresholdSource`, `CountThresholdSource` | raw and published bps per question, `ProbabilitySource`, `FallbackReason`, `EnsembleMembers` |
| Period | `PeriodStart`, `PeriodEnd`, `HistoryStart`, `HistoryEnd`, `HistoryMonths` | `TargetDate`, `TimeZoneId`, `LocalDayStart`, `LocalDayEnd` |
| Location | `CountryCode` | `CityCode`, `Latitude`, `Longitude`, `Elevation` |
| Market | slug, title, rules, `Template`, `SourceProvider`, `SourceSymbol`, `SourceInterval`, `OpensAt`, `TradingClosesAt`, `ClosesAt`, `ExpectedResolutionAt`, outcome slugs and their initial probabilities | same |

How this is enforced:

- every one of those occurrence properties has a private setter and no update method; the only mutators are `AttachMarketGroup`, `RecordConditionMet`, `MarkAwaitingObservation`, `MarkStalled`, `RecordFinalObservation`/`RecordActual`, `MarkResolved`, `ScheduleRetry` and `ClearRetry`, and each of them writes only observation, status or retry state;
- `RecordConditionMet` is first-write-wins, and `RecordFinalObservation`, `RecordActual` and `MarkResolved` are no-ops once the occurrence is `Resolved`, so settlement is terminally idempotent;
- `Market` exposes no title, rules, threshold or boundary mutator at all; `ConfigureNaturalEarthquake` and `ConfigureNaturalWeather` are valid only on a `Draft` market of the matching template and require `ExpectedResolutionAt >= ClosesAt`;
- city coordinates, elevation and time zone are resolved once from the geocoding source and stored; geocoding is never repeated before a market, and settlement reads the occurrence row, not the city row;
- the admin surface can only toggle `IsActive` on a country or a city; there is no endpoint that edits a threshold, a probability or a boundary;
- PostgreSQL check constraints reject a `Resolved` row without its results, observation, evidence and timestamp, and reject a `Fallback` probability without a reason.

## Normal state flow

```text
Earthquake occurrence: MarketsCreated -> AwaitingObservation -> Resolved
Weather occurrence:    MarketsCreated -> AwaitingObservation -> Resolved
Market (x2):           Open -> Closing -> Closed -> Resolving -> Settling -> Settled
```

There is no discovery-only state: an occurrence row and its two markets are written in the same transaction, so `MarketsCreated` is the initial state and the database enforces that every stored occurrence already owns its event.

`AwaitingObservation` is entered on the first failed attempt after the period ends. `Stalled` is entered from `MarketsCreated` or `AwaitingObservation` — for earthquakes after `PeriodEnd + FinalSettlementDelay + StallAfter`, for temperature after the configured retry budget, and for either family immediately when a confirmed reading contradicts a published determination. A stalled occurrence keeps retrying and is left again for `Resolved` once a valid confirmed reading arrives. `Resolved` is the terminal automation state; the two markets reach `Settled` through the ordinary `IMarketSettlementService` batch with its challenge window, dispute, incident and safe-stop gates.

Weather markets additionally record `TradingEndedAt` at the betting boundary while their lifecycle status stays `Open`, exactly like hourly markets.

## Worker loops and locks

Four independent Worker loops, each in its own dependency-injection scope, each with its own cycle interval and per-iteration deadline, and each guarded by its own session advisory lock:

| Loop | Advisory lock | Default cycle / deadline |
| --- | --- | --- |
| Earthquake ingestion | `prediction-market:natural-earthquake-ingestion:v1` | 300 s / 600 s |
| Earthquake markets | `prediction-market:natural-earthquake-market:v1` | 60 s / 120 s |
| Weather markets | `prediction-market:natural-weather-market:v1` | 60 s / 180 s |
| Weather settlement | `prediction-market:natural-weather-settlement:v1` | 300 s / 180 s |

Ingestion is separate from the market loop because a full history backfill walks 25 provider windows and must never delay closing or resolving a live market. Weather settlement is separate from the weather market loop for the same reason: the market loop's interval has to stay well below the five-minute betting buffer.

Lock discipline:

- both market loops hold their cycle lock only for the provider-free close/betting pass and release it — together with the pooled connection — before any provider call;
- weather settlement acquires its cycle lock purely to elect a single writer, then releases it immediately, before the first provider request;
- earthquake ingestion holds its cycle lock for the whole ingestion pass, including provider reads. It is a coordination lock over the ingestion ledger only: it guards no market, order, wallet or collateral row, and the per-window persistence still runs in its own short transaction;
- every persisted effect is then revalidated under a row lock — `SELECT ... FOR UPDATE` on the occurrence, and the established market transaction lock on each market in ascending market-id order — so overlapping cycles cannot duplicate an observation, a retry attempt or a resolution;
- market creation additionally takes the shared `PlatformSafetyGate` inside its transaction, so provisioning is blocked while the platform is safe-stopped. Closing, expiration and the betting-boundary release stay available, because they only release risk.

## Identity, restart, and rolling deploy

```text
Earthquake occurrence:  (Provider, CountryCode, PeriodStart)                unique
Weather occurrence:     (Provider, CityCode, TargetDate)                    unique
Ingestion window:       (Provider, WindowStart, GeoVersion, MinimumMagnitude) unique
Observation:            (Provider, ExternalId)                              unique
Market link:            (OccurrenceId, Kind) unique, MarketId unique, ResolutionId unique
Event link:             PredictionEventId unique per occurrence table

AutomationKey (eq):     natural-earthquake:v1:{provider}:{country}:{yyyyMM}:{magnitude|count}
AutomationKey (wx):     natural-weather:v1:{provider}:{city}:{yyyy-MM-dd}:{max|min}
Event slug (eq):        natural-eq-{provider}-{country}-{yyyyMM}
Market slug (eq):       natural-eq-{provider}-{country}-{yyyyMM}-{magnitude|count}
Event slug (wx):        natural-wx-{provider}-{city}-{yyyyMMdd}
Market slug (wx):       natural-wx-{provider}-{city}-{yyyyMMdd}-{max|min}
SourceSymbol (eq):      {country}-{yyyyMM}          SourceInterval = month
SourceSymbol (wx):      {city}-{yyyyMMdd}           SourceInterval = day
SeriesKey (eq):         natural-earthquake:{provider}:{COUNTRY}
SeriesKey (wx):         natural-weather:{provider}:{city}
```

Every identity token is lower-cased and non-alphanumeric characters are replaced with `-`. `SourceSymbol` is bounded by its 32-character column, which is why the occurrence key is the compact form rather than the full slug.

Provisioning, ingestion and resolution are idempotent through these unique keys, transactions and row locks. Re-running a cycle updates existing rows and never creates a duplicate occurrence, event, market or link. A concurrently created ingestion ledger row is arbitrated by its unique index and simply re-read. An event slug that already exists blocks creation with a domain error rather than producing a second market group.

The market-cycle advisory lock covers the provider-free close pass and is released before provisioning. Each creation transaction acquires the shared `PlatformSafetyGate`, then locks the first `SystemMarketMaker` wallet row with `FOR UPDATE`, using the same deterministic `CreatedAt, Id` order in both natural families. Only after that lock is granted does it re-read the clock, creation boundary, occurrence and event identity, history completeness when applicable, and the shared `natural` category. A creator waiting for another worker therefore sees the committed occurrence and skips it without a failure. Provider I/O remains outside the creation transaction; unrelated event-slug collisions remain errors.

The provider event id is the deduplication key for observations, so an overlapping re-read applies a revision — seismic networks routinely revise magnitude, location and origin time for days — instead of counting the quake again.

Both families ship **disabled by default** (`NaturalEarthquake:Enabled=false`, `NaturalWeather:Enabled=false`). They write `MarketTemplate.NaturalEarthquake`/`NaturalWeather` and `ResolutionMethod.UsgsEarthquake`/`MockUsgsEarthquake`/`OpenMeteoTemperature`/`MockOpenMeteoTemperature`, which an older binary cannot deserialise. Enable each family only after every API and Worker instance runs a binary that knows the new values, so no row carrying them can exist during the rollout window.

The `NaturalMarkets` migration is append-only and its rollback fails closed: if any published natural market exists, `Down` raises instead of dropping the occurrence rows that explain those markets and their resolutions. Occurrence and observation rows are economic and audit history and are never deleted to free an identity.

## Deviations from the source requirement

1. **§45 «Коэффициенты» with `margin = 0.05` is not implemented; the published number is the initial probability.** Premarex is a participant-to-participant order book with fully backed complete sets at `10 000` atoms per set, and `AGENTS.md` forbids adding platform directional risk. Bookmaker odds with an overround are a different product: `odds = (1 / P) × (1 − margin)` implies a book that sums to more than 1, a counterparty who takes the other side, and a payout that is not the complete-set constant. What is published instead is each market's initial outcome probability in integer basis points, summing to exactly `10 000` across `yes` and `no`, stored as both the raw ratio and the clamped value. Prices move only through participant trading afterwards. A UI should therefore show the probability (`62 %`), or the equivalent contract price in VUSD (`0.62`), together with the payout constant `1 VUSD` per winning token — never a decimal odd, and never a margin.
2. **§20/§22 «досрочно установить YES» publishes the determination but does not resolve the market.** The condition being met is recorded with its trigger evidence and published as soon as confirmed provider data supports it, and both `conditionMetAt` and the trigger event id are exposed. The market keeps trading until the month ends and resolves only at the §23 boundary, from a confirmed re-read of the whole period. §23 itself prescribes exactly that re-read; resolving before `expectedResolutionAt` is a review defect in this codebase, and settlement additionally has to pass the challenge window and the dispute/incident/safe-stop gates that apply to every market. If a later catalogue revision contradicts a published determination, the occurrence stalls for an administrator instead of silently flipping.
3. **§24 fallback thresholds are implemented, but never anonymously.** `LastKnownGood` and `Default` behave as specified, the fallback never overwrites the stored successful calculation, and the condition is logged. Additionally the source is persisted per question, stated in the published market rules, and surfaced through the API and the admin read model. The residual product risk is real: a `Default` market publishes a fabricated threshold of `5` and a fabricated 50 % probability that describe no measured history, and participants trade against it. `NaturalEarthquake:AllowFallbackThresholds=false` turns both fallback paths off and creates no market until history is complete; consider that the safer production setting.
4. **§53/§35 `category = weather` is represented as one `natural` category.** The requirement names `category = natural, event_type = earthquake` in one example and `category = weather, event_type = daily_temperature` in the other, which would split the section §1 asks for. Both families live in the single `natural` category, and the family is carried by the market template and by the structured market facts (`naturalEarthquake` / `naturalWeather`), which is what clients filter and label on.
5. **`minmagnitude=3.0` counts are regional, not global-quality.** The USGS catalogue is comprehensively complete worldwide only around M4.5 and above; below that its completeness depends on contributing regional networks, so an M3.2 in Japan or California is far more likely to be catalogued than the same event elsewhere. The count question is therefore a question about the catalogue in that country, not about ground truth. It stays internally consistent and fair because the threshold, the history it came from and the settlement reading all use the same catalogue, the same magnitude filter and the same boundary dataset, and all of that is stated in the published rules. Raising `MinimumMagnitude` would improve comparability across countries at the cost of much smaller counts.
6. **Non-earthquake catalogue entries are excluded.** The requirement says «землетрясения» without naming a filter. Only features whose USGS `type` is `earthquake` are read, so explosions, quarry blasts and similar entries never contribute to a maximum or a count.
7. **Vietnam's stored time zone is `Asia/Bangkok`.** That is what the Open-Meteo geocoding source returned for Hanoi. It has the same `+07:00` offset as `Asia/Ho_Chi_Minh` and neither observes daylight saving, so every local day boundary is identical. The stored value is kept rather than corrected because the city row is frozen configuration and the geocoding source is the recorded provenance; Hanoi is inactive by default in any case.
8. **The USGS window is requested with an inclusive `endtime` one millisecond early.** The requirement gives `end_time = 2026-04-30T23:59:59Z`, which would drop the final second of the month. Windows are half-open `[M0, M1)` and the request compensates for the provider's inclusive parameter, so the whole month is covered exactly once.
9. **Close is staged, not instantaneous.** The requirement sets a status at a boundary. Closing a tradeable market here is the platform's staged operation: `Open -> Closing`, expire remainders, recheck under lock, then `Closed`. Order acceptance stops exactly at the boundary, which is the observable requirement.
10. **Titles and rules are Russian, with the English question preserved verbatim.** The requirement specifies English title templates. The displayed title is Russian, and the exact English question from §12, §17, §36 and §37 is stored as the last line of the market rules for audit.
11. **Monitoring is not «once per day».** §20 asks for a daily check. Condition tracking runs every market cycle (default 60 s) against the locally ingested catalogue, and ingestion re-reads the open month every hour by default. More frequent observation only makes a determination earlier and more accurate; it never changes what the market resolves on.

## Operational notes

- **Backfill before the first month can open.** History is complete only when all 24 history windows are recorded complete for the configured provider, `geoVersion` and magnitude filter. Ingestion reads at most `MaxWindowsPerCycle` (default 6) windows per cycle, every `IngestionCycleSeconds` (default 300), across 25 windows (24 history months plus the open month) — roughly five clean cycles, about 20 minutes. Enable ingestion well before a month boundary: the creation grace is only 6 hours, and a month that opens with incomplete history falls back to `LastKnownGood` or `Default` thresholds.
- **Per-cycle bounds.** Earthquake ingestion: 6 windows. Earthquake markets: 200 close candidates, then `MaxOccurrencesPerCycle` (default 100) each for provisioning, condition tracking and resolution. Weather markets: 400 lifecycle candidates and `MaxCitiesPerCycle` (default 50) provisioning candidates. Weather settlement: `MaxOccurrencesPerCycle` (default 100).
- **Response sizes and timeouts.** The earthquake clients allow a 48 MB response body with a 30-second timeout, because a busy global month at M3.0 is a large GeoJSON document. The weather clients allow 4 MB (forecast and settlement) and 8 MB (ensemble) with a 20-second timeout. A response over the buffer, or a request over the timeout, is retryable.
- **A very active month is split, not truncated.** If a window comes back at the 20 000-event result limit, ingestion halves it (up to six times, down to roughly twelve hours) and re-reads the pieces. A window that is still over the limit after that depth stays retryable and never completes; watch the ingestion rows in `GET /api/admin/natural/earthquakes` for a window whose `attempts` keep growing with a limit-related error, and raise `NaturalEarthquake:MinimumMagnitude` for that deployment if it happens.
- **Before enabling the earthquake family:** every API and Worker instance runs the new binary; the migration is applied; a seeded active administrator exists; `GET /api/admin/natural/config` reports the expected `geoVersion` and the intended active countries; the ingestion ledger shows 24 completed history windows with no `lastError`; the current month is at least `CreationGrace` away; and a decision has been taken on `AllowFallbackThresholds`.
- **Before enabling the weather family:** the same binary/migration/administrator checks; every intended active city resolves its IANA time zone on the host (activation refuses otherwise); the three Open-Meteo hosts are reachable from the Worker; and the operator accepts that a fallback probability may be published when the ensemble is unavailable — the `natural-weather` job turns `warning` whenever one exists.
- **Both admin jobs report `paused` while their family is disabled.** `natural-earthquake` turns `warning` on stalled occurrences or ingestion errors; `natural-weather` turns `warning` on stalled occurrences or any fallback probability.
- **Weather settlement retries use `SettlementRetryMinutes`.** There is no `NaturalWeather:RetrySeconds` key; earthquake retries still use `NaturalEarthquake:RetrySeconds`.

Weather publication and observation require the requested time zone, explicit Celsius units for every temperature series used, and resolved grid coordinates and elevation. The settlement worker closes its coordination connection before provider I/O. At the betting boundary the market stays in observation and retries every active remainder after a restart. The per-cycle city budget applies to eligible provider work and rotates its first candidate.

## Regression map

At minimum, preserve these suites when changing this contract:

- rounding, median, probability clamping, threshold derivation, ensemble counting, window planning, time-zone day boundaries, identity keys and copy: `tests/backend/PredictionMarket.Application.Tests/NaturalMarketPlannerTests.cs`;
- occurrence and observation invariants, immutability, first-write-wins condition tracking, status machine, retry accounting: `tests/backend/PredictionMarket.Domain.Tests/NaturalMarketEntityTests.cs`;
- USGS URL shape and window semantics, `type` filtering, result-limit truncation, dual-confirmation comparison, Open-Meteo parameter set, ensemble member parsing and validity, retryable failures: `tests/backend/PredictionMarket.Infrastructure.Tests/NaturalMarketProviderTests.cs`;
- ingestion ledger and completeness, provisioning grace, threshold sources and fallback, condition tracking, staged close, confirmed full-period resolution, contradiction stalling, `geoVersion` refusal: `tests/backend/PredictionMarket.Infrastructure.Tests/NaturalEarthquakeAutomationTests.cs`;
- creation window and minimum lead, forecast refusal, ensemble retry and fallback recording, betting-boundary order release, unrounded settlement comparison, retry budget and stalling: `tests/backend/PredictionMarket.Infrastructure.Tests/NaturalWeatherAutomationTests.cs`;
- schema shape, unique indexes, check constraints, migration registration and seed rows: `tests/backend/PredictionMarket.Infrastructure.Tests/NaturalMarketConfigurationTests.cs`;
- schema shape on real PostgreSQL, upgrade from the previous schema with existing market rows, and fail-closed rollback: `tests/backend/PredictionMarket.Infrastructure.Tests/PostgresNaturalMarketSchemaTests.cs` with `ConnectionStrings__Postgres` set;
- admin guards, the two activation endpoints, the three read models, the job entries and the public market facts: `tests/backend/PredictionMarket.Api.Tests/NaturalMarketAdminContractTests.cs`;
- bilingual public copy derived from the structured market facts: `apps/web/lib/natural-copy.test.ts`;
- migration chain application on real PostgreSQL: `PostgresTradingRaceTests` with `ConnectionStrings__Postgres` set.

New time behavior requires tests immediately before, exactly at, and immediately after the boundary.
