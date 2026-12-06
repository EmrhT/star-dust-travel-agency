using Microsoft.EntityFrameworkCore;
using Npgsql;
using StarDustTravelAgency.Api.Persistence;
using StarDustTravelAgency.Api.Persistence.Seeding;
using StarDustTravelAgency.Api.Services.Journeys;

// Seeds only the explicitly named isolated audit_test PostgreSQL database.
// AuditIntegrationTests use runtime HTTP calls and separate admin assertions.
namespace StarDustTravelAgency.Api.Tests;

/// <summary>
/// Prepares test journeys and a trigger that deliberately rejects audit rows.
/// Requires schema and role provisioning from the isolated integration runner.
/// </summary>
public sealed class AuditDatabaseFixture : IAsyncLifetime
{
    public Guid JourneyId { get; private set; }

    /// <summary>
    /// Opens only an explicitly configured audit_test database for assertions.
    /// Prevents fixture seeding against Star Dust's real application database.
    /// </summary>
    public ApplicationDbContext CreateAdminContext()
    {
        var connection = Environment.GetEnvironmentVariable(
            "AUDIT_TEST_ADMIN_CONNECTION")
            ?? throw new InvalidOperationException(
                "Test database not configured");
        if (new NpgsqlConnectionStringBuilder(connection).Database
            != "audit_test")
        {
            throw new InvalidOperationException("Only audit_test is permitted");
        }

        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection).Options);
    }

    /// <summary>
    /// Creates AuditApiFactory with the test runtime credentials and switch.
    /// The application never receives the administrator connection string.
    /// </summary>
    public AuditApiFactory CreateFactory(bool enabled = true)
    {
        var connection = Environment.GetEnvironmentVariable(
            "AUDIT_TEST_RUNTIME_CONNECTION")
            ?? throw new InvalidOperationException(
                "Test runtime not configured");
        if (new NpgsqlConnectionStringBuilder(connection).Database
            != "audit_test")
        {
            throw new InvalidOperationException("Only audit_test is permitted");
        }

        return new AuditApiFactory(connection, enabled);
    }

    /// <summary>
    /// Seeds reference rows and a week, then installs targeted audit failures.
    /// Does nothing when optional PostgreSQL integration tests are not enabled.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("AUDIT_TEST_ADMIN_CONNECTION")
            is null)
        {
            return;
        }

        await using var context = CreateAdminContext();
        await ReferenceDataSeeder.SeedAsync(context, CancellationToken.None);
        await new JourneyGenerationService(context)
            .GenerateWeekAsync(new DateOnly(2026, 10, 12));
        JourneyId = await context.Journeys.Select(journey => journey.Id)
            .FirstAsync();

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION audit.reject_test_audit() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.user_subject LIKE 'audit-fail-%' THEN
                    RAISE EXCEPTION 'Deliberate audit insertion failure';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER reject_test_audit
            BEFORE INSERT ON audit.star_dust_events
            FOR EACH ROW EXECUTE FUNCTION audit.reject_test_audit();
            """);
    }

    /// <summary>
    /// Leaves container cleanup to the isolated integration runner's EXIT trap.
    /// </summary>
    public Task DisposeAsync() => Task.CompletedTask;
}

/// <summary>
/// Makes PostgreSQL cases opt-in; ordinary tests need no running database.
/// The integration runner supplies both guarded audit_test connection strings.
/// </summary>
public sealed class AuditPostgresFactAttribute : FactAttribute
{
    /// <summary>
    /// Reports missing prerequisites when AuditIntegrationTests are skipped.
    /// </summary>
    public AuditPostgresFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AUDIT_TEST_ADMIN_CONNECTION")
            is null)
        {
            Skip = "Run scripts/test-audit-postgres.sh for PostgreSQL checks.";
        }
    }
}
