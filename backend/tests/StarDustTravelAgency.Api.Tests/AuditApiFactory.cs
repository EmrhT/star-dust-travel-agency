using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StarDustTravelAgency.Api.Auditing;
using StarDustTravelAgency.Api.Domain.Entities;
using StarDustTravelAgency.Api.Persistence;

// Hosts the real Program pipeline against an isolated PostgreSQL runtime login.
// Test-only authentication and probe actions never enter the API assembly.
namespace StarDustTravelAgency.Api.Tests;

/// <summary>
/// Exercises TransactionalAuditFilter through actual HTTP controller execution.
/// AuditDatabaseFixture supplies the isolated restricted connection string.
/// </summary>
public sealed class AuditApiFactory(
    string connectionString,
    bool enabled = true) : WebApplicationFactory<Program>
{
    /// <summary>
    /// Configures Program's database, audit switch, and test authentication.
    /// Adds failure probes solely to this test host's controller collection.
    /// </summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", connectionString);
        builder.UseSetting("Audit:Enabled", enabled.ToString());
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = "AuditTest";
                options.DefaultChallengeScheme = "AuditTest";
                options.DefaultForbidScheme = "AuditTest";
            })
                .AddScheme<AuthenticationSchemeOptions, AuditTestAuthHandler>(
                    "AuditTest", _ => { });
            services.AddControllers()
                .AddApplicationPart(typeof(AuditProbeController).Assembly);
        });
    }
}

/// <summary>
/// Creates trusted test claims without contacting Keycloak or issuing JWTs.
/// AuditApiFactory installs it only in its in-memory authentication scheme.
/// </summary>
public sealed class AuditTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(
        options, logger, encoder)
{
    /// <summary>
    /// Maps test headers to identity and the optional journey-operator role.
    /// Production still uses Program's real Keycloak JWT validation handler.
    /// </summary>
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var subject = Request.Headers["X-Test-User"].ToString();
        if (string.IsNullOrEmpty(subject))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new("sub", subject),
            new("iss", "https://audit-test.invalid/realms/test"),
        };
        if (Request.Headers["X-Test-Operator"] == "true")
        {
            claims.Add(new Claim(ClaimTypes.Role, "journey-operator"));
        }

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(principal, Scheme.Name)));
    }
}

/// <summary>
/// Saves a Booking before rejection, an exception, or missing audit details.
/// AuditIntegrationTests prove the filter rolls back these service writes.
/// </summary>
[ApiController]
[Route("audit-test")]
public sealed class AuditProbeController(ApplicationDbContext context)
    : ControllerBase
{
    /// <summary>
    /// Omits audit metadata so TransactionalAuditFilter must reject execution.
    /// </summary>
    [HttpGet("missing-metadata")]
    public IActionResult MissingMetadata() => Ok(new { Unexpected = true });

    /// <summary>
    /// Saves a Booking then exercises non-success and missing-context paths.
    /// TransactionalAuditFilter must roll back despite SaveChangesAsync.
    /// </summary>
    [HttpPost("{outcome}")]
    [AuditAction("audit.test.probe", AuditOperation.Create)]
    public async Task<IActionResult> Probe(string outcome)
    {
        var journeyId = await context.Journeys.Select(journey => journey.Id)
            .FirstAsync();
        context.Bookings.Add(new Booking
        {
            Id = Guid.NewGuid(),
            JourneyId = journeyId,
            UserSubject = User.FindFirst("sub")!.Value,
            NumberOfTravelers = 1,
            ContactEmail = "probe@example.invalid",
            BookedAtUtc = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        return outcome switch
        {
            "reject" => Conflict(),
            "exception" => throw new InvalidOperationException("Test failure"),
            _ => Ok(new { SavedWithoutAuditDetails = true }),
        };
    }
}
