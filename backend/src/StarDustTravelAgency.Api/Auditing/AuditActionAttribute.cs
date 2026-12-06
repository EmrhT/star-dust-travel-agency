// Supplies explicit action metadata to TransactionalAuditFilter.
// Controller annotations and coverage tests keep protected APIs auditable.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Names a controller's business operation without deriving it from HTTP verbs.
/// TransactionalAuditFilter requires this metadata when auditing is enabled.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class AuditActionAttribute(
    string action,
    AuditOperation operation) : Attribute
{
    public string Action { get; } = action;

    public AuditOperation Operation { get; } = operation;
}
