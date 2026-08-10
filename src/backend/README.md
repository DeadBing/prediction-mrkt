# Backend runtime notes

## Hourly BTC/ETH automation

The Worker maintains four upcoming UTC observation windows for `BTC-USD` and `ETH-USD`. Each market trades during the preceding hour, closes at the observation start, and resolves from the exact following one-hour candle. Provisioning is idempotent through `HourlyMarketJob.AutomationKey`; every market starts with 50 complete sets held by the system market maker and fully backed by its collateral wallet.

`PriceProvider:Mode` defaults to `Mock` for deterministic local Docker runs. Set `PriceProvider__Mode=Coinbase` to use the public Coinbase Exchange candle endpoint configured by `PriceProvider__CoinbaseBaseUrl`. The provider accepts only a candle whose start timestamp exactly matches the requested UTC window. Missing, incomplete, malformed, timeout, and HTTP failure results remain retryable. After `HourlyAutomation:UnavailableVoidAfterMinutes` (60 by default), the market receives an equal-payout void resolution. A seeded, active admin user is required as the resolution actor; without one, the job remains retryable.

Useful environment overrides use standard .NET configuration names:

- `HourlyAutomation__Enabled`
- `HourlyAutomation__CycleSeconds` (default `120`)
- `HourlyAutomation__ForwardWindows` (default `4`)
- `HourlyAutomation__CompleteSets` (default `50`)
- `HourlyAutomation__CandleGraceMinutes` (default `3`)
- `HourlyAutomation__RetryMinutes` (default `2`)
- `HourlyAutomation__UnavailableVoidAfterMinutes` (default `60`)
- `PriceProvider__Mode`, `PriceProvider__CoinbaseBaseUrl`, `PriceProvider__TimeoutSeconds`

Persisted `HourlyMarketJob` rows expose attempts, status, next retry, and the last error for the admin jobs view. Successful source observations are stored once as immutable `ReferenceCandle` rows together with resolution evidence.
