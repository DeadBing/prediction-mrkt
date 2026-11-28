# ADR 0002: Modular monolith and local Docker demo

Status: accepted

## Decision

- One ASP.NET Core 10 API and one .NET Worker share Domain, Application and Infrastructure libraries.
- PostgreSQL is authoritative for catalog, accounting and matching state. EF Core code-first migrations are the schema source of truth.
- The public site and admin console are separate Next.js applications that share the same API contract.
- HTTP performs commands and snapshots; SignalR delivers sequenced deltas after commit through a transactional outbox.
- Docker Compose runs PostgreSQL, MinIO, Mailpit, migrations, API, worker, both frontends and an nginx gateway.
- This release targets a local single-node demo. TLS, backups, high availability and real-money compliance are not implied.


## Deployment and media storage

The gateway accepts the client IP and TLS scheme only from the configured `TRUSTED_EDGE_CIDR`. The TLS terminator must replace both forwarding headers. The API trusts the gateway's fixed address on its private Compose network (`GATEWAY_INTERNAL_IP`, inside `GATEWAY_SUBNET`). Docker assigns API addresses from `GATEWAY_API_IP_RANGE`, which must lie inside the subnet and exclude the gateway's fixed address. Keep all three values consistent when customizing the network. Production cookies are Secure. Local HTTP development uses the settings in `.env.example`. The deployment smoke check discovers the published gateway port and checks the web, admin and database readiness before running worker diagnostics.

A single API instance uses the in-process SignalR transport. A scaled deployment supplies a shared Redis endpoint through `SIGNALR_REDIS_CONNECTION`, common Data Protection keys and sticky negotiation or WebSocket-only clients. PostgreSQL delivers reference ticks to each API instance. Reference subscriptions are local to each instance, while order and wallet notifications use the shared SignalR transport.

The API moves private verification files to immutable document keys after verifying the stored bytes. Historical files remain downloadable during this migration. KYC has no automatic deletion. An unreferenced white-label image becomes eligible for removal after 30 consecutive days.

Deployment builds the candidate under `.deploy-source`. The gateway image contains its configuration and runs an isolated `nginx -t` before the cutover. The migrator compares the database migration history with the release. A divergent history aborts the deploy. For pending migrations the script drains the worker and API, writes a private PostgreSQL custom archive, and reads the complete archive with `pg_restore` before publishing it. With an up-to-date schema the running services continue directly to the Compose update. Once Compose reports healthy services, a failing HTTP probe marks the deploy failed and leaves those services running.

The host stores pre-migration archives under `/opt/prediction-market/artifacts/deploy-backups` with directory mode 0700 and archive mode 0600. A daily GitHub Actions job at 02:17 UTC and each successful deploy check retention on the host under the same directory lock. An archive becomes eligible at 30 days only after three more recent readable archives are found. Unknown filenames, symlinks and recent damaged archives are preserved. Operators run Compose from `/opt/prediction-market/.deploy-source` with `--env-file ../.env`.

Compose builds the MinIO server and bucket initialization client from pinned official source commits. The server keeps the existing `/data` volume and S3 endpoint and provisions separate media and KYC buckets with anonymous access disabled. KYC archiving is opt-in. Recovery requires PostgreSQL metadata and backups of the private bucket and any media bucket still holding older KYC objects. Verify authenticated write/read, anonymous denial and recovery before enabling archiving. [Official MinIO source release](https://github.com/minio/minio/releases/tag/RELEASE.2025-10-15T17-29-55Z)

### Production cutover checks

The deployment and backup-retention workflows pin the public SSH host key exclusively under `premarex-release-v2.invalid` in the repository's `VPS_KNOWN_HOSTS`. Set the actual endpoint with `VPS_SSH_HOST` or a `# premarex-endpoint hostname` comment in the pinned bundle. Each key line has the form `premarex-release-v2.invalid ssh-ed25519 PUBLIC_KEY`. Verify that key through an existing trusted connection before updating the bundle. OpenSSH connects to the configured endpoint and verifies it using `HostKeyAlias`. Historical workflows that use the network address as the key name fail host verification on their GitHub-hosted runners. Production release history can be rolled back deliberately by reviewing a revert on the current `main`.

The deployment checks the current remote head of `main` before uploading the candidate and again before starting the VPS cutover. For a pending schema, the candidate migrator and the Compose backup connection must report the same PostgreSQL system identifier, database OID and postmaster start time. The migrator must be able to read `pg_control_system()`. A mismatch aborts before any safety-state or service changes. If creating or verifying the snapshot fails, the deploy script restarts the exact API and Worker containers that were running before the stop. Once migration starts, the fail-closed cutover applies. Operator safety stops are preserved.
