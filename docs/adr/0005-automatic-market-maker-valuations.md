# ADR 0005: Versioned automatic market-maker valuations

Status: accepted for implementation, 2026-10-22, following the operator's request. Live funding and activation remain explicit operations under ADR 0003.

## Decision

Keep the existing quote planner, matching, collateral, fee, scenario-risk and stop mechanisms. Add independent, versioned probability models for price direction, football, weather, earthquakes and economic releases. A model estimate is a forecast under stated assumptions, not a guaranteed or empirically calibrated probability. No model may use the Premarex book, initial publication probabilities or an even-split fallback.

Automatic renewal is opt-in **per exact capital approval**, including a reviewed model version and an initial immutable valuation. Manual approvals retain their original expiry. A preview neither transfers money nor enables quoting. Missing data, unsupported identities, known results, extreme probabilities, expired evidence or a changed question binding prevent new quotes. Existing latched stops require manual recovery.

An unconfirmed automatic proposal may receive an operator-requested evidence refresh through the conditional valuation route documented in the API contract. It replaces the exact still-pending proposal under the existing market lock, keeps all financial and quote parameters unchanged, and requires a separate review/confirmation. Provider failure, concurrent funding or replacement cannot turn a refresh into an additional mint or allocation. Short price-evidence leases remain unchanged; the admin can refresh them immediately before confirming.

Evidence snapshots are append-only and contain the exact market/outcome binding, input values and source times, model version, probabilities and expiry. Worker calculations and provider I/O occur before economic locks. Publishing a renewal takes the existing safety gate then market/group lock, rechecks the exact current approval and question binding and inserts one snapshot. A stale calculation cannot renew a replacement approval. Quotes and fills read evidence for the current approval only; no automatic capital allocation or future-market enrollment is introduced.

The first model versions are conservative baselines:

- Price: zero expected simple return lognormal diffusion; variance estimated from contiguous final provider candles, independent fresh underlying price, immutable strike and observation end. This is a modelling assumption, not a fitted physical drift or a universal Black–Scholes probability.
- Football: complete contemporaneous three-way quotes from at least two independent bookmaker keys, margin removed within each bookmaker before averaging. Provider quote timestamps determine freshness. No odds fallback.
- Weather: empirical frequency from at least 20 distinct valid ensemble members for the exact published location, local day, model and thresholds. Only before the local observation day starts. Retrieval time is labelled as retrieval time, never model issue time. Raw ensemble frequency is not labelled calibrated.
- Earthquakes: published, frozen monthly history (at least 36 months), exact boundary dataset, a fresh complete catalogue reading of the elapsed period. Count uses a Gamma–Poisson predictive distribution with historical overdispersion; magnitude uses an empirical exceedance hazard over the remaining fraction. These stationary baselines do not model aftershock clustering. An already satisfied condition cannot be quoted.
- Economy: empirical forecast errors from at least 30 strictly earlier, confirmed releases of the same provider, country, currency, event type and exact indicator name; a fresh identified calendar reading supplies the current forecast. The published previous value and epsilon remain fixed. Actuals, schedule drift and missing numeric inputs stop pricing.

Reject probabilities outside 1%–99%, rather than clipping a known result into an apparently tradeable forecast. Every valuation expires within 15 minutes and before the trading cutoff; price observations have a shorter lease. Input provenance and model limitations are available for operator review. Statistical out-of-sample calibration remains a separate operational task; tests establish implementation behavior, not predictive profitability.

## Rollout

Provider interfaces follow the official [Binance kline API](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints), [The Odds API v4](https://the-odds-api.com/liveapi/guides/v4/) and [Open-Meteo ensemble API](https://open-meteo.com/en/docs/ensemble-api). These sources describe data formats, not approval of Premarex forecasts. The separation of fair value from book midpoint is also described in [Polymarket's market-making documentation](https://docs.polymarket.com/trading/market-making); no proprietary Kalshi or Polymarket probability model is claimed.

Add the evidence table without rewriting existing approvals or economic history. Keep MM OFF while API and Worker versions overlap. Old binaries understand only the initial short-lived manual fair value and cannot enforce automatic model bindings. Update every binary before approving automatic policies. Rollback may remove an unused table, but fails closed once valuation evidence exists; use a forward repair. Existing manual proposals serialize identically when new optional fields are absent.
