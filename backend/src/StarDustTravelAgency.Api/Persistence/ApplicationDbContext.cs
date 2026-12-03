using Microsoft.EntityFrameworkCore;
using StarDustTravelAgency.Api.Auditing;
using StarDustTravelAgency.Api.Domain.Entities;
using TravelRoute = StarDustTravelAgency.Api.Domain.Entities.Route;

// Defines the EF Core unit of work for business data and the audit schema.
// Program registers it; configuration classes supply both sets of mappings.
namespace StarDustTravelAgency.Api.Persistence;

/// <summary>
/// Exposes business and audit DbSets and loads their configuration classes.
/// Program registers it; ReferenceDataSeeder populates only business data.
/// </summary>
public sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options)
    : DbContext(options)
{
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<Destination> Destinations => Set<Destination>();

    public DbSet<Journey> Journeys => Set<Journey>();

    public DbSet<LaunchStation> LaunchStations => Set<LaunchStation>();

    public DbSet<TravelRoute> Routes => Set<TravelRoute>();

    public DbSet<Spaceship> Spaceships => Set<Spaceship>();

    public DbSet<WeeklySchedule> WeeklySchedules => Set<WeeklySchedule>();

    // Loads every entity mapping class from the API assembly into EF Core.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(ApplicationDbContext).Assembly);
    }
}
