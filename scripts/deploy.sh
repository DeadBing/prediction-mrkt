#!/usr/bin/env bash
set -eu
deployment_sha=$1
[[ $deployment_sha =~ ^([0-9a-f]{40}|[0-9a-f]{64})$ ]] || exit 2
deploy_root=${PREMAREX_DEPLOY_ROOT:-/opt/prediction-market}
temporary_backup=
dc() { docker compose --env-file "$deploy_root/.env" "$@"; }

find_runtime() {
  runtime_ids=$(docker ps --quiet \
    --filter label=com.docker.compose.project=prediction-market \
    --filter label=com.docker.compose.service=worker) || return $?
  api_ids=$(docker ps --quiet \
    --filter label=com.docker.compose.project=prediction-market \
    --filter label=com.docker.compose.service=api) || return $?
}
stop_runtime() {
  for ids in "$runtime_ids" "$api_ids"; do
    if [ -n "$ids" ]; then docker stop --time 30 $ids || return $?; fi
  done
}
services_may_have_changed=false
gateway_refreshed=false
runtime_must_be_stopped=false
restore_old_runtime=false
cleanup_failed_deploy() {
  status=$?
  trap - EXIT
  if [ -n "$temporary_backup" ]; then rm -f -- "$temporary_backup"; fi
  if [ "$runtime_must_be_stopped" = true ]; then
    if ! find_runtime || ! stop_runtime; then
      echo "Could not stop API/Worker while failing the deploy." >&2
    fi
  fi
  if [ "$restore_old_runtime" = true ]; then
    for id in $api_ids $runtime_ids; do
      docker start "$id" >/dev/null || echo "Could not restart previously running container $id." >&2
    done
  fi
  if [ "$services_may_have_changed" = true ] && [ "$gateway_refreshed" != true ]; then
    if ! dc restart gateway; then
      echo "Could not refresh the gateway after a partial service replacement." >&2
    fi
  fi
  exit "$status"
}
trap cleanup_failed_deploy EXIT
dc config --quiet
COMPOSE_PARALLEL_LIMIT=1 dc build
dc run --rm --no-deps gateway-config-check
dc run --rm --no-deps migrator --validate-seed-config
dc up -d --wait postgres
schema_log=$(dc run --rm --no-deps migrator --schema-status)
schema=$(printf '%s\n' "$schema_log" | sed -n 's/^PREMAREX_SCHEMA=//p')
case "$schema" in current|pending) ;; *) echo 'Could not determine database migration status.' >&2; exit 1 ;; esac
backup_dir="$deploy_root/artifacts/deploy-backups"
if [ "$schema" = pending ]; then
  candidate_db=$(printf '%s\n' "$schema_log" | sed -n 's/^PREMAREX_DATABASE=//p')
  backup_db=$(dc exec -T postgres sh -ec 'exec psql -XAt -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "$1"' sh \
    "SELECT system_identifier::text || '/' || oid::text || '/' || (extract(epoch from pg_postmaster_start_time()) * 1000000)::bigint::text FROM pg_control_system(), pg_database WHERE datname = current_database()")
  if ! [[ $candidate_db =~ ^[0-9]+/[0-9]+/[0-9]+$ ]] || [ "$candidate_db" != "$backup_db" ]; then
    echo 'Migration and backup database identities differ or could not be verified.' >&2
    exit 1
  fi
  # Old binaries cannot read TradingFeeRevenue or respect fee-inclusive holds. Engage the existing
  # safety gate only for this schema cutover, preserving any pre-existing operator/reconciliation stop.
  # Recovery is deliberately manual through the reconciliation-checked admin API after release smoke.
  has_safety=$(dc exec -T postgres sh -ec 'exec psql -XAt -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "$1"' sh "SELECT to_regclass('platform_safety_state') IS NOT NULL")
  case "$has_safety" in t|f) ;; *) echo 'Could not determine the platform safety schema.' >&2; exit 1 ;; esac
  if [ "$has_safety" = t ]; then
    dc exec -T postgres sh -ec \
      'exec psql -X -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -v release_sha="$1"' \
      sh "$deployment_sha" <<'SQL'
BEGIN;
SELECT pg_advisory_xact_lock(hashtextextended('prediction-market:platform-safety:v1', 0));
DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM platform_safety_state WHERE "Id" = '3f33f3e2-7ac8-48cb-a31b-4642b43307d9' FOR UPDATE) THEN
    RAISE EXCEPTION 'Platform safety singleton missing; abort deployment';
  END IF;
