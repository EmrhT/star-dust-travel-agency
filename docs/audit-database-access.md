# Audit database access setup

This is step 3 of `audit-logging-design.md`, for the existing migrated Star Dust
database. Run commands from the repository root. Nothing is provisioned
automatically at application startup. Steps 1 through 7 have been completed
locally, including the image rebuild and inspection of real browser audit rows
on December 6, 2026. Auditing is deployed and enabled. The commands remain below
for reproducible setup, not as pending work for the existing local stack.

## Roles and ownership

| Role | Login | Purpose |
| --- | --- | --- |
| `star_dust_runtime` | Yes | Business reads and required inserts |
| `star_dust_migrator` | Yes | Own tables; apply migrations and seed data |
| `star_dust_developer` | No | Business read permission group, no audit access |
| `star_dust_audit_reviewer` | No | Audit read permission group, no writes |

The bootstrap `POSTGRES_USER` remains the administrator for PostgreSQL and
existing local provisioning. Its password must not be the backend password.
Keycloak keeps its existing role and separate database.

Developer and reviewer roles are permission groups, not shared user accounts.
An administrator can later grant them to individual login accounts. Do not
grant developer accounts the runtime or migrator role. PostgreSQL RBAC cannot
restrict administrators who can read deployment secrets or change grants.

`provision-audit-roles.sql` transfers ownership of the seven existing business
tables and `__EFMigrationsHistory` to the migration role. Future migrations
therefore do not require a superuser. It creates an empty `audit` schema owned
by that role and prepares future grants for tables created by that role.

The runtime can SELECT the business tables and INSERT bookings and journeys,
matching current endpoints. It has no business UPDATE/DELETE or schema CREATE
rights. Later endpoints must explicitly add any newly required privileges.
There are no sequence grants because current keys are application-made UUIDs.

The script is transactional and repeatable with the expected roles. It rejects
existing role names with unexpected powerful attributes or parent memberships.
It verifies the application tables exist before changing anything, and does
not use REASSIGN OWNED across the server. Ownership changes need short locks;
the script fails after five seconds rather than waiting indefinitely.

## 1. Add the runtime secret locally

Edit the existing ignored `.env` file. Keep every existing value, and add:

```dotenv
APP_DB_PASSWORD=your-new-runtime-password
```

Use a distinct long password. For this local connection-string template, use
letters and digits to avoid connection-string and Compose interpolation
characters. The password must match the prompt in step 3. Do not paste it into
chat or commit it. Docker administrators can inspect container environment
variables; role isolation does not protect against host administrators.

Compose now requires this variable even for commands targeting PostgreSQL.
Do not restart the backend until roles and its password have been configured.
Existing running containers retain their previous environment until recreated.

## 2. Execute provisioning as the bootstrap administrator

The PostgreSQL container must already be running for `docker compose exec`.
Start only PostgreSQL and wait for readiness before executing provisioning:

```bash
docker compose up -d --wait postgres
```

This administrative operation uses psql because EF migrations must not create
their own privileged login. Application schema migrations and seed commands
continue to use the .NET CLI under the migration identity.

```bash
docker compose exec -T postgres sh -eu -c '
  exec psql -X -v ON_ERROR_STOP=1 \
    -U "$POSTGRES_USER" -d "$POSTGRES_DB"
' < scripts/provision-audit-roles.sql
```

The final line should be `COMMIT`. If a check or statement fails, stop and
inspect the error; the transaction is rolled back when the connection closes.
The script does not set or print passwords, grant memberships to people, or
apply the audit migration.

## 3. Set the two login passwords interactively

Open psql with the administrator account:

```bash
docker compose exec postgres sh -eu -c '
  exec psql -X -U "$POSTGRES_USER" -d "$POSTGRES_DB"
'
```

Inside psql:

```text
\password star_dust_runtime
\password star_dust_migrator
\q
```

For runtime, enter the password stored in `APP_DB_PASSWORD`. Give the migrator
a different password and keep it outside the backend container. The password
prompt avoids putting plaintext passwords in SQL files or shell history.
Rerunning provisioning preserves existing passwords.

## 4. Inspect effective permissions

```bash
docker compose exec -T postgres sh -eu -c '
  exec psql -X -v ON_ERROR_STOP=1 \
    -U "$POSTGRES_USER" -d "$POSTGRES_DB"
' < scripts/inspect-audit-roles.sql
```

Expected before applying the audit migration:

- Runtime and migrator can log in; permission groups cannot.
- All four roles have false for superuser and other administrative attributes.
- Only runtime, migrator, and reviewer have audit schema USAGE.
- Only migrator has audit schema CREATE.
- The parent-membership report is empty.
- `audit_table_migration_applied` is false; the table-privilege report is empty.

After applying the audit migration, rerun this inspection. Runtime needs INSERT
on `audit.star_dust_events`, reviewer only SELECT, developer neither, and the
migrator full owner rights. Default privileges apply only to objects created
by the specified role: the audit migration MUST run as `star_dust_migrator`.
Running it as the bootstrap account would miss those grants.

## 5. Verify runtime login and recreate the backend

Force a TCP connection so local trust authentication cannot hide a bad password:

```bash
docker compose exec postgres sh -eu -c '
  exec psql -X -h 127.0.0.1 -W \
    -U star_dust_runtime -d "$POSTGRES_DB" \
    -c "SELECT current_user, count(*) FROM public.journeys"
'
```

Enter the runtime password. The result must identify `star_dust_runtime`.
Then recreate only the backend to load its new credentials:

