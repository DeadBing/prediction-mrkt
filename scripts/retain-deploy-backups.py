"""Keep 30 days of deploy archives and at least the three latest readable dumps."""
import fcntl
import os
import re
import subprocess
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

NAME = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})-(\d{8}T\d{6}Z)\.pg_dump")


def retain(directory, verifier, now):
    archives = []
    for file in directory.glob("*.pg_dump"):
        match = NAME.fullmatch(file.name)
        if match and not file.is_symlink() and file.is_file():
            try:
                made = datetime.strptime(match[1], "%Y%m%dT%H%M%SZ").replace(tzinfo=timezone.utc)
            except ValueError:
                continue
            archives.append((made, file))
    archives.sort(reverse=True)
    cutoff = now - timedelta(days=30)
    if len(archives) <= 3 or archives[-1][0] > cutoff:
        return
    verified = 0
    for made, file in archives:
        if verified < 3:
            with file.open("rb") as content:
                result = subprocess.run(verifier, stdin=content, stdout=subprocess.DEVNULL, check=False)
            if result.returncode == 0:
                verified += 1
            else:
                print(f"Unreadable deploy archive retained: {file.name}", file=sys.stderr)
            continue
        if made <= cutoff:
            file.unlink()
            print(f"Expired deploy archive removed: {file.name}")
    if verified < 3:
        raise SystemExit("Fewer than three readable archives. All deploy backups were retained.")


if __name__ == "__main__":
    if len(sys.argv) < 3:
        raise SystemExit("Usage: retain-deploy-backups.py DIRECTORY VERIFICATION_COMMAND [ARG ...]")
    directory = Path(sys.argv[1])
    descriptor = os.open(directory, os.O_RDONLY | os.O_DIRECTORY)
    try:
        fcntl.flock(descriptor, fcntl.LOCK_EX)
        retain(directory, sys.argv[2:], datetime.now(timezone.utc))
    finally:
        os.close(descriptor)
