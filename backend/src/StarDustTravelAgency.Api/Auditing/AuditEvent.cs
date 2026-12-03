// Defines an application audit record independent of business entity lifetime.
// ApplicationDbContext maps it into the protected audit schema via EF Core.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Preserves a completed operation's identity, action, and approved context.
/// AuditEventConfiguration maps it without business-table foreign keys.
/// The planned action filter will commit it with the business operation.
/// </summary>
public sealed class AuditEvent
{
    public Guid EventId { get; set; } = Guid.NewGuid();

    public DateTimeOffset OccurredAtUtc { get; set; }

    public string UserSubject { get; set; } = string.Empty;

    public string UserIssuer { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public AuditOperation Operation { get; set; }

    public string? ResourceId { get; set; }

    public string TraceId { get; set; } = string.Empty;

    public string Details { get; set; } = "{}";
}
