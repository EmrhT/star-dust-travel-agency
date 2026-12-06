using System.Text.Json;

// Collects allowlisted details shared by controllers and BookingService.
// TransactionalAuditFilter enables collection and persists it in AuditEvent.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Holds one request's resource identifier and serialized business context.
/// Program scopes it so the filter, controller, and service share one instance.
/// </summary>
public sealed class AuditContext
{
    public bool Enabled { get; internal set; }

    public string? ResourceId { get; private set; }

    public string? Details { get; private set; }

    /// <summary>
    /// Serializes explicitly selected context for TransactionalAuditFilter.
    /// Disabled requests skip serialization and produce no AuditEvent.
    /// </summary>
    public void Capture(object details, string? resourceId = null)
    {
        if (!Enabled)
        {
            return;
        }

        ResourceId = resourceId;
        Details = JsonSerializer.Serialize(details, JsonSerializerOptions.Web);
    }
}
