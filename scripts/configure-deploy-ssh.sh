#!/usr/bin/env bash
set -eu
umask 077
install -m 700 -d ~/.ssh
printf '%s\n' "$VPS_SSH_KEY" > ~/.ssh/id_ed25519
chmod 600 ~/.ssh/id_ed25519
printf '%s\n' "$VPS_KNOWN_HOSTS" > ~/.ssh/known_hosts
chmod 600 ~/.ssh/known_hosts
host=$VPS_SSH_HOST
if [ -z "$host" ]; then
  host=$(awk '!/^($|#|@)/ {split($1, names, ","); print names[1]}' ~/.ssh/known_hosts | sort -u)
fi
[[ $host =~ ^[[:alnum:]][[:alnum:].:-]*$ && $VPS_SSH_PORT =~ ^[0-9]+$ ]] || {
  echo 'Configure VPS_SSH_HOST and VPS_SSH_PORT for the pinned host.' >&2
  exit 2
}
printf 'Host premarex-production\n  HostName %s\n  Port %s\n  User deploy\n  StrictHostKeyChecking yes\n' "$host" "$VPS_SSH_PORT" > ~/.ssh/config
chmod 600 ~/.ssh/config
