# Trading Fees contract

Accepted extension: 2026-10-09. Trading fees apply to participant and MM executions independently of the central Market Making switch. The historical zero-fee launch decision is superseded for future fills; previously executed fills and journals keep their original economics.

## Calculation and accounting

For each executed side, `feeVusd = quantity × feeRate × priceVusd × (1 − priceVusd)`. With integer contract prices, `feeAtoms = ceil(quantity × feeRate × priceAtoms × (10_000 − priceAtoms) / 10_000)`. Calculate with decimal arithmetic and round upward once per side of each actual fill to the next atom. One atom is `0.0001 VUSD`; rounding a displayed total to cents must not hide an expense. Rates are decimal coefficients, not percentages: `0.04` is 4%, with an effective fee of 1% of the possible payout at price 0.50. Accepted rates are `0..1` with at most six decimal places; defaults are taker `0.04`, maker `0`.

The submitted order is the taker for its immediate executions; the resting order is the maker. A GTC remainder becomes maker liquidity for later executions. Fees apply equally to BUY, SELL, direct resale and both participant-funded complete-set BUY legs. Unfilled placement, cancellation and expiration cost nothing. Final settlement and compensation add no trading fee.

Each immutable fill records its applied profile ID/revision, maker/taker rates and actual buyer/seller fee atoms. The category comes from the market's event. Legacy fills retain zero fee and an absent profile, rather than being charged or assigned a fabricated historical policy. A later fee update never recomputes an old fill.

BUY spends gross notional plus its fee and adds both to position cost basis. SELL receives gross notional less its fee; realized P&L deducts the proportional opening basis and the closing fee. Collateral funding and token supply remain gross, fully backed amounts. Separate balanced `TradingFee` journals credit the dedicated trading fee revenue wallet. Fill, reservations, wallets, positions, collateral, journal and outbox persist in the same existing financial transaction. Stable journal keys and order command replay prevent a second charge.

MM fees reduce the MM wallet's cash and scenario risk headroom. MM quote affordability includes the fee reserve, actual execution simulation deducts the applied fee, and realized MM P&L uses fee-inclusive position basis/net sale proceeds. The revenue wallet is separate from MM risk wallets; a participant's loss is never presented as company fee revenue.

## Reservations and rate changes

BUY reserves limit notional plus a conservative fee bound for every remaining contract. Let `peakPrice = min(limitPriceAtoms, 5_000)` and `maxRate = max(takerFeeRate, makerFeeRate)`; the per-contract fee bound is `ceil(maxRate × peakPrice × (10_000 − peakPrice) / 10_000)`. Reserving the ceiling per contract covers fragmented fills, including atom rounding. SELL reserves owned position quantity and deducts the closing fee from sale proceeds.

Before matching, effective profiles and affected wallet/order holds are re-read under the existing transaction/safety/market/wallet locks. Resting BUY orders use the rates effective at execution, with a locked top-up when needed. An unaffordable maker is excluded rather than producing an overdraft or aborting unrelated participant liquidity. Partial fills keep only the required remaining hold; price improvement and unused fee reserves return to available funds. Cancellation/expiration releases the persisted hold, including any fee reserve. Nullable legacy holds retain their original notional-only interpretation.

The public order command can carry the profile ID/revision used for the displayed preview. A changed profile rejects a new command with `trading_fee_profile_changed` before creating financial state; the user refreshes and reviews the updated expense. A stable replay of a completed command still returns its original fills.

## Administration and metrics

`GET /api/admin/trading-fees` requires an active Admin, is `no-store`, and returns `{ settings, revenue }`. `PUT` also requires CSRF and an active SUPER_ADMIN, using `expectedRevision`. No second administrator or additional 2FA is required. A stale revision returns `trading_fee_settings_revision_conflict`; invalid rates, duplicate/unknown category IDs and invalid overrides are rejected. Saved versions and the actor are retained in immutable audit/history.

