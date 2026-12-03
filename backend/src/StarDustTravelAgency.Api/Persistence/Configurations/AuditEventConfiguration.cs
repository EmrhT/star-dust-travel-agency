using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StarDustTravelAgency.Api.Auditing;

// Maps AuditEvent to the per-application table in the protected audit schema.
// ApplicationDbContext discovers this mapping alongside business mappings.
namespace StarDustTravelAgency.Api.Persistence.Configurations;

/// <summary>
/// Stores audit identity and text payloads with only a primary-key index.
/// AuditEvent has no business foreign keys; later RBAC controls table access.
/// </summary>
public sealed class AuditEventConfiguration
    : IEntityTypeConfiguration<AuditEvent>
{
    /// <summary>
    /// Maps AuditEvent columns without generated values or payload indexes.
    /// ApplicationDbContext uses this model for migrations and persistence.
    /// </summary>
    public void Configure(EntityTypeBuilder<AuditEvent> builder)
    {
        builder.ToTable("star_dust_events", "audit");

        builder.HasKey(audit => audit.EventId);

        builder.Property(audit => audit.EventId)
            .HasColumnName("event_id")
            .ValueGeneratedNever();

        builder.Property(audit => audit.OccurredAtUtc)
            .HasColumnName("occurred_at_utc")
            .HasColumnType("timestamp with time zone");

        builder.Property(audit => audit.UserSubject)
            .HasColumnName("user_subject")
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(audit => audit.UserIssuer)
            .HasColumnName("user_issuer")
            .HasMaxLength(2048)
            .IsRequired();

        builder.Property(audit => audit.Action)
            .HasColumnName("action")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(audit => audit.Operation)
            .HasColumnName("operation")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(audit => audit.ResourceId)
            .HasColumnName("resource_id")
            .HasMaxLength(255);

        builder.Property(audit => audit.TraceId)
            .HasColumnName("trace_id")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(audit => audit.Details)
            .HasColumnName("details")
            .HasColumnType("text")
            .IsRequired();
    }
}
