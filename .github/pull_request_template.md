## Summary

- What behavior changes?
- Which source-of-truth document or requirement defines it?
- What remains intentionally unchanged?

## Risk and rollout

- [ ] I checked time boundaries, retry, restart, duplicate execution, slow I/O, and partial-failure behavior, or marked them not applicable below.
- [ ] I checked concurrency, idempotency, safe-stop, and transaction/lock ordering, or marked them not applicable below.
- [ ] I checked an upgrade with realistic existing rows and rolling old/new binaries, or this change has no schema/persisted-contract impact.
- [ ] No published economic/audit history is deleted or reinterpreted.

Risk notes / not-applicable rationale:

## Contracts and consumers

- [ ] Domain, application, infrastructure, API/worker, web, admin, mocks, docs, and tests were reviewed for impact.
- [ ] API field/status/nullability/casing/timestamp/amount/error changes are reflected in contract tests, `docs/api-contract.md`, TypeScript types/mappers, localization, and mocks.
- [ ] RU and EN user-visible copy are both present; admin exact translation keys include matching punctuation/placeholders.
- [ ] Mock IDs, references, counts, statuses, volumes, atoms/VUSD, and time windows remain internally consistent with live behavior.
- [ ] Time-driven UI uses a tested time-aware helper and has consistent SSR/initial hydration behavior.
- [ ] Every new web `*.test.ts` is registered in `apps/web/package.json#scripts.test`; an admin test includes a test script and CI wiring.

## Hourly markets, resolution, and settlement

- [ ] Hourly changes preserve `docs/hourly-market-contract.md`, including current-only provisioning, frozen strike, 70% cutoff, equality -> `NOT_UP`, retryable provider failures, and resolution boundaries.
- [ ] Tests cover immediately before, exactly at, and immediately after every changed time boundary.
- [ ] Admin, automation, direct settlement, and batch settlement enforce the same eligibility rule.
- [ ] Provider/network evidence is fetched before DB locks and identity is revalidated before mutation.

## Financial and database safety

- [ ] Economic mutations are atomic, fully collateralized, journal-balanced, idempotent, and emit outbox events only in the committing transaction.
- [ ] Applicable paths use `PlatformSafetyGate`, market/job locks, and deterministic row ordering; cancellation/expiration still works during safe-stop.
- [ ] A new append-only EF migration and model snapshot are included when the schema changed.
- [ ] Fresh apply, upgrade from the previous migration, and safe rollback/fail-closed behavior were checked.
- [ ] PostgreSQL-backed tests actually ran with `ConnectionStrings__Postgres`; they were not silently skipped.

## Verification

- [ ] Focused regression tests
- [ ] `dotnet build src/backend/PredictionMarket.slnx --no-restore --configuration Release`
- [ ] `dotnet test src/backend/PredictionMarket.slnx --no-build --configuration Release` with real PostgreSQL when applicable
- [ ] `npm run lint`
- [ ] `npm run typecheck`
- [ ] `npm test --workspace @prediction-market/web`
- [ ] `npm run build:frontends`
- [ ] `docker compose --env-file .env.example config --quiet`
- [ ] `git diff --check`

Skipped checks and reason:
