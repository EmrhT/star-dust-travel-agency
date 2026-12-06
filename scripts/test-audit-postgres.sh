#!/bin/sh

# Tests the real audit filter against a disposable PostgreSQL 18 database.
# Uses generated migration SQL and role scripts, never the Compose database.
set -eu

script_directory=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repository_root=$(CDPATH= cd -- "$script_directory/.." && pwd)
cd "$repository_root"
audit_project=backend/src/StarDustTravelAgency.Api
audit_tests=backend/tests/StarDustTravelAgency.Api.Tests
audit_work_directory=$(mktemp -d /tmp/star-dust-audit-tests.XXXXXX)
audit_test_id=""

# Stops only this runner's container and removes its generated SQL files.
cleanup() {
  if [ -n "$audit_test_id" ]; then
    docker stop "$audit_test_id" >/dev/null 2>&1 || true
  fi
  rm -f "$audit_work_directory/before.sql" "$audit_work_directory/audit.sql"
  rmdir "$audit_work_directory"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

dotnet build "$audit_tests" --no-restore --disable-build-servers -m:1

# Script generation needs configuration but never opens this dummy connection.
export ConnectionStrings__Postgres='Host=127.0.0.1;Port=1;Database=audit_test'
dotnet ef migrations script 0 20261101195958_AddBookingFormDetails \
  --project "$audit_project" --startup-project "$audit_project" \
  --no-build --output "$audit_work_directory/before.sql"
dotnet ef migrations script 20261101195958_AddBookingFormDetails \
  20261203204007_AddApplicationAudit \
  --project "$audit_project" --startup-project "$audit_project" \
  --no-build --output "$audit_work_directory/audit.sql"

# Test-only passwords protect a random loopback port; no real secrets are used.
audit_test_id=$(docker run --detach --rm \
  --tmpfs /var/lib/postgresql \
  --publish 127.0.0.1::5432 \
  -e POSTGRES_DB=audit_test \
  -e POSTGRES_PASSWORD=isolated-admin-test-password postgres:18-alpine)
audit_wait_count=0
until docker exec "$audit_test_id" pg_isready -U postgres >/dev/null 2>&1; do
  audit_wait_count=$((audit_wait_count + 1))
  if [ "$audit_wait_count" -ge 30 ]; then
    printf 'Isolated PostgreSQL did not become ready\n' >&2
    exit 1
  fi
  sleep 1
done

docker exec -i "$audit_test_id" psql -X -U postgres -d audit_test \
  -v ON_ERROR_STOP=1 < "$audit_work_directory/before.sql" >/dev/null
docker exec -i "$audit_test_id" psql -X -U postgres -d audit_test \
  -v ON_ERROR_STOP=1 < scripts/provision-audit-roles.sql >/dev/null
docker exec -i "$audit_test_id" psql -X -U star_dust_migrator -d audit_test \
  -v ON_ERROR_STOP=1 < "$audit_work_directory/audit.sql" >/dev/null
docker exec "$audit_test_id" psql -X -U postgres -d audit_test \
  -v ON_ERROR_STOP=1 \
  -c "ALTER ROLE star_dust_runtime PASSWORD 'isolated-runtime-test-password'" \
  >/dev/null

audit_address=$(docker port "$audit_test_id" 5432/tcp)
audit_test_port=${audit_address##*:}
audit_connection="Host=127.0.0.1;Port=$audit_test_port;Database=audit_test;"
audit_admin="${audit_connection}Username=postgres;"
audit_admin="${audit_admin}Password=isolated-admin-test-password"
audit_runtime="${audit_connection}Username=star_dust_runtime;"
audit_runtime="${audit_runtime}Password=isolated-runtime-test-password"

AUDIT_TEST_ADMIN_CONNECTION="$audit_admin" \
AUDIT_TEST_RUNTIME_CONNECTION="$audit_runtime" \
  dotnet test "$audit_tests" --no-restore --no-build \
    --filter FullyQualifiedName~AuditIntegrationTests