END $$;
WITH stopped AS (
  UPDATE platform_safety_state SET "IsStopped" = true,
    "StopReason" = 'TradingFees coordinated deployment maintenance', "TriggerMarketId" = NULL,
    "StoppedAt" = now(), "RecoveredByUserId" = NULL, "RecoveryReason" = NULL,
    "RecoveredAt" = NULL, "UpdatedAt" = now()
  WHERE "Id" = '3f33f3e2-7ac8-48cb-a31b-4642b43307d9' AND NOT "IsStopped"
    AND NOT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261009135225_TradingFees')
  RETURNING *
)
INSERT INTO outbox_messages ("Id", "Type", "PayloadJson", "Audience", "OccurredAt", "Attempts")
  SELECT gen_random_uuid(), 'system.platform-safe-stop',
    jsonb_build_object('reason', "StopReason", 'action', 'deployment-maintenance',
      'releaseSha', :'release_sha', 'timestamp', "StoppedAt"), 'System', "StoppedAt", 0
  FROM stopped;
COMMIT;
SQL
  fi
  find_runtime
  restore_old_runtime=true
  stop_runtime
  umask 077
  mkdir -p "$backup_dir"
  chmod 700 "$backup_dir"
  backup_path="$backup_dir/$deployment_sha-$(date -u +%Y%m%dT%H%M%SZ).pg_dump"
  temporary_backup=$(mktemp "$backup_dir/.incomplete-XXXXXXXX")
  dc exec -T postgres sh -ec 'exec pg_dump --format=custom -U "$POSTGRES_USER" -d "$POSTGRES_DB"' > "$temporary_backup"
  dc exec -T postgres pg_restore --exit-on-error --file=/dev/null < "$temporary_backup"
  mv "$temporary_backup" "$backup_path"
  temporary_backup=
  restore_old_runtime=false
  runtime_must_be_stopped=true
fi
services_may_have_changed=true
COMPOSE_PARALLEL_LIMIT=1 dc up \
  -d --no-build --remove-orphans \
  --wait --wait-timeout 240
runtime_must_be_stopped=false
# Compose may recreate named upstream containers while the long-lived nginx process still holds their
# previous addresses. Refresh routing and prove the public surfaces before any provider diagnostics.
dc restart gateway
gateway_refreshed=true
gateway_binding=$(dc port gateway 8080)
gateway_port=${gateway_binding##*:}
case "$gateway_port" in ''|*[!0-9]*) exit 1 ;; esac
gateway_url="http://127.0.0.1:$gateway_port"
for path in / /admin; do
  curl --fail --silent --show-error \
    --retry 20 --retry-delay 1 --retry-all-errors \
    "$gateway_url$path" >/dev/null
done
curl --fail --silent --show-error --retry 20 --retry-all-errors "$gateway_url/health/ready" |
  python3 -c 'import json, sys; sys.exit(json.load(sys.stdin).get("status") != "ready")'
services_may_have_changed=false
if [ -d "$backup_dir" ]; then
  python3 scripts/retain-deploy-backups.py "$backup_dir" docker compose --env-file "$deploy_root/.env" exec -T postgres pg_restore --exit-on-error --file=/dev/null
fi
worker_id=$(dc ps --all --quiet worker)
worker_started_at=$(docker inspect --format "{{.State.StartedAt}}" "$worker_id")
if docker inspect --format "{{json .Config.Env}}" "$worker_id" \
    | grep -Eq "\"ForexAutomation__Enabled=([Tt][Rr][Uu][Ee])\""; then
  subscription_ready=false
  for attempt in $(seq 1 45); do
    if dc logs --no-color --since "$worker_started_at" worker 2>&1 \
        | grep -Fq "Twelve Data subscription result: 2 active, 0 REST fallback"; then
      subscription_ready=true
      break
    fi
    sleep 2
  done
  if [ "$subscription_ready" != true ]; then
    # A provider that cannot stream a symbol degrades it to REST; the platform keeps running with
    # stale or missing reference data, and the admin dashboard raises the alert. That is a data
    # condition to act on, not a reason to hold back a release.
    echo "::warning::Worker did not acknowledge both production Twelve Data symbols within 90 seconds; reference quotes are degraded and the admin dashboard reports it."
    echo "Twelve Data lines the Worker logged since it started:"
    twelve_data_lines=$(dc logs --no-color --since "$worker_started_at" worker 2>&1 \
      | grep -E "Twelve Data|WebSocket|TwelveData" \
      | tail -40 \
      | sed -E "s/(apikey=)[^&[:space:]]+/\\1[REDACTED]/g")
    if [ -n "$twelve_data_lines" ]; then
      printf "%s\n" "$twelve_data_lines"
    else
      echo "(the Worker logged nothing about Twelve Data)"
    fi
  fi
fi
dc ps
trap - EXIT
