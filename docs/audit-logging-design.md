# Transactional audit logging design

## Status and scope

This is an approved extension to the completed learning project. Steps 1 and 2
define the contract, options, EF Core model, and an unapplied migration. No
requests are audited yet. Step 3's roles and schema grants are provisioned and
verified in the running stack. The audit table migration remains pending.
Transactional request enforcement belongs to a later slice.

PostgreSQL is the audit destination. The existing application database contains
an `audit` schema with one table per application: `audit.star_dust_events` for
Star Dust. There is no Elasticsearch publisher, outbox, or separate database.

The earlier `authenticated-action-audit-gate-flow.drawio` describes a superseded
Elasticsearch proposal. It is not the runtime design for this extension. Its
replacement belongs to the later documentation and diagram slice.

## Contract when enforcement is implemented

- Successful writes and their audit entries share one connection and one
  PostgreSQL transaction. Both commit, or both roll back.
- Successful reads are recorded and committed before response execution.
  Read results are materialized; streaming is outside this initial scope.
- A read record means the backend prepared the data, not that a browser
  received or a person viewed it. Network delivery cannot be transactional.
- Failed authorization, invalid input, business rejections, and execution
  failures do not produce successful-operation audit entries in this scope.
- There are no `ActionAttempted` records or separate outcome events.
- Audit persistence failure prevents success. A write rolls back; a read
  response is withheld. Do not catch an audit failure and continue normally.
- Identity comes from validated JWT `sub` and issuer claims, never form input.
- Once committed, audit events are not updated by application code.
- Retention administration is separate from application permissions.

The later global action filter will open the transaction before controller
execution and commit after the business service and audit insert succeed.
Existing service `SaveChangesAsync()` calls must join that transaction. A
successful action result means a 2xx business response; unsuccessful results
and exceptions roll back. Serialization or transport failures after commit
cannot undo the committed operation or its audit evidence.

The system-status endpoint currently uses a separate Npgsql `SELECT 1`. It has
no business mutation; its audit insert must still commit before its response.
No separate connection may be used for transactional business writes.

## Initial endpoint coverage

| Controller action | Audit action | Operation |
| --- | --- | --- |
| `JourneysController.GetWeek` | `journey.read.week` | Read |
| `JourneysController.GenerateWeek` | `journey.generate.week` | Create |
| `BookingsController.GetMine` | `booking.read.mine` | Read |
| `BookingsController.Create` | `booking.create` | Create |
| `SystemController.GetStatus` | `system.read.status` | Read |

Week generation is an audited operation even when zero journeys are created.
Anonymous health checks, Swagger, frontend assets, and EF seeding are excluded.
A later coverage test must flag new protected actions without audit metadata.
Browser cache hits do not call the API; each actual successful API read is
audited, including automatic refetches.

## Storage model

| Column | PostgreSQL type | Meaning |
| --- | --- | --- |
| `event_id` | uuid, primary key | Application-generated immutable event ID |
| `occurred_at_utc` | timestamptz | Backend operation timestamp in UTC |
| `user_subject` | varchar(255) | Validated user subject |
| `user_issuer` | varchar(2048) | Validated identity-provider issuer |
| `action` | varchar(128) | Stable business action name |
| `operation` | varchar(16) | Read, Create, Update, or Delete |
| `resource_id` | varchar(255), nullable | Resource ID where applicable |
| `trace_id` | varchar(64) | Server request correlation |
| `details` | text | Allowlisted context serialized as JSON |

Only the primary-key index is created. There are no secondary or payload
indexes, database-generated values, or business foreign keys. Supplying values
in the application avoids generated-value reads during audit inserts, which
supports the planned INSERT-only runtime permissions. Real permission tests
remain necessary in the RBAC slice.

`details` is text rather than jsonb: PostgreSQL need not parse and normalize
each payload for JSON queries that we do not need. The later audit writer must
serialize JSON with System.Text.Json. Raw SQL inserts are not guaranteed to
contain valid JSON by this model. No partitioning is introduced initially.

## Allowed business details

- Journey reads: requested week and returned record count.
- Week generation: requested week, created count, and existing count.
- Booking reads: current-user ownership scope and returned record count.
- Booking creation: booking ID, journey ID, traveler count, and resolved route,
  direction, departure, and spaceship information where available.
- System status: the connectivity-check result.

Resolve destination and route labels from PostgreSQL, not browser labels. Keep
resource IDs and names as historical values; no foreign key should remove or
invalidate audit evidence when business data changes.

Do not copy entire request or response bodies. Exclude passwords, JWTs,
authorization headers, database secrets, contact email, and special requests.
Store UTC; presentation may use the project's UTC+3 convention.

## Configuration and deployment boundary

`AuditOptions` binds to `Audit:Enabled` in `appsettings.json`. Options default
to false and the checked-in value remains false while enforcement is pending.
Setting it to true in this slice does not activate logging: only the options
binding exists. The later filter will sample the flag once per request.

After enforcement is implemented:

- true requires audit persistence for successful covered operations;
- false intentionally disables auditing and its atomic-audit guarantee;
- database schema provisioning remains an explicit migration operation.

Configuration is not a user-controlled request parameter. Changes in a running
container may require a restart depending on how configuration is provided.

## Access separation

Provisioning instructions and checks are in `audit-database-access.md`.
Compose uses `star_dust_runtime`; migration commands use `star_dust_migrator`.
The scripts were executed explicitly and the backend's runtime login verified.

| Role | Audit permissions |
| --- | --- |
| Application runtime | Schema USAGE and table INSERT only |
| Ordinary developer | No schema or table access |
| Audit reviewer | Schema USAGE and table SELECT only |
| Migration/administration | Owns and manages the audit objects |

Runtime must not own the table or use the PostgreSQL initialization superuser.
Ordinary developers must not inherit privileged roles. Revoke unwanted PUBLIC
privileges explicitly when provisioning; schema naming is not access control.
Audit reviewers do not get mutation rights. A separate retention role can be
introduced when an approved retention policy needs it.

## Migration review and remaining work

The new migration should create only the audit schema and its application
table, including the primary key. It must not rewrite existing business data.
Generated migration: `20261203204007_AddApplicationAudit`. Its forward SQL was
inspected offline: it creates the schema and table, then records EF migration
history. It has not been applied; model tests do not prove database RBAC or
transactional request enforcement, which remain later checkpoints.
Applying it does not grant the final role permissions or enable logging.
Its rollback drops the audit table and therefore destroys its records; use
rollback only before collecting real audit evidence or after an approved
backup/retention decision. Never use a blanket DROP SCHEMA CASCADE.

Next slices: provision roles, implement the shared transaction filter and
allowlisted context collection, verify PostgreSQL rollback and permissions,
measure concurrency overhead, and replace the superseded draw.io proposal.