Settings expose global maker/taker coefficients and category rows. A nullable category override inherits its corresponding global rate; zero explicitly means zero. A global update creates effective immutable profiles for categories, including inherited values. New categories inherit the global policy. Updates apply to future executions, including existing GTC remainders.

Revenue exposes today's and this month's collected fee atoms, lifetime collected fee atoms, lifetime trading volume and effective fee rate, plus category breakdowns. Today/month start at UTC midnight/the first UTC day of the month; future timestamps are excluded. Revenue is the sum of recorded fee debits/credits, never a fresh application of today's rates to historical volume. Volume sums gross fill notional once per direct trade; complete-set legs each contribute their own gross amount, jointly one fully backed set. `effectiveFeeRate = feeRevenueAtoms / grossTradingVolumeAtoms`, zero with no volume; it differs from the configured nonlinear formula coefficient.

The `/admin/trading-fees` section shows all settings and the five requested metrics with accessible information hints. Ordinary Admins can review but cannot save rates. Existing filtered client-statistics `companyPnl` remains a compatible field name and reports actual selected participant fees; its UI label is fee revenue, separately from MM P&L.

## Public interface

Every market exposes `tradingFees: { profileId, revision, takerFeeRate, makerFeeRate }`. Own order history exposes actual total fee atoms and fill details; own fills expose actual fee atoms, applied rate, profile ID and revision. Live and mock adapters map these to the same frontend model. Public market fills do not expose another account's private financial history.

Before either BUY or SELL submission, the ticket shows contract price, quantity, gross order value, estimated Trading Fee with a calculation hint, Total Cost/Net Proceeds, Potential Payout and Potential Profit after the opening fee. Quick-order estimates use executable depth and the taker rate. LIMIT previews disclose the conservative maximum, maker/taker distinction and dependence on actual executions, fragmentation, prices and future rate changes. The BUY affordability check includes the maximum reserve. A SELL disposes of the selected contracts and receives no future payout for those sold contracts; its net proceeds are shown explicitly. Filled-order and trade history use immutable actual fees, not current estimates. All copy and errors are bilingual.

## Migration and verification

The append-only fee migration adds profiles/settings/history and nullable legacy order holds plus fill fee fields without rewriting economic history. Fresh database and upgrade tests include existing orders, fills, balances and balanced journals. Down must refuse to erase used fee configuration or financial history; use a compatible forward repair.

Schema compatibility alone cannot make an old zero-fee trading binary obey the new policy. This change requires a coordinated cutover: the new `TradingFeeRevenue` wallet kind is also unreadable to old enum converters. Before the production migration, engage the existing persisted platform safe-stop and stop/drain every old API and Worker instance. Old instances may cancel legacy orders before migration; after migration, compatible binaries perform cancellation using the preserved nullable legacy hold. Apply the migration, start only compatible binaries, review readiness and then release safe-stop. Keep MM disabled until its fee-aware risk and reserve logic is present everywhere. Do not overlap old binaries with the migrated database or roll back to them. Local implementation and migration tests do not constitute production deployment or authorize MM activation.

Regression coverage includes direct BUY/SELL, complementary mint, partial fills, GTC maker/taker transition, category/global rate changes, immutable historical rates, reserve refunds/top-ups, unaffordable legacy makers, replay, balanced separate fee journals, no settlement fee, fee-aware MM risk, authorization, API/adapter parity and PostgreSQL upgrade/concurrency. Run all applicable repository CI gates.

The deployment workflow builds and validates before the outage, activates the existing safety gate only when the fee migration is pending, drains API and Worker, and saves a restricted PostgreSQL backup under `artifacts/deploy-backups/<release-sha>-<utc-timestamp>.pg_dump`. A pre-existing stop is preserved. Failure after cutover keeps API and Worker stopped. After successful deployment, an operator verifies the fee schema, public contract, compatible images and SUPER_ADMIN access, then uses the reconciliation-checked platform-safety recovery endpoint to release only the deployment-owned stop. The workflow deliberately does not clear an operator or reconciliation stop.
