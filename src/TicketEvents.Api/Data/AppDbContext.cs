using Microsoft.EntityFrameworkCore;

namespace TicketEvents.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Ticket>(e =>
        {
            e.HasKey(t => t.TicketId);
            e.Property(t => t.CustomerId).IsRequired();
            e.Property(t => t.Subject).IsRequired();
            e.Property(t => t.Status).HasConversion<string>();
            e.HasIndex(t => t.CustomerId);
        });

        b.Entity<ProcessedEvent>(e =>
        {
            // Primary key on EventId = unique constraint enforced by the database.
            e.HasKey(p => p.EventId);
            e.Property(p => p.Type).HasConversion<string>();
            e.Property(p => p.Status).HasConversion<string>();
            e.HasIndex(p => p.TicketId);
        });
    }
}
