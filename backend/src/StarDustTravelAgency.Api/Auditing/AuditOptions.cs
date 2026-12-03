// Declares the audit switch bound from appsettings.json by Program.
// The later audit filter will sample it once per business request.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Holds configuration for the planned transactional audit boundary.
/// Program binds this section; persistence alone does not enforce auditing.
/// </summary>
public sealed class AuditOptions
{
    public const string SectionName = "Audit";

    public bool Enabled { get; set; }
}
