#!/bin/sh
# AssetLogger migration runner (POSIX sh). Same rules as scripts/reset-dev-db.ps1 and the migrate service in
# deploy/docker-compose.yml: every db/migrations/NNNN_*.sql whose version (the prefix before the first "_") is not yet in
# schema_migration is applied in filename order, each in ONE transaction together with the INSERT of its version, so a
# migration is either fully applied and recorded or not at all. A file with its own BEGIN/COMMIT/ROLLBACK is refused.
# Connection comes from the standard libpq variables: PGHOST PGPORT PGUSER PGPASSWORD PGDATABASE.
#   PGHOST=localhost PGUSER=postgres PGPASSWORD=postgres PGDATABASE=assetlogger_qa sh db/migrate.sh
set -eu
dir="${1:-$(dirname "$0")/migrations}"
# Two files with the same version would be recorded once and the second silently skipped forever: refuse that up front.
dups=$(for f in "$dir"/[0-9]*_*.sql; do [ -e "$f" ] && basename "$f" | cut -d_ -f1; done | sort | uniq -d)
if [ -n "$dups" ]; then
  echo "refusing to run: more than one migration with version $(echo $dups) in $dir; renumber the newer file" >&2
  exit 1
fi
psql -v ON_ERROR_STOP=1 -qAt -c "SET client_min_messages = warning; CREATE TABLE IF NOT EXISTS schema_migration(version varchar(20) PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());"
applied=0
for f in "$dir"/[0-9]*_*.sql; do
  [ -e "$f" ] || { echo "no migrations in $dir" >&2; exit 1; }
  name=$(basename "$f")
  version=${name%%_*}
  if [ "$(psql -v ON_ERROR_STOP=1 -qAt -c "SELECT 1 FROM schema_migration WHERE version = '$version'")" = "1" ]; then
    continue
  fi
  if grep -Eiq '^[[:space:]]*(BEGIN|COMMIT|ROLLBACK|START[[:space:]]+TRANSACTION)[[:space:]]*;' "$f"; then
    echo "refusing $name: it has its own transaction control; the runner provides the transaction" >&2
    exit 1
  fi
  echo "applying $name"
  psql -v ON_ERROR_STOP=1 -q --single-transaction -f "$f" -c "INSERT INTO schema_migration(version) VALUES ('$version');"
  applied=$((applied + 1))
done
echo "migrations up to date ($applied applied)"
