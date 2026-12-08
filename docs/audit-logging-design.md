# Transactional audit logging design

## Status and scope

This is an approved extension to the completed learning project. The audit
schema, table migration, and roles have been applied and verified in the local
stack. Transactional request enforcement is deployed locally with auditing
enabled. Commit/rollback behavior was tested against isolated PostgreSQL 18;
real browser audit rows were inspected on December 6, 2026. Concurrency
overhead has not yet been measured.

PostgreSQL is the audit destination. The existing application database contains
an `audit` schema with one table per application: `audit.star_dust_events` for
Star Dust. There is no Elasticsearch publisher, outbox, or separate database.

The current method-level runtime flow is in
[booking audit sequence][booking-audit].
Its four UML sequence pages cover the transaction boundary, business save,
detail capture, and audit commit/rollback, with parameters and return values.
Lifelines, call/return arrows, interaction references, and an `alt` fragment
show the runtime flow without full-width explanatory banners. The earlier
`authenticated-action-audit-gate-flow.drawio` is a historical Elasticsearch
proposal, not the runtime design for this extension.

[booking-audit]:
  ../diagrams/booking-creation-transactional-audit-sequence.drawio

## Enforced contract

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

The global TransactionalAuditFilter opens the transaction before controller
execution and commits after the business service and audit insert succeed.
Existing service `SaveChangesAsync()` calls join that transaction. A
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
AuditCoverageTests flags controller actions without explicit audit metadata.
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
supports the INSERT-only runtime permissions verified in the RBAC slice.

`details` is text rather than jsonb: PostgreSQL need not parse and normalize
each payload for JSON queries that we do not need. AuditContext serializes
JSON with System.Text.Json. Raw SQL inserts are not guaranteed to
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
to false if configuration is absent; the checked-in value is now true because
the table migration is applied and enforcement is implemented. The filter uses
IOptionsSnapshot and samples the flag once per request.

Configuration behavior:

- true requires audit persistence for successful covered operations;
- false intentionally disables auditing and its atomic-audit guarantee;
- database schema provisioning remains an explicit migration operation.

Configuration is not a user-controlled request parameter. appsettings.json is
copied into the image at build time, so source edits require rebuilding the
backend. An environment override `Audit__Enabled=false` also works when added
to deployment configuration, then the container must be recreated.

## Runtime components and transaction lifetime

- Program registers TransactionalAuditFilter globally and AuditContext as a
  scoped service, shared by the filter, controller, and BookingService.
- AuditActionAttribute declares the stable business name and operation on
  every controller action. Missing metadata fails before action execution.
- The filter requires validated subject and issuer claims, then begins the
  ApplicationDbContext transaction. Missing identity claims forbid execution.
- Controllers capture query scope and counts. BookingService resolves route
  context while reading the Journey, then captures only approved fields.
- AuditContext.Capture is a no-op when the filter is disabled. When enabled,
  it serializes selected details and optional resource ID for the audit row.
- Non-2xx action results or action exceptions roll back without an audit row.
  ApiController model-validation short circuits and authorization failures
  also leave no completed-operation record.
- Successful actions must supply details and return a status-code result.
  Missing context fails closed and rolls back any service SaveChanges calls.
- The filter saves AuditEvent and commits before MVC executes its result.
  Serialization and network delivery follow the database transaction.

The first implementation supports existing materialized JSON responses. It
does not support streaming, file responses, or actions that directly write the
HTTP response. Keep database transactions free of remote network calls. The
filter is an API request boundary; background jobs invoking services directly
do not automatically acquire it and must define auditing if introduced later.

Audit persistence exceptions are logged through ILogger and propagated to the
existing global exception handler, which returns HTTP 500 ProblemDetails. No
new HTTP response DTO or generated TypeScript client change is required.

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

## Applied migration and verification

The migration creates only the audit schema and its application table,
including the primary key. It does not rewrite existing business data.
Generated migration: `20261203204007_AddApplicationAudit`. Its forward SQL was
inspected offline: it creates the schema and table, then records EF migration
history. Its application was verified in the running database: the owner is
star_dust_migrator and the only index is PK_star_dust_events. Default grants
give runtime INSERT only, reviewer SELECT only, and developer no audit access.
Its rollback drops the audit table and therefore destroys its records; use
rollback only before collecting real audit evidence or after an approved
backup/retention decision. Never use a blanket DROP SCHEMA CASCADE.

Run ordinary backend tests with the existing dotnet test command. Real
transaction checks are opt-in because they need Docker and PostgreSQL:

```bash
sh scripts/test-audit-postgres.sh
```

The runner builds the backend tests, exports migration SQL offline, creates a
disposable PostgreSQL 18 container bound to a random loopback port, provisions
the actual roles, applies the audit migration as its owner, and exercises HTTP
requests using the restricted runtime login. It never connects to the Compose
database and removes its container and generated SQL at exit. Test-only auth
and failure controllers live only in the test assembly, not the application.

The ten PostgreSQL cases verify successful writes and reads, failed audit
insertion rolling back a saved booking, withheld read responses, rejected
operations, disabled auditing, zero-change generation, health exclusions,
missing metadata/details, and rollback after an action rejection or exception.
Assertions use fresh administrator connections outside the request transaction.
Private contact details and notes are checked to be absent from audit payloads.

After the image rebuild, read-only inspection on December 6, 2026 verified 18
events across all five audited actions: eight journey reads, seven booking
reads, one week generation, one booking creation, and one system-status read.
Every event and request identifier was distinct, required metadata was present,
and all details payloads were JSON objects with the expected allowlisted keys.
The booking audit's owner, resource ID, journey, traveler count, route labels,
direction, timestamps, and spaceship matched the business records. Generation
recorded 60 journeys, followed by a read returning 60; database counts matched
the application's UTC+3 week boundaries. Effective grants and the sole
primary-key index were also confirmed. These successful browser operations
complement, rather than replace, the isolated rollback and withheld-read tests.

The remaining checkpoint is measuring concurrency overhead. The transactional
booking sequence documents the implemented flow instead of the earlier
Elasticsearch proposal. No additional migration or deployment is pending for
this slice.
