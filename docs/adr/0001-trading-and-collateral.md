# ADR 0001: Fully collateralized N-outcome CLOB

Status: accepted

The opt-in LMSR execution extension requested on 2026-11-04 is specified by [ADR 0007](0007-smart-automatic-trading.md). Its separately funded Smart MM authorization supersedes the launch no-directional-risk restriction only for the explicitly enabled Automatic mode; backing, journal atomicity, safe-stop and settlement invariants remain unchanged.

The central Market Making extension accepted for implementation on 2026-10-09 is described in [ADR 0003](0003-central-market-making.md). It adds an OFF-by-default category/global execution gate without replacing this collateral, matching or settlement model. The new specification supersedes the historical two-admin MM approval requirement: capital, fair value, quote controls and central activation require an active SUPER_ADMIN, who can confirm their own exact saved proposal. Independent sourced evidence, version checks and immutable financial history remain mandatory. Resolution/correction two-person rules are unchanged.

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
- Matching uses price-time priority and executes direct trades at the resting order's price. PostgreSQL serializes commands by market and locks affected accounts, positions and collateral. Matching reads client eligibility under ordered `FOR SHARE` locks through commit. Changes to client eligibility wait while a match is in progress. Risk alerts may reference the same clients concurrently.
- Executable quotes need not sum to `1 VUSD` because of spreads. For binary markets, an opposite participant bid is also an implied ask at `1 VUSD − bid`. A separate indicative probability vector is normalized to exactly 100%.
- Void pays every outcome an equal fraction of the `1 VUSD` payout, using an integer payout vector with deterministic remainder distribution.
- The historical v1 zero-fee policy is superseded for future fills by the accepted [Trading Fees extension](../trading-fees-contract.md): default taker coefficient `0.04`, maker `0`, versioned category/global policies, atomic separate fee journals and fee-aware reserves. Settlement adds no trading fee.
- At launch, Premarex places no orders, takes no directional risk, and does not guarantee a counterparty. `MarketMaker:Enabled` is false in production defaults; dormant domain/admin code is retained for later acceptance.

## Consequences

The trading schema uses wallets, balanced journals, market collateral, complete-set operations, positions, reservations, orders and immutable fills. Participant binary demand can create fully backed supply without a system quote, while direct resale continues to transfer existing tokens.

Read models and realtime consumers must preserve `FillKind`, `ExecutionGroupId`, `MatchSequence` and `ExecutionIndex`: a complete-set execution is one economic match represented by two outcome legs. Volume/history may display each outcome leg, but must not invent a seller or describe Premarex as the counterparty.

Public split/merge, N-outcome basket matching and negative-risk conversion remain outside the launch scope. The default participant-to-participant launch keeps System MM disabled. The separately approved, manually selected MM pilot follows the risk-capital decision below; implementing it does not authorize production activation.

## MM pilot risk-capital decision — 2026-09-09

- Each approved market receives its own `MarketMakerRisk` wallet. Treasury funds it with an atomic balanced journal. Legacy `SystemMarketMaker` inventory remains owned by its original account and fully backed; it is never relabelled or transferred into the pilot. The new wallet may mint only the complete sets explicitly included in the approval, paying market collateral in the same transaction.
- Two different active administrators propose and confirm the exact capital, maximum loss, additional complete sets and quote settings. Proposals have immutable request bytes, an expected budget revision and stable client IDs. A replacement cancels the pending proposal; confirmation retries cannot transfer or mint twice. Funding leaves quotes disabled. One administrator may start the approved configuration or stop/cancel it; changing its quote parameters or funding/loss limits requires another proposal and confirmation.
- For each possible winning outcome `i`, compute `cash available + cash reserved + quantity[i] * 10000` and add the negative part of each remaining order's terminal cash change. For BUY `j`, the per-token change is `(j == i ? 10000 : 0) - price - fee`; for SELL it is `price - (j == i ? 10000 : 0) - fee`. Remaining-order risk conservatively rounds the applicable maximum maker/taker fee per contract; actual execution deducts its immutable fee rounded once per fill. Inventory includes reserved tokens. Do not subtract reservations again. Worst loss is `max(0, lifetime funding - minimum terminal cash)`. This bounds arbitrary partial fills at the limit price or better; it does not assume every order fills or that opposite orders offset each other. Payout vectors sum to 10000 atoms.
- The quote planner clips quantities to the approved loss headroom, and order placement independently checks the same bound under the existing market/wallet lock protocol. Risk wallets cannot submit participant orders or quote another market. A limit below existing exposure leaves quotes stopped, keeps that exposure visible and reserves at least the existing worst loss against the pilot.
- `MarketMaker:MaxPilotLossAtoms` defaults to zero. Global usage is the conservative sum of active risk reservations plus positive finalized losses, without offsets between markets. Treasury's existing wallet row serializes all approvals and capital returns; no new advisory-lock identity is introduced. Finalized profits never automatically replenish the risk envelope.
- No automatic top-ups, early withdrawals, inventory unwind or dynamic allocation. After settlement, a separate short transaction returns the remaining cash to Treasury and persists the final result. Retries are idempotent; later positive credits can also be swept without resetting finalized loss usage. Platform safe-stop blocks funding, quoting and returns while cancellation stays available.

See [MM pilot operations and migration procedure](../market-maker-pilot.md). Keep runtime disabled across the migration and until all API/worker binaries support the new wallet kind. After any capital approval, rollback must use a compatible forward repair; the migration refuses to discard the financial or approval history.

### MM pricing acceptance — 2026-09-16

The first accepted price policy was limited to ManualBinary. On 2026-10-07 the operator approved individual MM configuration for every existing market template using the same independently supplied price policy. An independent, explicitly sourced probability vector for all exact market outcomes (2–10) and observation/expiry timestamps are part of the existing two-admin capital approval. Each probability is 100..9900 bps and the vector sums to 10000 bps; validity is at most 15 minutes and ends no later than the betting cutoff. Participant orders, historical fills, initial probabilities and reference tickers cannot automatically move MM fair value. Missing, future or expired evidence fails closed. For automated occurrences both administrators check the evidence against the published instrument, strike/threshold, time window, match/release and pinned reference dataset where applicable. Operators must stop quoting when the result becomes known; expiry is a maximum validity bound, not proof of economic accuracy. No automatic family-wide funding, activation, repricing or future-market inheritance is approved.

Matching independently validates both quote age and persisted Worker heartbeat under the trading locks, with an exclusive TTL boundary of max(15 seconds, three refresh intervals). New evidence requires a new independent approval; Worker cannot renew it. Start/stop/kill changes retain actor/reason/before/after in the same transaction. The operator separately approved the server runtime and a 1,000,000 VUSD global loss envelope on 2026-10-07. Per-market Treasury funding and quote activation still require the existing approval flow. A-book and external hedging remain outside the scope.
