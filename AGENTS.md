# Premarex repository instructions

These instructions apply to the entire repository. Keep this file concise and enforceable; put detailed behavior in the linked contracts instead of duplicating it here.

## Before changing code

1. Inspect `git status`, the relevant implementation, its callers, migrations, tests, and public consumers. Preserve unrelated worktree changes.
2. Read the source of truth for the area being changed:
   - economics and collateral: `docs/adr/0001-trading-and-collateral.md`;
   - trading fees, fee reserves and revenue: `docs/trading-fees-contract.md`;
   - application and persistence shape: `docs/adr/0002-application-shape.md`;
   - HTTP, lifecycle, resolution, settlement, and realtime: `docs/api-contract.md`;
   - automated hourly and Forex/CFD markets: `docs/hourly-market-contract.md`, `docs/forex-cfd-market-contract.md`, and `src/backend/README.md`;
   - automated economic-calendar markets: `docs/economic-calendar-contract.md`;
   - automated natural markets (earthquakes and daily temperature): `docs/natural-market-contract.md`;
   - automated football match-winner markets: `docs/football-odds-market-contract.md`;
   - white-label tenants and colour schemes: `docs/white-label-contract.md`;
   - white-label tenancy of clients, administrators, permissions and market visibility: `docs/adr/0004-white-label-tenancy.md`;
   - release limitations: `docs/premarex-v2.1-audit.md`.
3. Trace behavior end to end: domain, application contracts, infrastructure, API/worker, public web, admin, mocks, documentation, and tests. Do not fix only the first visible layer.
4. Before implementation, consider boundary time, retry, restart, slow I/O, duplicate delivery, concurrent commands, safe-stop, existing production rows, migration upgrade, rollback, and rolling deployment.
5. A behavior or contract change must update its regression tests and affected documentation in the same change.

## Engineering invariants

### Money and market economics

- Use integer atoms for accounting. Preserve `10_000 atoms = 1 VUSD`, fully backed complete sets, balanced journals, non-negative wallets/reservations, and owned-only SELL inventory.
- Orders, fills, positions, collateral, wallets, journals, and transactional outbox rows belonging to one economic operation must commit atomically. Never publish an event before its state commits.
- Retried commands, grants, settlement, and compensation must remain idempotent. Do not weaken stable idempotency keys or rewrite immutable fills, journals, reference evidence, or audit history.
- The launch product is participant-to-participant. Do not enable System MM, add platform directional risk, or describe Premarex as the counterparty without a separately approved risk design, ADR, and tests.
- Platform safe-stop must block new exposure, provisioning, settlement/payout, compensation, and system-inventory unwind. Explicit cancellation and expiration paths must remain available to release risk.

### Time, lifecycle, resolution, and settlement

- Lifecycle status alone does not determine order acceptance. Use the domain trading predicate and account for `OpensAt`, `TradingClosesAt`, `ClosesAt`, and `TradingEndedAt`.
- Closing a tradeable market is a staged operation: `Open|Suspended -> Closing`, expire active remainders through `IOrderCommandService`, recheck under lock that none remain, then transition to `Closed`. Automation expiration is `Expired`; user cancellation is `Cancelled`.
- For hourly markets, preserve the contract in `docs/hourly-market-contract.md`: current window only, immutable period-start strike, 70% betting cutoff, observation through `ClosesAt`, and `Close > Strike -> UP`; equality belongs to `NOT_UP`.
- An hourly market must not be manually closed, previewed, confirmed, automatically resolved, or settled before the applicable observation/resolution boundary. `TradingClosesAt` is not a resolution boundary.
- Provider timeout, missing data, malformed data, identity mismatch, or disagreement is retryable and must not silently select a winner or become an automatic void.
- Manual resolutions and corrections require a different confirming admin. Settlement requires the active confirmed payout vector, elapsed challenge window, no blocking dispute/incident, and an in-transaction eligibility recheck.
- Settlement is terminally idempotent. A post-settlement correction may pay only positive Treasury-funded compensation; never claw back credited funds or make a partial payment.

### Transactions, locks, and external I/O

- Never implement economic state as an unlocked read/check/write sequence. Re-read and validate lifecycle, active orders, balances, reservations, supply, and collateral under the transaction locks immediately before mutation.
- Reuse `PlatformSafetyGate` and the established market locking protocol. For new exposure, provisioning, payout/compensation, settlement, or system-inventory unwind, the usual order is: transaction -> shared safety gate -> operation-owned job row when applicable -> market advisory/row lock -> collateral/positions/users/wallets in deterministic order -> revalidation -> mutation/outbox -> commit.
- Preserve deterministic lock ordering. Do not create a parallel advisory-lock namespace or take the same resources in the reverse order without a documented deadlock analysis and PostgreSQL race tests.
- Do provider and network I/O before taking database locks. After I/O, enter the shortest practical transaction and revalidate time and state before saving and committing.
- EF InMemory tests do not validate PostgreSQL unique indexes, isolation, row locks, advisory locks, or migration SQL. Any change in these areas requires a real PostgreSQL test path.

