# Automatic (Smart MM + P2P)

See [ADR 0007](adr/0007-smart-automatic-trading.md) for approved economics, locking, pricing and rollout. The existing Market Making page contains Overview, Classic MM, P2P Settings, Automatic Settings, Risk Monitoring and Execution History. All new configuration remains on this page and is bilingual.

Modes are `ClassicMm`, `P2POnly`, `Automatic`. Classic uses its existing quoting and execution. P2POnly excludes company liquidity and retains company positions/obligations. Automatic checks P2P first, then permits bounded LMSR execution of whole contracts from an explicitly funded wallet.

Settings inherit Global → Category → Market per field; omission/null selects Inherit. Trading mode changes retain every other saved field. `lmsrB=200`, `initialYesPriceAtoms=5000`, `minimumPriceAtoms=100`, `maximumPriceAtoms=9900`, `priceTickAtoms=100`, `maxMmFillPerOrderAtoms=1000000` (100 VUSD) and `eventRiskLimitAtoms=5000000` (500 VUSD). Initial NO is 10000 minus initial YES. Other money ceilings initially inherit the existing central configuration; operators must save positive risk/capital/volume/stop authorization before execution.

Global and category configuration can advance while historical, unfunded, or multi-outcome markets exist. When a scope first switches live binary markets into Automatic, at least one eligible market must already have capital. Every live funded binary market retains its backing and LMSR checks. Historical curve parameters are preserved. A nonbinary market inheriting Automatic uses P2POnly. An explicit request to activate a nonbinary market is rejected.

An existing central risk profile remains a hard ceiling on Automatic capital, risk, daily/monthly volume and stop limits; category fields inherit the existing category overrides before applying explicit Automatic overrides. With funded Smart states present, Classic quote/execution/funding also checks the shared lower ceiling. Classic-only installations keep their prior behavior. Smart's per-original-order fill cap is a separate setting from Classic's order cap. Settlement immediately charges a terminal market’s cash shortfall to its market, event, category and global risk. Returning capital preserves that loss in the same aggregates. Settled and voided market reports use the actual cash result.

`tradingFeeRate` is a fraction (0.02 = 2%). New simple-fee orders freeze the profile ID, revision, model and rate. Fees are ceil(executed notional × rate) atoms per fill and participant side. Fills/cancellations cannot charge the unfilled quantity. Fees are neither MM cash nor collateral. The client previews the maximum fee-inclusive cost and possible winning return, including negative returns near 0.99.

The funding form allocates cumulative capital and an event loss envelope, and mints a specified additional number of complete sets from that capital. Each set costs 1 VUSD. Keep free cash as well as inventory when both BUY and SELL support are required. Funding is explicit, idempotent and bounded by aggregate limits. It does not enable the legacy Classic quote worker.

When risk-reduction priority is enabled, a risk-reducing order may execute its reducing prefix, but stops before continuing into fresh exposure on the other outcome. The loss-protection and hard limits still apply to every contract. Standby/re-entry uses hysteresis and a recent execution window plus the actually usable direct/implied participant book; a stale high P2P rate cannot hide absent current liquidity. The rolling P2P fill rate is P2P gross executed notional divided by total P2P plus Smart gross notional, using the same monetary denominator as the monitoring share. A complete-set match includes both participant-funded fill legs, jointly one VUSD per set. LMSR b accepts at most six decimal places, matching its persisted scale without silent rounding.

Daily/monthly stop-loss latches persist across restarts, UTC boundaries and runtime OFF. A global latch applies to every Smart market. A category latch applies to its category, and a tighter market stop-loss uses only that market’s realized P&L. The scope is stored separately from market lifecycle. Fills and settlement record reached limits in the same transaction as the movements. A projected loss can clip an order, and by itself leaves the breaker open. Explicit administrative OFF then ON for the affected scope resets the latch, after which every normal eligibility/risk check runs again. Merely polling, changing fees or restoring provider availability does not clear it.

Live monitoring reports tradeability, configured mode, Smart status, quotes, net Smart contract sales, scenario outcomes, allocated/reserved/available capital, gross executed notional, P2P share, fee revenue and realized trading P&L. Net and worst-case company P&L include earned fees and deduct reported expenses. Reported volumes count the immutable fill legs. A participant-funded complete set contributes both legs, totaling exactly 1 VUSD per set. UTC daily/monthly windows are half-open, future rows excluded. Existing liabilities remain visible after a mode change.

The execution history includes P2P, Classic and Smart fills and explicit Automatic unfilled/refusal records, with original order/account/fill identity, source, side, quantity, price, notional, fee and UTC time. Automatic traces also carry quotes and risk before and after execution, reason and state. History supports market/source filters and bounded pagination.

Acceptance requires focused mathematical/execution tests, at least 10,000 deterministic scenarios across b=100/200/400/700, real PostgreSQL concurrency and migration checks, API authorization/revision/CSRF checks, bilingual UI tests and the repository CI gates. A passing model simulation establishes accounting/math behavior, not forecast profitability.

## Market Making acceptance corrections

A settings save cancels Classic company quotes only in markets leaving Classic. The global user exposure ceiling is enforced over its own rolling window across markets, including when a market has a shorter measurement window or requests a higher cap.

Prepare the market’s LMSR parameters and limits, allocate capital in Risk Monitoring, then switch to Automatic. Funding is available before the switch. Active Classic quoting must be stopped before a Smart funding operation. A market with sufficient previously approved Classic capital can switch directly. The transition initializes its LMSR quote before the first order. The exclusive settings gate protects the backing and aggregate allocation checks through commit.

