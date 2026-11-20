# ADR 0007: Automatic trading with LMSR and participant liquidity

Status: accepted for implementation on 2026-11-04 by the operator's request to implement “Доработка Market Making и реализация Automatic (Smart MM + P2P)”. Production activation is a separate operator action.

## Decision

Introduce per-market `ClassicMm`, `P2POnly` and `Automatic`. Absence of new configuration preserves the existing Classic/P2P runtime behavior. Automatic has its own `AutomaticMarketMaking:Enabled` feature flag, false by default, and an administrator-controlled `automaticEnabled`, also false. It does not replace the independently sourced Classic valuation models in ADR 0005.

The specification authorizes directional Smart MM risk within an explicit allocation. This supersedes ADR 0001's launch prohibition only for this opt-in engine. Money remains integer atoms, contracts remain fully backed, SELL remains owned-only, platform safe-stop remains authoritative, and existing resolution/challenge/settlement controls are unchanged. LMSR prices are supply-dependent quotes, not independent forecasts or a guarantee of profitability.

Global, category and market JSON override profiles resolve individual fields in that order. Omission/null means inheritance. Global capital, risk, volume and stop ceilings remain binding. Revisions serialize every configuration update. Existing settings and exposure survive mode switches; obsolete company quote remainders are cancelled through the normal command service, participant orders remain. An existing LMSR state and its outcome binding survive switching away and back. Ordinary editing cannot change b or the initial offset while company positions or nonzero LMSR state remain.

Explicit SUPER_ADMIN funding uses an operation UUID and the existing market capital, proposal, Treasury, isolated `MarketMakerRisk` wallet and complete-set accounting. Capital is cumulative; complete sets are an additional approved mint, paid from that wallet. A pending Classic proposal blocks this action. An identical retry cannot fund/mint twice. No client money, prospective fees, automatic top-up, or early withdrawal funds Smart MM. The ordinary terminal settlement and capital-return services remain authoritative. Buying from Smart MM is bounded by its owned inventory; selling to it is bounded by its free cash.

## Pricing and execution

Binary LMSR uses a log-odds offset for the configured initial probability and stable LogSumExp/softplus arithmetic. q records signed net contracts sold by Smart MM only. P2P trades, funding, minting and Classic trades do not move q. Each whole contract uses the integrated cost difference, rounded up to the price tick for a client BUY and down for a client SELL; adjacent equal-price contracts form one immutable fill. Both pre- and post-trade mathematical prices must stay within the configured 0.01–0.99 interval. There is no boundary clamp providing unlimited inventory. The standard symmetric theoretical loss bound is b × ln(2); the independent cash/inventory risk checks are authoritative.

Every Automatic order uses the existing price/time P2P matcher first, including compatible complementary BUYs. Only the remainder is offered to Smart MM. A detached matching plan determines the full result before applying a FOK or partial-disabled order. No participant fills survive a failed FOK. GTC retains eligible remainders, IOC cancels them. Settings never alter historical fill prices or active-order fee snapshots.

Smart state, temporary company order legs, actual fills, wallet/position reservations, balanced journals, fee revenue, execution traces and outbox commit in the same transaction. Lock order is existing shared safety gate → existing market/group lock → existing central settings singleton → collateral → sorted wallets → users/positions. Settings use the existing exclusive safety gate. No new advisory-lock identity or provider I/O is introduced. The same singleton serializes concurrent aggregate risk and funding decisions across markets.

The risk engine evaluates company terminal cash/inventory under both outcomes against funded capital. It excludes fee revenue and checks event/category/global scenario limits, cash/inventory, per-original-order notional, rolling per-user usage, UTC daily/monthly volume and realized stop losses. Guaranteed-loss protection separately forbids increasing `max(0, -max(resultYes, resultNo))`. Existing obligations and persistent state do not reset at a UTC boundary or process restart. Runtime OFF, platform stop or market cutoff prevents company execution while explicit cancellation remains available.

Simple percent fees are snapshotted for new Automatic/P2P orders. Legacy/Classic orders retain their original fee policy. The dedicated fee wallet is separate from risk capital. Details and rounding are in the trading-fees contract.

## Deployment and rollback

Apply `20261104182518_SmartAutomaticTrading` as an additive migration. Existing rows retain null order fee snapshots and the legacy profile model. Do not enable a new mode, simple fee profile or FOK while old API/Worker binaries remain: older binaries cannot honor the new modes/snapshots or deserialize FOK. Drain/stop old API and Worker instances, migrate, deploy every compatible binary, verify accounting and then enable explicitly. Feature flags and saved Automatic activation remain OFF by default. This is a coordinated activation requirement, not permission for an old writer to execute new economics.

Execution/configuration history is append-only at the database level. Down fails closed once new configuration, state, snapshots, FOK or execution history exists. Use a compatible forward repair; immutable fills and ledger history must never be rewritten.

## Acceptance clarification

The funded envelope and complete-set backing are checked when entering Automatic. Funding may precede the switch. The global per-user allowance and its own rolling window remain binding alongside the market limit. A settings edit that leaves a market in Classic retains its live company orders. The journal uses immutable fills from every mode and the recorded Smart traces when available. Externally incurred market expenses affect reported net company P&L only. The additive expense column and its rollback guard are described in the [Automatic contract](../automatic-market-making-contract.md).
