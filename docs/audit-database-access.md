# Audit database access setup

This is step 3 of `audit-logging-design.md`, for the existing migrated Star Dust
database. Run commands from the repository root. Nothing is provisioned
automatically at application startup. The audit migration remains unapplied
until the next slice; auditing remains disabled.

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

After the next migration, rerun this inspection. Runtime must have only INSERT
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

Check readiness and the existing journey/booking screens. The audit table is
not queried by current code, so its pending migration does not block this
runtime change. Auditing is still not enforced in this slice.

## Next checkpoint: migration under its owner

Do not apply the audit migration in this provisioning slice. We will supply
the host .NET CLI command using the migration login in the next checkpoint.
That command must receive a migration connection string; it must not reuse
the API's runtime credentials. It also performs EF's existing reference-data
seeding, which is why it needs the migration role's business-table ownership.

Keep bootstrap credentials for recovery and future provisioning. Do not demote
or delete the initialization role, change Keycloak credentials, or delete the
PostgreSQL volume as part of this setup.

## Verification performed during development

The scripts were exercised against the actual EF-generated schema in a
temporary PostgreSQL 18 container with no network access or published ports.
Provisioning was rerun before and after applying the audit migration under the
migration identity. Checks verified runtime audit INSERT succeeds while SELECT,
UPDATE, DELETE, TRUNCATE, schema CREATE, and migration-history SELECT fail.
Developer audit SELECT failed; reviewer SELECT succeeded and DELETE failed.
The inspection report matched the expected matrix. The test container was
removed; this does not provision or verify the user's running database.

## PostgreSQL references

- [Default privileges][defaults]
- [GRANT](https://www.postgresql.org/docs/18/sql-grant.html)
- [psql password prompt](https://www.postgresql.org/docs/18/app-psql.html)

[defaults]: https://www.postgresql.org/docs/18/sql-alterdefaultprivileges.html
