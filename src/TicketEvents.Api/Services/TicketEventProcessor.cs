using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TicketEvents.Api.Data;

namespace TicketEvents.Api.Services;

public enum ProcessResult
{
    /// <summary>Event was recorded and the ticket state changed.</summary>
    Applied,
    /// <summary>This eventId was already processed. Nothing changed.</summary>
    Duplicate,
    /// <summary>Event recorded, but it is older than the ticket's last update, so the state was not changed.</summary>
    IgnoredStale,
    /// <summary>StatusChanged arrived for a ticket that does not exist.</summary>
    TicketNotFound,
    /// <summary>Created arrived (with a new eventId) for a ticket that already exists.</summary>
    TicketAlreadyExists
}

public class TicketEventProcessor(AppDbContext db, ILogger<TicketEventProcessor> logger)
{
    public async Task<ProcessResult> ProcessAsync(ValidatedTicketEvent ev, CancellationToken ct = default)
    {
        // One transaction: recording the eventId and changing the ticket succeed or fail together.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Checked first, inside the transaction, so a resent Created returns Duplicate and not "already exists".
        // This check is not the guarantee: the primary key on ProcessedEvents.EventId is (see catch below).
        if (await db.ProcessedEvents.AsNoTracking().AnyAsync(p => p.EventId == ev.EventId, ct))
        {
            logger.LogInformation("Duplicate event, skipped");
            return ProcessResult.Duplicate;
        }

        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.TicketId == ev.TicketId, ct);
        ProcessResult result;

        if (ev.Type == TicketEventType.Created)
        {
            if (ticket is not null) return ProcessResult.TicketAlreadyExists;

            db.Tickets.Add(new Ticket
            {
                TicketId = ev.TicketId,
                CustomerId = ev.CustomerId!,
                Subject = ev.Subject!,
                Status = TicketStatus.Open,
                UpdatedAt = ev.OccurredAt
            });
            result = ProcessResult.Applied;
        }
        else
        {
            if (ticket is null) return ProcessResult.TicketNotFound;

            // Out-of-order protection: an older event must not overwrite a newer state.
            if (ev.OccurredAt < ticket.UpdatedAt)
            {
                result = ProcessResult.IgnoredStale;
            }
            else
            {
                ticket.Status = ev.Status;
                ticket.UpdatedAt = ev.OccurredAt;
                result = ProcessResult.Applied;
            }
        }

        db.ProcessedEvents.Add(new ProcessedEvent
        {
            EventId = ev.EventId,
            TicketId = ev.TicketId,
            Type = ev.Type,
            Status = ev.Status,
            OccurredAt = ev.OccurredAt,
            ProcessedAt = DateTimeOffset.UtcNow,
            Applied = result == ProcessResult.Applied
        });

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Event processed with result {Result}", result);
            return result;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Another request with the same eventId (or a Created for the same ticket) committed first.
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();

            if (await db.ProcessedEvents.AsNoTracking().AnyAsync(p => p.EventId == ev.EventId, ct))
            {
                logger.LogInformation("Duplicate event detected by database constraint");
                return ProcessResult.Duplicate;
            }

            logger.LogWarning("Ticket already created by a concurrent event");
            return ProcessResult.TicketAlreadyExists;
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqliteException
        {
            // SQLITE_CONSTRAINT_PRIMARYKEY = 1555, SQLITE_CONSTRAINT_UNIQUE = 2067
            SqliteExtendedErrorCode: 1555 or 2067
        };
}
