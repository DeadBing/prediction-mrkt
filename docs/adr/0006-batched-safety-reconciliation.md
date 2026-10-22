# ADR 0006: Batch reads for platform reconciliation

Status: accepted by explicit owner approval, 2026-10-22: optimize financial reconciliation while preserving every check. The owner subsequently requested MM activation after the verified rollout; activation remains subject to the existing source, capital and risk gates.

## Observed blocker

Production contains about 7,000 published markets. `EfPlatformSafetyService.ReconcilePublishedMarketsAsync` holds the existing exclusive platform safety gate and a repeatable-read transaction while calling `IMarketSettlementService.ReconcileAsync` for each market. The implementation makes approximately six database reads per market. A live MM preview successfully fetched independent bookmaker data, but saving its nonfinancial evidence timed out after waiting for the shared platform safety gate. Funding, quote refresh and participant exposure use the same gate and must retain its protection.

## Decision

1. Keep the existing exclusive gate, safety state row lock, transaction isolation, published-market scope and stop/recovery behavior unchanged.
2. Add an internal infrastructure batch reader implemented by `EfMarketSettlementService`; keep the application port and HTTP contracts unchanged. `EfPlatformSafetyService` uses it when available and retains the existing per-market fallback for test doubles.
3. Load market statuses, collateral rows, referenced wallets, outcome IDs, grouped position supply/reservations and active-order market IDs in six bounded SQL queries for the whole selected set. Keep the same snapshot and use integer atoms/quantities. Group in memory by market/outcome ID; do not cache across transactions.
4. Reuse exactly the current validation conditions and diagnostics for both single-market and batch results: missing collateral; sets × 10,000; wallet available/reserved projection; every outcome's supply; settlement-blocking holds; active orders in disallowed statuses; and terminal collateral/supply. No accounting, fill, payout, settlement, resolution, risk-limit or safe-stop mutation rule changes.
5. Keep lock order and advisory-lock identities unchanged. Provider/network I/O is not introduced. The optimization reduces time inside the gate; it does not omit markets or remove protection from exposure.

## Verification required before release

- Real PostgreSQL equivalence cases for healthy and corrupted collateral/wallet/supply/hold/order/terminal states, including mixed statuses, missing collateral and missing IDs.
- A command-count regression over at least 32 markets proving bounded reads rather than queries proportional to catalog size.
- Existing concurrent safe-stop, recovery, matching, funding, settlement and compensation scenarios; shared exposure must still wait for the exclusive gate.
- Every applicable CI gate, followed by a production timing/readiness check while central MM remains OFF during binary replacement. MM activation follows only after valid source evidence, approved capital and all existing risk checks pass.

No accounting mutation, automatic funding, probability fallback or bypass of the safety gate is introduced by this optimization. Single-market reconciliation uses the same validator as the batch reader. Rolling binaries share the unchanged gate identity and schema; old binaries remain correct but slower.
