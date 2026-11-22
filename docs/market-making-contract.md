# Central Market Making contract

The 2026-11-04 [Automatic (Smart MM + P2P) extension](automatic-market-making-contract.md) adds per-market modes alongside this unchanged Classic quote path. Its pricing/risk authorization, new simple-fee policy and coordinated deployment are recorded in [ADR 0007](adr/0007-smart-automatic-trading.md). Do not confuse LMSR with the independently sourced automatic valuations below.

This contract implements the operator's Market Making specification dated 2026-10-09. [ADR 0003](adr/0003-central-market-making.md) records the approved risk design. Central settings supplement the existing [isolated capital and fair-value pilot](market-maker-pilot.md).

## Permission and readiness

`EXCHANGE_ONLY` is the initial persisted mode. `EXCHANGE_WITH_MM` permits eligible, explicitly funded markets only in selected categories. Runtime disabled, platform safe-stop, missing approved capital/evidence, an expired quote lease, a halted risk engine, insufficient capital or a non-tradeable market still prevent MM execution.

The administrator must be an active `SUPER_ADMIN` for central settings, per-market quote controls and capital/fair-value approval. Enabling and increasing limits require a confirmation of the selected categories and reviewed limits by the same administrator; a second administrator and extra 2FA are not required. The same SUPER_ADMIN may confirm their own exact saved capital proposal; funding retries remain idempotent. Configuration changes have an expected revision and immutable actor/reason/before/after audit history. Decreases apply before the next execution and do not rewrite historical fills or open positions. The historical pilot's second-admin MM rule is superseded; resolution/correction approval rules are unchanged.

Activation checks the runtime, platform safety, requested capital, approved eligible markets and the persisted Worker/risk readiness. A rejected check returns its reason. Central activation never funds wallets, generates a probability estimate, renews expired evidence or automatically enables future markets.

## Limits and monitoring

Every money setting and monitor value is stored/transmitted in atoms; the UI edits VUSD. `10_000 atoms = 1 VUSD`. Capital is funding, order/volume limits are executed notional and risk limits are scenario loss. They are not interchangeable.

Global settings include MM Capital, Global Risk Limit, Event Risk Limit, Daily/Monthly Volume Limit, Max Order Size, Daily/Monthly Stop-Loss, Quote Levels (default 3) and Base Quote Size (default 4). A category may override the applicable limits; an unset override inherits globally. Aggregate global limits always remain binding.

The monitor reports status, free capital, current worst-case risk, daily/monthly executed MM volume, daily/monthly realized P&L, active MM orders, category usage and the UTC observation timestamp. The UI polls without navigation or page reload and preserves unsaved form values. [Trading fees](trading-fees-contract.md) apply independently of the MM switch: quote reserves and scenario risk include fees; actual BUY basis and SELL net proceeds include recorded fees. Fee revenue belongs to a separate wallet/report, while MM P&L includes MM's own trading expenses.

All periods use UTC: the daily window is `[00:00 UTC, next 00:00 UTC)`, and the monthly window begins on the first day at `00:00 UTC`. Fills exactly on the boundary belong to the new period; future-dated rows are excluded. MM volume counts the immutable MM trade once and excludes participant-only trades. P&L sums the recorded realized results of MM sale/settlement position movements in their realization period; allocation and Treasury movements are not trading profit. New approved complete sets assign their full cost basis to outcomes using the approved fair-value weights with deterministic integer remainder. The persisted P&L-basis version records this policy. Legacy basis versions or unknown current-month realized history fail closed for new MM exposure; immutable history is not rewritten or guessed.

Scenario risk evaluates every outcome using MM cash (including reserves) and inventory (including reserved tokens). The per-market capital envelope additionally counts adverse partial fills of remaining MM orders. Central event usage sums current position losses of its unfinished markets conservatively; global usage sums unfinished losses without cross-event profit offsets. A candidate fill is simulated against these terminal outcomes before execution. The engine rechecks the effective category/global limits under the same locks as execution.

## Execution and Smart Liquidity

The existing Matching Engine continues best-price then time priority, Transfer and binary complete-set matching. No separate MM matching/ledger/settlement path is introduced. Every MM candidate is checked before mutation; only its permitted quantity reaches matching. A clipped MM fill can coexist with additional participant fills. Unfilled participant GTC quantity remains active.

Quote Engine prices and spreads remain unchanged. The automatic valuation policy below adds an independent source of approved probabilities. For each proposed side/level, competitive participant quantity at prices equal to or better than that proposed quote reduces MM depth. Quantity already used at a better level is not counted again. Noncompetitive orders do not suppress MM quotes. Quote Levels and Base Quote Size remain the only new depth controls; there is no Target Liquidity.

Central OFF, disabled category or an automatic stop prevents new MM quotes and execution and cancels unfilled MM orders. Participant orders remain. Existing MM positions and obligations continue to the ordinary resolution/challenge/settlement flow.

Daily stop-loss pauses until manual resumption after the UTC day. Monthly stop-loss disables until manual re-enabling. Critical capital/Risk errors require manual recovery. Ledger invariant failures use the existing platform kill switch. Passing time or a Worker restart does not automatically resume MM after a latched stop.

