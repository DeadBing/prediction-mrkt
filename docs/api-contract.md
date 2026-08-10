# HTTP and realtime contract (MVP)

The running API is rooted at `/api`. JSON uses camelCase, timestamps are ISO-8601 UTC, enums are serialized as strings, identifiers are GUIDs, and economic values are integer atoms. `10_000` atoms is the payout of one winning token (`100` demo credits).

The product is play-money only. Cookie-authenticated mutations require the antiforgery token returned by `GET /api/auth/csrf` in the `X-CSRF-TOKEN` header.

## Public catalog and market data

- `GET /api/home`
- `GET /api/catalog/categories`
- `GET /api/catalog/events?categoryId={guid}`
- `GET /api/markets`
- `GET /api/markets/{marketId}` — canonical exact lookup
- `GET /api/markets/by-slug/{slug}` — legacy lookup; ambiguous slugs are rejected
- `GET /api/markets/{marketId}/book`
- `GET /api/markets/{marketId}/history?range=1h|1d|1w|1mo|all`
- `GET /api/leaderboard?period=week|month|all`
- `GET /api/profiles/{handle}`
- `GET /api/media/{objectName}`

Public market details contain authored rules, template and lifecycle status, open/close/resolution timestamps, source metadata, all outcomes, best bid/ask/last price, real volume/trader/liquidity aggregates, and bounded recent trades. Draft markets are never public. The web application uses the GUID route as its canonical trading URL.

Price history is derived only from this exchange's immutable fills, never generated or imported from another prediction market. The server chooses a bounded bucket size for the requested range and returns per-outcome OHLC, traded notional, trade count, a baseline (last pre-range trade or authored initial probability), `asOf`, and a truncation flag. Empty buckets carry the last known price with zero volume/trades so low-liquidity markets remain readable without fabricating executions.

## Authentication and account

- `GET /api/auth/csrf`
- `POST /api/auth/register`
- `POST /api/auth/login`
- `POST /api/auth/logout`
- `GET /api/auth/me`
- `GET /api/account/wallet`
- `GET /api/account/portfolio`
- `GET /api/account/orders?status={status}&take={1..200}`
- `GET /api/account/fills?take={1..200}`
- `GET /api/account/ledger?take={1..200}`
- `PUT /api/account/profile`
- `POST /api/account/avatar` (`multipart/form-data`, field `file`, JPEG/PNG/WebP, at most 5 MiB)

Public profiles never expose email, wallet balance, orders, fills, ledger entries, or open positions.

## Trading commands

`POST /api/orders` accepts:

```json
{
  "marketId": "00000000-0000-0000-0000-000000000000",
  "outcomeId": "00000000-0000-0000-0000-000000000000",
  "side": "Buy",
  "timeInForce": "GoodTillCancelled",
  "limitPriceAtoms": 5700,
  "quantity": 10,
  "clientOrderId": "00000000-0000-0000-0000-000000000000"
}
```

- Side is `Buy` or `Sell`.
- Time in force is `GoodTillCancelled` or `ImmediateOrCancel`.
- Price is constrained to `1..9999`; a winning token redeems for `10000` atoms.
- `(accountId, clientOrderId)` is idempotent.
- BUY reserves available credits; SELL reserves owned free position quantity. Naked shorting is rejected.
- Matching uses price-time priority and the resting order's price.

`DELETE /api/orders/{orderId}` cancels an owned open/partially-filled order and releases only its remaining hold.

## Admin API

All routes below require the `Admin` role. Mutations also require CSRF.

- CRUD commands: `POST|PUT /api/admin/categories`, `POST|PUT /api/admin/events`, `POST /api/admin/markets`
- Media: `POST /api/admin/events/{eventId}/image`
- Lifecycle: `POST /api/admin/markets/{marketId}/lifecycle/{schedule|open|suspend|resume|close}`
- Resolution: `POST /api/admin/markets/{marketId}/resolution-preview`, then `POST /api/admin/resolutions/{resolutionId}/confirm`
- Reconciliation: `GET /api/admin/markets/{marketId}/reconciliation`
- Market maker: eligible accounts, per-market config, state and kill switch under `/api/admin/market-maker` and `/api/admin/markets/{marketId}/market-maker`
- Read models: `/api/admin/dashboard`, `/events`, `/markets/{marketId}/monitor`, `/resolutions/pending`, `/users`, `/jobs`, `/audit`
- User access: `POST /api/admin/users/{userId}/block|unblock`

Admin-created markets are provisioned before they can be scheduled/opened: a complete-set inventory is fully backed by market collateral and the System MM uses the same order/matching path as users. Resolution is a two-step preview/confirm operation with authored rules, evidence and an explicit winning outcome ID (or an equal `100/N` void vector).

## Realtime

SignalR is exposed at `/hubs/market`.

- `JoinMarket(marketId)` / `LeaveMarket(marketId)` manage public market groups.
- `marketEvent` carries a sequenced public envelope.
- Authenticated connections are automatically placed in the private group derived from their cookie claim; there is no client-supplied user-group method.
- `privateEvent` carries user-specific order/portfolio notifications.

Delivery is at least once. Clients deduplicate by event `sequence`, use `bookVersion` for book freshness, and reload the HTTP snapshot after a gap or reconnect.

## Health and operational boundary

- `GET /health/live`
- `GET /health/ready`

The Compose profile is a local single-node demo bound to loopback. TLS termination, durable backups, HA, WORM audit storage and real-money compliance are explicitly outside this MVP.
