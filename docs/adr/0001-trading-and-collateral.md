# ADR 0001: Fully collateralized N-outcome CLOB

Status: accepted

## Context

The reference SQL models fixed-price purchases where the platform is the counterparty. The product requires a real order book, partial fills, resale and markets with two to ten mutually exclusive outcomes.

## Decision

- A market owns 2–10 outcomes. Each outcome has an independent bid/ask ladder inside the market.
- A winning token redeems for 100 credits. A complete set contains one token of every outcome and is backed by exactly 100 credits in market collateral.
- Only the system liquidity account can split collateral into complete sets or merge sets during the MVP.
- Users may buy outcome tokens and sell only tokens they own. Margin, leverage and naked shorting are prohibited.
- BUY orders reserve cash; SELL orders reserve position quantity. Limit GTC and guarded IOC are the only time-in-force combinations.
- Matching uses price-time priority and executes at the resting order's price. PostgreSQL serializes commands by market.
- Executable quotes need not sum to 100 because of spreads. A separate indicative probability vector is normalized to exactly 100%.
- Void pays every outcome an equal fraction of the 100-credit payout, using an integer payout vector with deterministic remainder distribution.
- Trading fees are zero in v1.

## Consequences

The trading schema from the reference SQL is replaced by wallets, balanced journals, collateral, complete-set operations, positions, reservations, orders and fills. Basket matching, public split/merge and negative-risk conversion remain outside the MVP.

