// Names business operations persisted by AuditEventConfiguration as strings.
// Endpoint audit metadata will select these independently of HTTP verbs.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Classifies completed business reads and writes stored in AuditEvent.
/// AuditEventConfiguration converts these values to readable database text.
/// </summary>
public enum AuditOperation
{
    Read,
    Create,
    Update,
    Delete,
}