Quick and Limit tickets use an authenticated execution preview for both liquidity sources. When the participant book is empty the current LMSR price anchors the Quick price guard. The estimate includes executed quantities, notional, fees and winning return. The final command rechecks the market, the account and the limits.

A super administrator can enter the cumulative externally incurred expenses of one market in Automatic Settings. A revision and reason audit each correction. The default is zero. Operating expenses reduce realized and worst-case company P&L in Risk Monitoring. This reporting entry does not transfer money, replenish trading capital or grant more risk. The execution journal combines historical participant and Classic fills with Smart execution records without duplicating fill legs. Missing historical Smart measurements display as a dash.

Apply the additive `MarketMakingReportedCosts` migration before deploying the new binaries. Older writers preserve reported costs during the transition. Complete the API/worker rollout before making mode changes under the new rules. A rollback that would remove audited expense data is refused.

## HTTP and PostgreSQL workload

`SMART_MM_HTTP_LOAD=1` enables `Smart_load_ten_thousand_authenticated_http_scenarios` in the API tests. Supply `ConnectionStrings__Postgres` for a disposable PostgreSQL instance. The harness creates and drops its own database. Four markets with b = 100, 200, 400 and 700 each receive 2,500 order scenarios. Each stream alternates new resting orders, complementary P2P executions, and Smart YES/NO orders of changing size. It checks each fill quantity, both sources, the client order count and balanced journals. The run uses the in-process HTTP test server and real PostgreSQL. Only the test host’s ingress rate quotas are replaced. Separately, the mathematical suite exercises 10,000 independent simulated markets.

Verification on 2026-11-21 used PostgreSQL 18.4. The isolated 10,000-order HTTP workload completed in 175.5 seconds. The browser tests covered a Quick buy against an empty participant book and an idempotent retry after the order response was lost.

## Recorded mathematical verification (2026-11-04)

`AutomaticTradingMathTests` ran 2,500 independent markets and 30,000 order steps for each b: 10,000 markets and 120,000 steps total. Each market has twelve synthetic orders with budgets of 10–1,000 VUSD, synthetic participant depth of 0–80 contracts at 0.40–0.60, 3,000 VUSD funded inventory/cash, a 500 VUSD event loss ceiling and 100 VUSD Smart execution cap. These are deterministic stress scenarios, not market forecasts. Fill rate is executed/requested contracts; all monetary totals below are VUSD across the 2,500 markets, except maximum risk, which is the maximum for any one market.

| b | Maximum risk | Fill rate | Smart volume | P2P volume | Fees | Sum of per-market worst company outcomes, including fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 66.09 | 20.78% | 2,283,801.96 | 401,169.97 | 61,722.8380 | -31,238.6820 |
| 200 | 132.16 | 24.24% | 2,516,175.45 | 401,023.24 | 66,364.4386 | -89,457.2914 |
| 400 | 264.35 | 23.25% | 2,694,193.74 | 404,434.30 | 70,061.2468 | -181,213.3532 |
| 700 | 462.64 | 21.42% | 2,737,567.81 | 399,505.26 | 70,731.5666 | -271,566.8834 |

The test also records unfilled contracts, gross realized losses, realized P&L, all-YES/all-NO company outcomes, active order steps and capital turnover. Set `SMART_MM_SIMULATION_REPORT` to a fresh JSONL path when running `AutomaticTradingMathTests` to retain all metrics. The local verification report is `artifacts/automatic-tests/smart-mm-simulation.jsonl`. Measured mathematical-workload throughput was approximately 49,000–69,000 order steps/second, including assertions; it excludes HTTP, database, worker and network latency and is not an end-to-end capacity claim. Negative worst-case results remain possible within the explicit loss authorization even when fee revenue is positive.

## Integration and interface verification (2026-11-04)

The final Release solution run passed 1,647 tests: Domain 206, Application 343, API 330, Infrastructure 768. PostgreSQL scenarios ran against an isolated disposable PostgreSQL 18.4 instance using an explicit IPv4 connection. One unrelated opt-in live economic-calendar test was skipped because `ECONOMIC_CALENDAR_E2E_BASE_URL` was not configured. TRX results are in `artifacts/automatic-tests/results/automatic-verified_*.trx`; the complete console log is `artifacts/automatic-tests/backend-verified-console.log`.

Coverage includes fresh migration and upgrade with existing funds/orders/journals, append-only history and fail-closed rollback, P2P priority, complete-set matching, FOK atomicity, partial fills, fee snapshots/replay, concurrent per-user and cross-market limits, shared Classic/Smart ceilings, slow-I/O trading cutoff, Standby/re-entry including insufficient shared maker fee funds, persistent stop-loss, mode changes and terminal YES/NO settlement.

Backend restore/build passed with zero build warnings or errors, and EF reports no pending model changes. Frontend dependency installation, lint, typecheck, both unit-test chains and both production builds passed. Browser verification passed 19 public-web and 41 admin Playwright tests using Microsoft Edge/Chromium, including a live-adapter Automatic order above the legacy 25 VUSD cap and refreshed LMSR quotes. Desktop/mobile administration screenshots were inspected. Compose configuration and `git diff --check` passed. Production activation remains an explicit operator action; both Automatic switches default to OFF.

The deterministic comparison runs 2,500 independent markets and 30,000 order steps for each b, totaling 10,000 markets and 120,000 steps. Its report includes MM/P2P notional, fill rate/remainder, risk, realized losses, collected fees, both company outcome results, active order steps and capital turnover. Synthetic P2P counterparties provide 0–80 contracts at 0.40–0.60; matching correctness, lifecycle and concurrent database limits are tested separately. Reported elapsed milliseconds and processed order steps per second measure only this mathematical workload with assertions, excluding database, HTTP and Worker latency; they are not a production capacity benchmark.
