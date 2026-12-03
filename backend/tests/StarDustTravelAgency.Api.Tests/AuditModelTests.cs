using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StarDustTravelAgency.Api.Auditing;
using StarDustTravelAgency.Api.Persistence;

// Checks the audit model without connecting to or modifying PostgreSQL.
// Guards schema isolation, insert-only compatibility, and minimal indexing.
namespace StarDustTravelAgency.Api.Tests;

/// <summary>
/// Verifies AuditEventConfiguration's isolation and storage boundaries.
/// ApplicationDbContext must keep the audit independent of business tables.
/// </summary>
public sealed class AuditModelTests
{
    /// <summary>
    /// Checks audit schema, text storage, key generation, and relationships.
    /// Uses ApplicationDbContext metadata without opening a connection.
    /// </summary>
    [Fact]
    public void Audit_model_has_only_its_key_and_no_business_dependencies()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=model_test;" +
                "Username=test;Password=test")
            .Options;

        using var context = new ApplicationDbContext(options);
        var entity = context.Model.FindEntityType(typeof(AuditEvent));

        Assert.NotNull(entity);
        Assert.Equal("audit", entity.GetSchema());
        Assert.Equal("star_dust_events", entity.GetTableName());
        Assert.Empty(entity.GetIndexes());
        Assert.Empty(entity.GetForeignKeys());
        Assert.Empty(entity.GetReferencingForeignKeys());

        var key = entity.FindPrimaryKey();
        Assert.NotNull(key);
        var keyProperty = Assert.Single(key.Properties);
        Assert.Equal(nameof(AuditEvent.EventId), keyProperty.Name);
        Assert.Equal(ValueGenerated.Never, keyProperty.ValueGenerated);
        Assert.All(
            entity.GetProperties(),
            property => Assert.Equal(
                ValueGenerated.Never,
                property.ValueGenerated));

        var details = entity.FindProperty(nameof(AuditEvent.Details));
        Assert.NotNull(details);
        Assert.Equal("text", details.GetColumnType());
        Assert.False(details.IsNullable);
        Assert.Null(details.GetMaxLength());

        var operation = entity.FindProperty(nameof(AuditEvent.Operation));
        Assert.NotNull(operation);
        var converter = operation.GetTypeMapping().Converter;
        Assert.NotNull(converter);
        Assert.Equal("Read", converter.ConvertToProvider(AuditOperation.Read));
    }
}
