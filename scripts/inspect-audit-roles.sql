-- Reports effective Star Dust privileges without writing audit/business rows.
-- Run after provisioning; audit-table results stay empty until its migration.
\set ON_ERROR_STOP on

SELECT rolname, rolcanlogin, rolsuper, rolcreatedb,
    rolcreaterole, rolreplication, rolbypassrls
FROM pg_roles
WHERE rolname IN (
    'star_dust_runtime', 'star_dust_migrator',
    'star_dust_developer', 'star_dust_audit_reviewer'
)
ORDER BY rolname;

SELECT role_name,
    has_schema_privilege(role_name, 'audit', 'USAGE') AS audit_usage,
    has_schema_privilege(role_name, 'audit', 'CREATE') AS audit_create
FROM (VALUES
    ('star_dust_runtime'), ('star_dust_migrator'),
    ('star_dust_developer'), ('star_dust_audit_reviewer')
) AS application_roles(role_name);

SELECT role_name,
    has_table_privilege(role_name, table_oid, 'SELECT') AS can_select,
    has_table_privilege(role_name, table_oid, 'INSERT') AS can_insert,
    has_table_privilege(role_name, table_oid, 'UPDATE') AS can_update,
    has_table_privilege(role_name, table_oid, 'DELETE') AS can_delete,
    has_table_privilege(role_name, table_oid, 'TRUNCATE') AS can_truncate
FROM (VALUES
    ('star_dust_runtime'), ('star_dust_migrator'),
    ('star_dust_developer'), ('star_dust_audit_reviewer')
) AS application_roles(role_name)
CROSS JOIN (
    SELECT to_regclass('audit.star_dust_events') AS table_oid
) AS audit_table
WHERE table_oid IS NOT NULL;

SELECT to_regclass('audit.star_dust_events') IS NOT NULL
    AS audit_table_migration_applied;

SELECT member_role.rolname AS member, parent_role.rolname AS granted_role
FROM pg_auth_members membership
JOIN pg_roles member_role ON member_role.oid = membership.member
JOIN pg_roles parent_role ON parent_role.oid = membership.roleid
WHERE member_role.rolname IN (
    'star_dust_runtime', 'star_dust_migrator',
    'star_dust_developer', 'star_dust_audit_reviewer'
);
