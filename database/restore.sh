#!/usr/bin/env bash
set -euo pipefail
: "${1:?Usage: restore.sh /private/location/fcm.dump.gpg}"
: "${PGDATABASE:?Set PGDATABASE to a new, empty PostgreSQL database}"
archive=$1
existing=$(psql --no-psqlrc --tuples-only --no-align --set=ON_ERROR_STOP=1 \
  --command="SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') AND schemaname NOT LIKE 'pg_toast%';")
[[ "$existing" == "0" ]] || { echo 'The target already has tables.' >&2; exit 1; }
gpg --decrypt "$archive" |
  pg_restore --dbname="$PGDATABASE" --no-owner --no-acl --exit-on-error --single-transaction
