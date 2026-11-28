#!/usr/bin/env bash
set -eu
umask 077
install -m 700 -d ~/.ssh
printf '%s\n' "$VPS_SSH_KEY" > ~/.ssh/id_ed25519
chmod 600 ~/.ssh/id_ed25519
printf '%s\n' "$VPS_KNOWN_HOSTS" > ~/.ssh/known_hosts
chmod 600 ~/.ssh/known_hosts
host=$VPS_SSH_HOST
pin=premarex-release-v2.invalid
# Only the release client knows the alias. Historical workflows look up the
# address directly and cannot authenticate the server on a clean runner.
awk -v pin="$pin" '
  /^[[:space:]]*($|#)/ { next }
  $1 != pin || NF < 3 { invalid = 1 }
  $1 == pin { seen = 1 }
  END { exit (invalid || !seen) }
' ~/.ssh/known_hosts || { echo "Pin the release host key exclusively under $pin." >&2; exit 2; }
if [ -z "$host" ]; then
  host=$(awk '$1 == "#" && $2 == "premarex-endpoint" && NF == 3 {print $3}' ~/.ssh/known_hosts | sort -u)
fi
[[ $host =~ ^[[:alnum:]][[:alnum:].:-]*$ && $VPS_SSH_PORT =~ ^[0-9]+$ ]] || {
  echo 'Configure VPS_SSH_HOST and VPS_SSH_PORT for the pinned host.' >&2
  exit 2
}
printf 'Host premarex-production\n  HostName %s\n  Port %s\n  HostKeyAlias %s\n  User deploy\n  BatchMode yes\n  CheckHostIP no\n  StrictHostKeyChecking yes\n' "$host" "$VPS_SSH_PORT" "$pin" > ~/.ssh/config
chmod 600 ~/.ssh/config