A Classic pilot allocation is identified by its approved funding operation. Budget use and losses stay in their original approval channel across mode switches. Shared company capital, trade volume, and realized losses continue to cover both modes. Classic activation, heartbeat and valuation preflight select currently tradeable Classic markets with Classic funding. The worker also services outstanding company orders requiring cancellation.

## Transactions and rollout

MM execution/refresh, funding/return and MM settlement use the existing shared platform safety gate, market/grouped-market lock and persisted `system_trading_settings` singleton row before collateral, position or wallet mutation. This serializes cross-market risk, volume and realized P&L. Treasury remains in the deterministic wallet order used for actual money transfers, avoiding an inversion with compensation/dispute paths. Central configuration uses the exclusive safety gate and singleton row so a decrease or OFF change cannot race a fill. Worker stop evaluation releases its singleton transaction before per-market cleanup. Journals, fills, positions, wallet holds, risk/usage state and outbox commit atomically. A quote refresh that reaches a stop commits its permitted partial fills and stop, cancels only MM remainders and stops planning. Network/provider I/O remains outside these locks.

Before a transaction replaces several quotes or cleans up several accounts, it locks the market's active order wallets, fee wallet and applicable system wallets together, in ascending identifier order. A quote clipped by a participant limit may execute its allowed quantity. Any remainder that still crosses the opposite order is cancelled and its reservation released. A reduced loss limit permits quotes within the existing worst-case exposure. A category stop-loss limit of zero blocks Classic execution.

Apply `20261009095628_MarketMakingControl` with every MM runtime disabled, update all API and Worker binaries, then review readiness and enable explicitly. Migration seeds central OFF, disables prior quote configurations, adds explicit SUPER_ADMIN capability and versioned profiles, and preserves existing capital, approval, inventory, fill, journal and audit rows. Prior MM capital receives legacy P&L-basis version zero and cannot reopen exposure until safely reconciled. Existing administrators do not gain blanket SUPER_ADMIN capability; explicitly opt in the configured bootstrap administrator with `Seed:AdminIsSuperAdmin` / `SEED_ADMIN_IS_SUPER_ADMIN` (default false). Keep OFF across any overlap with old binaries. Configuration and economic history make destructive rollback unsafe; use a compatible forward repair.

## Automatic valuations

[ADR 0005](adr/0005-automatic-market-maker-valuations.md) adds versioned model valuations while retaining the existing quote planner, spreads and economic controls. A capital proposal may add `automaticModel` and `valuationId`, identifying a saved fresh server preview for that exact question, outcomes and version, together with its exact `fairValue`. Approval permits renewal for this market only. Manual proposals omit both fields and retain their original bytes and expiry. No more capital or future occurrence is enrolled.

`market_maker_valuations` stores append-only inputs, SHA-256 input/question bindings, source times, probabilities, expiry and current approval IDs. Provider I/O happens before publication locks. Publication rechecks question, time and exact approval under the existing safety/market locks. Replaced approvals and changed questions reject slow calculations. Fill guards use only evidence matching the active approval, model and binding. Failure uses the existing halt/cancel path; no model clears stops.

The refresh queue orders markets by persisted state `UpdatedAt`, oldest first. Before each attempt it commits that scheduling timestamp in a short shared-safety/market-lock transaction, then releases the locks before provider I/O. A batch deadline or restart therefore leaves progress recorded so other markets get their next turn. An attempt does not renew `LastRefreshAt`, the quote version or the book version: cancelled work cannot extend a quote lease, and stale quotes still fail closed by heartbeat TTL. Caller cancellation continues to propagate.

Price-direction evidence binds UP and DOWN to the published outcome identifiers. Twelve Data valuation uses the latest eligible provider tick and completed 15-minute history through that observation. A failed provider read can be retried in the same batch. An approved valuation already valid through the trading cutoff needs no renewal.

Baseline models and limitations are specified in ADR 0005; predictive calibration is not established. Football needs explicit market-level timestamps and two complete bookmaker keys. Weather needs matching returned location metadata and 20 distinct valid members; retrieval time is not model issue time. Earthquakes use the published frozen history and boundary version. Economic errors use strictly earlier confirmed releases of the same exact indicator. Missing data, known results and probabilities outside 1–99% stop pricing instead of invoking a fallback.

Apply `20261021202516_AutomaticMarketMakerValuations` with MM OFF across API/Worker overlap. Existing capital, orders, approvals and journals are untouched. The new table rejects UPDATE/DELETE; rollback fails closed once evidence exists.

## Verification

Pure tests cover competitive liquidity, price boundaries, adverse scenario loss and partial quantity limits. Disposable PostgreSQL tests cover fresh/previous-schema migration, cross-market shared volume/risk limits, stop/cancel behavior, matching price-time priority, partial GTC remainder, and transactionally balanced journals. API tests cover `SUPER_ADMIN`, CSRF, revision/confirmation and explicit readiness errors. The applicable full repository gates are required; PostgreSQL fixtures that return because no connection was provided do not count as race coverage.
