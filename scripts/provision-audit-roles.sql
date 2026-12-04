-- Provisions Star Dust roles before its audit migration is applied.
-- Compose uses the runtime login; dotnet ef uses the migrator login.
-- Run as the bootstrap administrator against the application database only.
\set ON_ERROR_STOP on

BEGIN;
SET LOCAL lock_timeout = '5s';

-- Validates the target and creates only the four application-specific roles.
DO $roles$
DECLARE
    role_spec record;
    existing_role record;
    table_name text;
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_roles
        WHERE rolname = current_user AND rolsuper
    ) THEN
        RAISE EXCEPTION 'Run provisioning as the bootstrap administrator';
    END IF;

    FOREACH table_name IN ARRAY ARRAY[
        'bookings', 'destinations', 'journeys', 'launch_stations',
        'routes', 'spaceships', 'weekly_schedules', '__EFMigrationsHistory'
    ] LOOP
        IF to_regclass(format('public.%I', table_name)) IS NULL THEN
            RAISE EXCEPTION 'Missing public.% in database %',
                table_name, current_database();
        END IF;
    END LOOP;

    FOR role_spec IN
        SELECT * FROM (VALUES
            ('star_dust_runtime', true),
            ('star_dust_migrator', true),
            ('star_dust_developer', false),
            ('star_dust_audit_reviewer', false)
        ) AS required_roles(role_name, can_login)
    LOOP
        SELECT * INTO existing_role FROM pg_roles
        WHERE rolname = role_spec.role_name;

        IF FOUND THEN
            IF existing_role.rolsuper OR existing_role.rolcreatedb
                OR existing_role.rolcreaterole
                OR existing_role.rolreplication
                OR existing_role.rolbypassrls
                OR existing_role.rolcanlogin <> role_spec.can_login
                OR EXISTS (
                    SELECT 1 FROM pg_auth_members
                    WHERE member = existing_role.oid
                ) THEN
                RAISE EXCEPTION 'Unexpected privileges/membership for %',
                    role_spec.role_name;
            END IF;
        ELSE
            EXECUTE format(
                'CREATE ROLE %I %s NOSUPERUSER NOCREATEDB NOCREATEROLE '
                'NOREPLICATION NOBYPASSRLS NOINHERIT',
                role_spec.role_name,
                CASE WHEN role_spec.can_login THEN 'LOGIN' ELSE 'NOLOGIN' END
            );
        END IF;

        EXECUTE format(
            'GRANT CONNECT ON DATABASE %I TO %I',
            current_database(), role_spec.role_name
        );
    END LOOP;
END;
$roles$;

-- Transfers existing application tables so future EF ALTERs need no superuser.
DO $ownership$
DECLARE
    table_name text;
BEGIN
    FOREACH table_name IN ARRAY ARRAY[
        'bookings', 'destinations', 'journeys', 'launch_stations',
        'routes', 'spaceships', 'weekly_schedules', '__EFMigrationsHistory'
    ] LOOP
        EXECUTE format(
            'ALTER TABLE public.%I OWNER TO star_dust_migrator', table_name
        );
        EXECUTE format(
            'REVOKE ALL ON TABLE public.%I FROM PUBLIC, '
            'star_dust_runtime, star_dust_developer, '
            'star_dust_audit_reviewer', table_name
        );
        IF table_name <> '__EFMigrationsHistory' THEN
            EXECUTE format(
                'GRANT SELECT ON TABLE public.%I '
                'TO star_dust_runtime, star_dust_developer', table_name
            );
        END IF;
    END LOOP;
END;
$ownership$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE ALL ON SCHEMA public FROM star_dust_runtime,
    star_dust_developer, star_dust_audit_reviewer;
GRANT USAGE, CREATE ON SCHEMA public TO star_dust_migrator;
GRANT USAGE ON SCHEMA public TO star_dust_runtime, star_dust_developer;
GRANT INSERT ON public.bookings, public.journeys TO star_dust_runtime;

-- Creates the empty boundary now; AddApplicationAudit creates its table later.
CREATE SCHEMA IF NOT EXISTS audit AUTHORIZATION star_dust_migrator;
ALTER SCHEMA audit OWNER TO star_dust_migrator;
REVOKE ALL ON SCHEMA audit FROM PUBLIC, star_dust_runtime,
    star_dust_developer, star_dust_audit_reviewer;
GRANT USAGE ON SCHEMA audit
    TO star_dust_runtime, star_dust_audit_reviewer;

-- Applies to future objects created by the migrator, not the bootstrap role.
ALTER DEFAULT PRIVILEGES FOR ROLE star_dust_migrator
    REVOKE ALL ON TABLES FROM PUBLIC, star_dust_runtime,
        star_dust_developer, star_dust_audit_reviewer;
ALTER DEFAULT PRIVILEGES FOR ROLE star_dust_migrator IN SCHEMA public
    GRANT SELECT ON TABLES TO star_dust_runtime, star_dust_developer;
ALTER DEFAULT PRIVILEGES FOR ROLE star_dust_migrator IN SCHEMA audit
    REVOKE ALL ON TABLES FROM star_dust_runtime,
        star_dust_developer, star_dust_audit_reviewer;
ALTER DEFAULT PRIVILEGES FOR ROLE star_dust_migrator IN SCHEMA audit
    GRANT INSERT ON TABLES TO star_dust_runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE star_dust_migrator IN SCHEMA audit
    GRANT SELECT ON TABLES TO star_dust_audit_reviewer;

-- Allows rerunning provisioning after the application audit table exists.
DO $existing_audit$
BEGIN
    IF to_regclass('audit.star_dust_events') IS NOT NULL THEN
        ALTER TABLE audit.star_dust_events OWNER TO star_dust_migrator;
        REVOKE ALL ON audit.star_dust_events FROM PUBLIC,
            star_dust_runtime, star_dust_developer,
            star_dust_audit_reviewer;
        GRANT INSERT ON audit.star_dust_events TO star_dust_runtime;
        GRANT SELECT ON audit.star_dust_events TO star_dust_audit_reviewer;
    END IF;
END;
$existing_audit$;

COMMIT;