### Migrations and rolling deploys

- EF Core migrations are append-only schema history. Do not edit or delete an applied migration; add a migration and update `PredictionMarketDbContextModelSnapshot.cs`.
- Validate both a fresh database and upgrade from the previous schema with realistic existing rows. Preserve economic/audit history. If rollback cannot restore an invariant safely, make `Down` fail closed with a clear diagnostic.
- Assume old API and worker binaries can overlap the new migrator and binaries. Keep schema reads/writes and advisory-lock behavior backward-compatible during the rollout window.
- Version automation keys, slugs, or lock identities when their semantics change. Adopt valid prior rows explicitly and reconcile legacy shapes conservatively; never resolve uniqueness by deleting published economic history.
- `PostgresTradingRaceTests` intentionally return without exercising PostgreSQL scenarios when `ConnectionStrings__Postgres` is absent. Do not report lock, race, or migration coverage as passed unless a real PostgreSQL connection was supplied.

### API, web, admin, and mocks

- An event is one question occurrence and owns one or more markets. Automation must create one event per occurrence and declare `PredictionEvent.Grouping`; a container event that buckets unrelated markets is a defect. Grouped presentation requires `Grouping != None` and more than one visible market.
- An endpoint field, status, nullability, casing, timestamp, amount unit, or error-code change is a contract change. Update the backend DTO/response, contract tests, `docs/api-contract.md`, TypeScript `Backend*`/public types and mapper, error localization, and both relevant mock paths together.
- HTTP JSON is camelCase, timestamps are UTC ISO-8601, and enum values are strings. Integer atoms are the canonical economic values. Any derived `...Vusd` field must coexist with or derive exactly from atoms at `10_000 atoms = 1 VUSD`; it is never an independent balance. Convert atoms/VUSD at adapter or formatting boundaries, not ad hoc in components.
- Live adapters and mock adapters must produce the same frontend model. Keep fixture IDs, references, counts, statuses, volumes, atoms/VUSD, and time windows internally consistent.
- Do not manually edit generated artifacts: `.next/`, `node_modules/`, `*.tsbuildinfo`, or `next-env.d.ts`.
- Preserve server/client boundaries: server-only cookies and reads stay in server adapters; browser mutations use the browser/admin client adapters with credentials, CSRF where required, and `no-store` semantics.
- All user-visible copy is bilingual. Web uses `pick(...)`/`t(ru, en)`; admin dynamic strings require the exact Russian key, including punctuation and placeholders, in `apps/admin/src/i18n/core.ts`.
- Time-driven UI must not infer tradeability from lifecycle status alone. Use a shared pure helper with before/at/after tests, keep SSR and the first client render consistent, clean up timers/subscriptions, and do not synchronously call a state setter from an effect.
- Web tests are an explicit chain in `apps/web/package.json`; adding a `*.test.ts` file does not make it run automatically. Admin unit tests also run through its workspace test script in CI. Add each new suite to its runner.

## Code review rules

Treat the following as defects unless the change proves a safe exception:

- order acceptance based only on `MarketStatus.Open`;
- hourly creation after the creation deadline or from an unanchored live ticker;
- resolution, admin close, or settlement before `ExpectedResolutionAt`;
- provider failure converted to a winner or void;
- money/collateral/supply mutation without atomic journal and lock protection;
- a migration tested only on an empty database;
- a rolling-deploy identity change without compatibility/adoption logic;
- an automated market published with a derived threshold or probability whose source is not recorded and stated in its rules;
- resolving an automated market against a reference dataset version other than the one it was published with;
- an earthquake month published when the history median rounds below 1, or a weather observation window inferred from the betting boundary instead of the reported local day;
- frontend status, mock, or localization behavior diverging from the live API contract.

Review for correctness and regressions first. Leave formatting and style enforcement to the repository tools unless formatting itself changes behavior.

## Required verification

Start with focused tests, then run every applicable full gate from `.github/workflows/ci.yml` before handoff:

```sh
dotnet restore src/backend/PredictionMarket.slnx
dotnet build src/backend/PredictionMarket.slnx --no-restore --configuration Release
ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=prediction_market_tests;Username=postgres;Password=postgres' \
  dotnet test src/backend/PredictionMarket.slnx --no-build --configuration Release

npm ci
npm run lint
npm run typecheck
npm test --workspace @prediction-market/web
npm test --workspace @prediction-market/admin
npm run build:frontends
npm run test:e2e --workspace @prediction-market/web
npm run test:e2e --workspace @prediction-market/admin

docker compose --env-file .env.example config --quiet
docker compose --profile checks --env-file .env.example config --quiet
bash -n scripts/deploy.sh
python3 -B -m unittest discover -s tests/deploy
git diff --check
```

Use a disposable test database, not a shared or production database. If an applicable gate cannot run, state exactly which gate was skipped and why; do not replace it with an unrelated green check.