```bash
docker compose up -d --no-deps --force-recreate backend
```

That command intentionally touches only the backend. If Keycloak and the
frontend are stopped, start them and wait for health checks:

```bash
docker compose up -d --wait keycloak frontend
docker compose ps
```

All four services must be running before testing login and application pages.
Check database readiness through the frontend container:

```bash
docker compose exec -T frontend \
  wget -qO- http://backend:8080/health/ready
```

Expect `Healthy`. On a fresh setup, apply step 6 before deploying the enabled
audit filter in step 7 or checking audited journey/booking endpoints. The
enabled filter requires the audit table. The current local stack has already
completed both steps; no migration or rebuild is pending.

## 6. Apply the migration under its owner

Proceed only after provisioning and runtime verification have succeeded.
The reviewed target is `20261203204007_AddApplicationAudit`. Applying that
target creates the audit table, records migration history, and invokes EF's
existing idempotent reference-data seeding. It does not activate auditing.

Run the following in Bash on the host, from the repository root. The current
local database is `star_dust`, exposed on port 5432; adjust those two values if
using another deployment. Supply the migrator password, not APP_DB_PASSWORD.

```bash
(
  set -e
  audit_project=backend/src/StarDustTravelAgency.Api
  dotnet build "$audit_project" --no-restore \
    --disable-build-servers -m:1

  read -r -s -p 'Migration database password: ' audit_migration_password
  printf '\n'

  audit_connection='Host=127.0.0.1;Port=5432;Database=star_dust;'
  audit_connection+='Username=star_dust_migrator;Include Error Detail=false'

  ConnectionStrings__Postgres="$audit_connection" \
  PGPASSWORD="$audit_migration_password" \
    dotnet ef database update 20261203204007_AddApplicationAudit \
      --project "$audit_project" \
      --startup-project "$audit_project" \
      --no-build
)
```

The subshell confines the variables to this command block. Npgsql reads the
password from PGPASSWORD when the connection string omits Password, so special
characters need no connection-string escaping. Do not enable shell tracing or
print the password. It is not placed in shell history or CLI arguments, but it
is temporarily present in the child process environment.

Specifying ConnectionStrings__Postgres lets Program construct its DbContext
at design time. Explicitly naming the target prevents a later migration from
being applied accidentally. Run as `star_dust_migrator` so its default table
grants give runtime INSERT and reviewer SELECT on the new audit table.

After success, rerun step 4's inspection script. The audit-table flag should be
true, and its permission matrix should match the documented roles. There is
no need to rerun provisioning just to apply the default grants. No backend
restart is needed for this table-only change. Deploying the transaction filter
is a separate step described below. A fresh table may remain empty before that
deployment; the existing local stack is already deployed and has audit rows.

Keep bootstrap credentials for recovery and future provisioning. Do not demote
or delete the initialization role, change Keycloak credentials, or delete the
PostgreSQL volume as part of this setup.

## 7. Deploy the transactional filter

Completed locally and verified on December 6, 2026. For a fresh setup or later
code deployment, verify step 6 before rebuilding and starting the backend:

```bash
docker compose up -d --build --wait backend
```

If other services are stopped, restore them before browser checks:

```bash
docker compose up -d --wait keycloak frontend
```

The checked-in `Audit:Enabled` value is true. View journeys and owned bookings
in the browser, then optionally create a booking. Successful operations should
now insert rows in audit.star_dust_events. Audit reviewers or an administrator
can inspect those rows; the application runtime cannot read its own audit log.
Anonymous readiness/liveness probes do not create audit records. No additional
migration or reference-data seeding is required for this code deployment.

## Verification performed during development

The scripts were exercised against the actual EF-generated schema in a
temporary PostgreSQL 18 container with no network access or published ports.
Provisioning was rerun before and after applying the audit migration under the
migration identity. Checks verified runtime audit INSERT succeeds while SELECT,
UPDATE, DELETE, TRUNCATE, schema CREATE, and migration-history SELECT fail.
Developer audit SELECT failed; reviewer SELECT succeeded and DELETE failed.
The inspection report matched the expected matrix. The test container was
removed; this does not provision or verify the user's running database.

The running local stack has since been inspected using read-only checks:
all services are healthy, table ownership and schema permissions match the
plan, both login passwords are set, and backend readiness opened a connection
as `star_dust_runtime`. The four previous migrations are applied; the audit
migration was then verified applied under its expected owner. Password setup was
checked without displaying stored password hashes or plaintext secrets.

After the application images were rebuilt, the December 6, 2026 read-only
inspection found 18 browser-generated audit events covering all five actions.
The booking creation record matched its owner, booking ID, journey, traveler
count, route, direction, timestamps, and spaceship in the business tables.
Journey generation and subsequent read counts were consistent. Required audit
metadata was populated, payloads contained the expected allowlisted fields,
and runtime/reviewer/developer privileges retained their intended separation.
This completes local deployment and browser verification. Concurrency overhead
measurement remains pending; successful live rows do not replace isolated
transaction-failure tests.

## PostgreSQL references

- [Default privileges][defaults]
- [GRANT](https://www.postgresql.org/docs/18/sql-grant.html)
- [psql password prompt](https://www.postgresql.org/docs/18/app-psql.html)
- [Npgsql password sources][npgsql]

[defaults]: https://www.postgresql.org/docs/18/sql-alterdefaultprivileges.html
[npgsql]: https://www.npgsql.org/doc/connection-string-parameters.html
