# ADR 0001: Fully collateralized N-outcome CLOB

Status: accepted

## Context

The reference SQL modeled fixed-price purchases where the platform was the counterparty. Premarex requires a real order book, partial fills, resale, fully backed settlement, and markets with two to ten mutually exclusive outcomes. The launch product is participant-to-participant: Premarex must not need to quote or take directional risk to create binary liquidity.

## Decision

- A market owns 2–10 outcomes. Each outcome has an independent bid/ask ladder inside the market.
- A winning token redeems for `1 VUSD` (`10_000` atoms). A complete set contains one token of every outcome and is backed by exactly `1 VUSD` in market collateral.
- Provisioning transfers VUSD from a dedicated dormant system collateral account and mints initial complete-set inventory. This inventory is fully backed but does not authorize the account to quote or trade.
- A direct BUY/SELL match transfers an existing outcome token from the seller to the buyer. Users may sell only free tokens they own; margin, leverage and naked shorting are prohibited.
- In a binary `ManualBinary` or `PriceDirection` market, a participant BUY may also match a resting participant BUY on the opposite outcome when their limit prices sum to at least `1 VUSD`. The two users jointly fund exactly one new complete set per matched quantity; collateral and both outcome supplies grow atomically.
- The resting complementary BUY keeps its limit price. The later taker pays the complement to `1 VUSD`; when the submitted limits sum above `1 VUSD`, the taker receives the price improvement. Premarex does not keep the difference.
- Each binary mint execution persists two `CompleteSetMint` fill legs with one `ExecutionGroupId` and deterministic `MatchSequence`/`ExecutionIndex` ordering. Those legs have buyers but no artificial seller.
- Participant mint competes with direct SELL liquidity by effective taker price, then normal price-time ordering. Self-trade prevention applies to direct and complementary candidates.
- Users do not receive a separate public split/merge command. N-outcome basket matching and negative-risk conversion remain outside the launch scope.
- BUY orders reserve VUSD; SELL orders reserve position quantity. Limit GTC and guarded IOC are the only time-in-force combinations.
- Limit and quick user orders are capped server-side at `25 VUSD` (`250_000` atoms) of notional. The dormant `MarketMaker` source is exempt only for a future explicitly enabled phase.
- Matching uses price-time priority and executes direct trades at the resting order's price. PostgreSQL serializes commands by market and locks affected accounts, positions and collateral.
- Executable quotes need not sum to `1 VUSD` because of spreads. For binary markets, an opposite participant bid is also an implied ask at `1 VUSD − bid`. A separate indicative probability vector is normalized to exactly 100%.
- Void pays every outcome an equal fraction of the `1 VUSD` payout, using an integer payout vector with deterministic remainder distribution.
- Trading fees are zero in v1.
- At launch, Premarex places no orders, takes no directional risk, and does not guarantee a counterparty. `MarketMaker:Enabled` is false in production defaults; dormant domain/admin code is retained for later acceptance.

## Consequences

The trading schema uses wallets, balanced journals, market collateral, complete-set operations, positions, reservations, orders and immutable fills. Participant binary demand can create fully backed supply without a system quote, while direct resale continues to transfer existing tokens.

Read models and realtime consumers must preserve `FillKind`, `ExecutionGroupId`, `MatchSequence` and `ExecutionIndex`: a complete-set execution is one economic match represented by two outcome legs. Volume/history may display each outcome leg, but must not invent a seller or describe Premarex as the counterparty.

Public split/merge, N-outcome basket matching, negative-risk conversion and system market-making remain outside the launch scope. Enabling the retained System MM implementation requires a separate risk-capital and maker/checker decision.
