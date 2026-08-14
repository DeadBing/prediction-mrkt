# ADR 0002: Modular monolith and local Docker demo

Status: accepted

## Decision

- One ASP.NET Core 10 API and one .NET Worker share Domain, Application and Infrastructure libraries.
- PostgreSQL is authoritative for catalog, accounting and matching state. EF Core code-first migrations are the schema source of truth.
- The public site and admin console are separate Next.js applications that share the same API contract.
- HTTP performs commands and snapshots; SignalR delivers sequenced deltas after commit through a transactional outbox.
- Manual admin halt, staged close, resolution preview and confirmation are `IAdminMarketWorkflowService` commands. HTTP maps `AdminWorkflowResult`; it does not own the market lock or the journal/outbox write. Catalog CRUD and admin reads may stay on the HTTP adapter.
- Docker Compose runs PostgreSQL, MinIO, Mailpit, migrations, API, worker, both frontends and an nginx gateway.
- This release targets a local single-node demo. TLS, backups, high availability and real-money compliance are not implied.

