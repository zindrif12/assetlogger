#!/bin/sh
# POSIX twin of scripts/reset-dev-db.ps1, for CI and Linux/macOS: drop and recreate a database, apply every migration with
# db/migrate.sh, load db/seed_dev.sql and set the demo credentials with the API's own hasher (the API must be built first).
#   admin@serendib.example / Admin123!   ruwan@serendib.example and chaminda@serendib.example / PIN 2468
# DESTROYS ALL DATA in the database. Connection from PGHOST PGPORT PGUSER PGPASSWORD (a superuser).
#   PGHOST=localhost PGUSER=postgres PGPASSWORD=postgres sh scripts/reset-db.sh assetlogger_qa
# DOTNET_CONFIGURATION (default Debug) picks which API build the hasher runs from.
set -eu
db="${1:-${ASSETLOGGER_DB:-assetlogger}}"
case "$db" in
  ''|*[!a-z0-9_]*|[0-9]*) echo "invalid database name '$db'" >&2; exit 2 ;;
esac
root=$(cd "$(dirname "$0")/.." && pwd)
export PGCLIENTENCODING=UTF8

echo "==> recreate database $db"
psql -d postgres -v ON_ERROR_STOP=1 -q -c "DROP DATABASE IF EXISTS $db WITH (FORCE);" -c "CREATE DATABASE $db;"

echo "==> migrations"
PGDATABASE="$db" sh "$root/db/migrate.sh"

echo "==> seed"
psql -d "$db" -v ON_ERROR_STOP=1 -q -f "$root/db/seed_dev.sql"

echo "==> demo credentials (API hasher)"
hash() {
  h=$(dotnet run --no-build --no-launch-profile -c "${DOTNET_CONFIGURATION:-Debug}" --project "$root/src/AssetLogger.Api" -- hash "$1" | tail -n 1)
  case "$h" in PBKDF2\$*) printf '%s' "$h" ;; *) echo "hash command failed: $h" >&2; exit 1 ;; esac
}
admin_hash=$(hash 'Admin123!')
pin_hash=$(hash '2468')
psql -d "$db" -v ON_ERROR_STOP=1 -q \
  -c "UPDATE app_user SET password_hash = '$admin_hash' WHERE email = 'admin@serendib.example';" \
  -c "UPDATE app_user SET pin_hash = '$pin_hash' WHERE email IN ('ruwan@serendib.example', 'chaminda@serendib.example');"
echo "==> $db ready"
