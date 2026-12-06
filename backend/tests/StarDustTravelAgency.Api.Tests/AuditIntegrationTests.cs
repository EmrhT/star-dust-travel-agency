using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StarDustTravelAgency.Api.Auditing;

// Exercises HTTP auditing against real PostgreSQL with the restricted login.
// AuditDatabaseFixture seeds an isolated database without touching Compose.
namespace StarDustTravelAgency.Api.Tests;

/// <summary>
/// Proves audit commits, rollback, exclusions, and disabled HTTP behavior.
/// AuditApiFactory uses the actual filter, services, controllers, and mappings.
/// </summary>
public sealed class AuditIntegrationTests
    : IClassFixture<AuditDatabaseFixture>
{
    private readonly AuditDatabaseFixture _database;

    /// <summary>
    /// Shares AuditDatabaseFixture across this sequential integration class.
    /// </summary>
    public AuditIntegrationTests(AuditDatabaseFixture database)
    {
        _database = database;
    }

    /// <summary>
    /// Proves BookingService and its audit commit under the runtime role.
    /// Checks identity, resolved context, and excluded private fields.
    /// </summary>
    [AuditPostgresFact]
    public async Task Booking_commits_with_trusted_and_allowlisted_audit()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "booking-success");
        var response = await CreateBookingAsync(client);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var context = _database.CreateAdminContext();
        var booking = await context.Bookings.SingleAsync(
            row => row.UserSubject == "booking-success");
        var audit = await context.AuditEvents.SingleAsync(
            row => row.UserSubject == "booking-success");

        Assert.Equal("booking.create", audit.Action);
        Assert.Equal(AuditOperation.Create, audit.Operation);
        Assert.Equal(booking.Id.ToString(), audit.ResourceId);
        Assert.Equal(
            "https://audit-test.invalid/realms/test", audit.UserIssuer);
        using var details = JsonDocument.Parse(audit.Details);
        Assert.Equal(2, details.RootElement
            .GetProperty("numberOfTravelers").GetInt32());
        Assert.Equal(_database.JourneyId, details.RootElement
            .GetProperty("journeyId").GetGuid());
        Assert.False(string.IsNullOrEmpty(details.RootElement
            .GetProperty("destination").GetString()));
        Assert.DoesNotContain("contactEmail", audit.Details);
        Assert.DoesNotContain("specialRequests", audit.Details);
        Assert.DoesNotContain("private@example.invalid", audit.Details);
        Assert.DoesNotContain("private passenger note", audit.Details);
        Assert.DoesNotContain("untrusted-owner", audit.Details);
    }

    /// <summary>
    /// Confirms a materialized journey read has an audit when HTTP completes.
    /// The server records query scope and count rather than copying all rows.
    /// </summary>
    [AuditPostgresFact]
    public async Task Read_commits_audit_before_successful_response()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "read-success");
        var response = await client.GetAsync(
            "/api/journeys?weekStarting=2026-10-12");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var rows = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        await using var context = _database.CreateAdminContext();
        var audit = await context.AuditEvents.SingleAsync(
            row => row.UserSubject == "read-success");
        Assert.Equal(AuditOperation.Read, audit.Operation);
        using var details = JsonDocument.Parse(audit.Details);
        Assert.Equal(rows.RootElement.GetArrayLength(), details.RootElement
            .GetProperty("returnedRecordCount").GetInt32());
        Assert.Equal("2026-10-12", details.RootElement
            .GetProperty("weekStarting").GetString());
    }

    /// <summary>
    /// Rejects audit INSERT after BookingService has saved its business row.
    /// A fresh admin connection must see neither booking nor audit afterward.
    /// </summary>
    [AuditPostgresFact]
    public async Task Audit_failure_rolls_back_a_saved_booking()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "audit-fail-write");
        var response = await CreateBookingAsync(client);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await AssertNoRowsAsync("audit-fail-write");
    }

    /// <summary>
    /// Rejects read auditing and confirms that no successful data body escapes.
    /// The global exception handler must return a problem response instead.
    /// </summary>
    [AuditPostgresFact]
    public async Task Audit_failure_withholds_read_data()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "audit-fail-read");
        var response = await client.GetAsync(
            "/api/journeys?weekStarting=2026-10-12");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json",
            response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Object, body.RootElement.ValueKind);
        Assert.False(body.RootElement.TryGetProperty("journeys", out _));
        await AssertNoRowsAsync("audit-fail-read");
    }

    /// <summary>
    /// Keeps unauthorized, invalid, and rejected operations unaudited.
    /// Exercises authentication, policies, model binding, and business rules.
    /// </summary>
    [AuditPostgresFact]
    public async Task Unsuccessful_requests_do_not_record_completed_operations()
    {
        using var factory = _database.CreateFactory();
        using var anonymous = factory.CreateClient();
        var unauthorized = await anonymous.GetAsync("/api/bookings/mine");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        using var client = CreateClient(factory, "rejected-user");
        var forbidden = await client.PostAsJsonAsync(
            "/api/journeys/generate-week", new { weekStarting = "2026-10-12" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var invalid = await client.GetAsync(
            "/api/journeys?weekStarting=2026-10-11");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var invalidForm = await CreateBookingAsync(client, 0);
        Assert.Equal(HttpStatusCode.BadRequest, invalidForm.StatusCode);
        var missing = await client.PostAsJsonAsync("/api/bookings", new
        {
            journeyId = Guid.NewGuid(),
            numberOfTravelers = 1,
            contactEmail = "private@example.invalid",
        });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await AssertNoRowsAsync("rejected-user");
    }

    /// <summary>
    /// Confirms Audit.Enabled=false skips audit INSERT but preserves bookings.
    /// Uses a subject whose audit would deliberately fail if the filter ran.
    /// </summary>
    [AuditPostgresFact]
    public async Task Disabled_auditing_preserves_normal_business_execution()
    {
        using var factory = _database.CreateFactory(enabled: false);
        using var client = CreateClient(factory, "audit-fail-disabled");
        var response = await CreateBookingAsync(client);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var context = _database.CreateAdminContext();
        Assert.True(await context.Bookings.AnyAsync(
            row => row.UserSubject == "audit-fail-disabled"));
        Assert.False(await context.AuditEvents.AnyAsync(
            row => row.UserSubject == "audit-fail-disabled"));
    }

    /// <summary>
    /// Records generation as a completed operation even if it changes no rows.
    /// The fixture already generated the requested reference week.
    /// </summary>
    [AuditPostgresFact]
    public async Task Idempotent_generation_still_records_an_audit()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "generation-user", true);
        var response = await client.PostAsJsonAsync(
            "/api/journeys/generate-week", new { weekStarting = "2026-10-12" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var context = _database.CreateAdminContext();
        var audit = await context.AuditEvents.SingleAsync(
            row => row.UserSubject == "generation-user");
        Assert.Equal("journey.generate.week", audit.Action);
        using var details = JsonDocument.Parse(audit.Details);
        Assert.Equal(0, details.RootElement.GetProperty("created").GetInt32());
        Assert.Equal(60, details.RootElement
            .GetProperty("alreadyExisted").GetInt32());
    }

    /// <summary>
    /// Covers booking and system reads through TransactionalAuditFilter.
    /// Anonymous health probes must not create additional audit rows.
    /// </summary>
    [AuditPostgresFact]
    public async Task Other_reads_are_audited_and_health_is_excluded()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "other-reads");
        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/api/bookings/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/api/system/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/health/live")).StatusCode);
        await using var context = _database.CreateAdminContext();
        var names = await context.AuditEvents
            .Where(row => row.UserSubject == "other-reads")
            .Select(row => row.Action).OrderBy(name => name).ToArrayAsync();
        Assert.Equal(
            new[] { "booking.read.mine", "system.read.status" }, names);
    }

    /// <summary>
    /// Rejects unannotated actions and operations missing safe audit details.
    /// A saved probe booking must roll back when audit context is missing.
    /// </summary>
    [AuditPostgresFact]
    public async Task Missing_metadata_or_details_cannot_bypass_auditing()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "missing-context");
        var metadata = await client.GetAsync("/audit-test/missing-metadata");
        Assert.Equal(HttpStatusCode.InternalServerError, metadata.StatusCode);
        var details = await client.PostAsync(
            "/audit-test/missing-details", null);
        Assert.Equal(HttpStatusCode.InternalServerError, details.StatusCode);
        await AssertNoRowsAsync("missing-context");
    }

    /// <summary>
    /// Rolls back service saves when an action returns conflict or throws.
    /// Verifies both paths using independent admin database observations.
    /// </summary>
    [AuditPostgresFact]
    public async Task Rejections_and_exceptions_roll_back_prior_service_saves()
    {
        using var factory = _database.CreateFactory();
        using var client = CreateClient(factory, "probe-user");
        var rejected = await client.PostAsync("/audit-test/reject", null);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        await AssertNoRowsAsync("probe-user");
        var failed = await client.PostAsync("/audit-test/exception", null);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        await AssertNoRowsAsync("probe-user");
    }

    /// <summary>
    /// Supplies trusted identity headers consumed only by AuditTestAuthHandler.
    /// </summary>
    private static HttpClient CreateClient(
        AuditApiFactory factory, string subject, bool isOperator = false)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", subject);
        if (isOperator)
        {
            client.DefaultRequestHeaders.Add("X-Test-Operator", "true");
        }

        return client;
    }

    /// <summary>
    /// Posts form data with a forged owner that BookingsController ignores.
    /// Private values allow the success test to check audit payload exclusions.
    /// </summary>
    private Task<HttpResponseMessage> CreateBookingAsync(
        HttpClient client, int numberOfTravelers = 2) =>
        client.PostAsJsonAsync("/api/bookings", new
        {
            journeyId = _database.JourneyId,
            numberOfTravelers,
            contactEmail = "private@example.invalid",
            specialRequests = "private passenger note",
            userSubject = "untrusted-owner",
        });

    /// <summary>
    /// Checks committed state using a fresh independent admin connection.
    /// Neither application change tracking nor its transaction can mask rows.
    /// </summary>
    private async Task AssertNoRowsAsync(string subject)
    {
        await using var context = _database.CreateAdminContext();
        Assert.False(await context.Bookings.AnyAsync(
            row => row.UserSubject == subject));
        Assert.False(await context.AuditEvents.AnyAsync(
            row => row.UserSubject == subject));
    }
}
