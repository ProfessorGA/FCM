#!/usr/bin/env bash
set -euo pipefail
umask 077
: "${1:?Usage: backup.sh /private/location/fcm.dump.gpg GPG_RECIPIENT}"
: "${2:?Provide the intended GPG recipient}"
output=$1
recipient=$2
partial="${output}.partial"
[[ ! -e "$output" && ! -e "$partial" ]] || { echo 'Output already exists.' >&2; exit 1; }
trap 'rm -f -- "$partial"' EXIT
pg_dump --format=custom --no-owner --no-acl |
  gpg --batch --yes --encrypt --recipient "$recipient" --output "$partial"
mv -- "$partial" "$output"
