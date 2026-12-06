// Declares the audit switch bound from appsettings.json by Program.
// TransactionalAuditFilter samples it once per business request.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Holds configuration for TransactionalAuditFilter's transaction boundary.
/// Program binds this section; disabled requests bypass audit persistence.
/// </summary>
public sealed class AuditOptions
{
    public const string SectionName = "Audit";

    public bool Enabled { get; set; }
}
