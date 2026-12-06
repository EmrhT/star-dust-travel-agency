using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using StarDustTravelAgency.Api.Auditing;

// Guards audit coverage using the controller descriptors built by Program.
// UnavailablePostgresApiFactory starts MVC without querying the database.
namespace StarDustTravelAgency.Api.Tests;

/// <summary>
/// Prevents new controller actions from silently bypassing audit metadata.
/// TransactionalAuditFilter additionally rejects missing metadata at runtime.
/// </summary>
public sealed class AuditCoverageTests
    : IClassFixture<UnavailablePostgresApiFactory>
{
    private readonly UnavailablePostgresApiFactory _factory;

    /// <summary>
    /// Shares the database-independent Program host with existing API tests.
    /// </summary>
    public AuditCoverageTests(UnavailablePostgresApiFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// Requires AuditActionAttribute on every registered controller action.
    /// </summary>
    [Fact]
    public void Every_controller_action_has_a_unique_audit_name()
    {
        var actions = _factory.Services
            .GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .ToArray();

        Assert.NotEmpty(actions);
        var names = actions.Select(action =>
            Assert.Single(action.EndpointMetadata
                .OfType<AuditActionAttribute>()).Action).ToArray();

        Assert.All(names,
            name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.Equal(names.Length, names.Distinct().Count());
    }
}
