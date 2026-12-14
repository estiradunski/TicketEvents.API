namespace TicketEvents.Api.Data;

public enum TicketStatus
{
    Open,
    InProgress,
    Resolved
}

public enum TicketEventType
{
    Created,
    StatusChanged
}

/// <summary>Current state of a ticket (what GET returns).</summary>
public class Ticket
{
    public string TicketId { get; set; } = null!;
    public string CustomerId { get; set; } = null!;
    public string Subject { get; set; } = null!;
    public TicketStatus Status { get; set; }

    /// <summary>occurredAt of the last event that was applied to this ticket.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One row per processed eventId. EventId is the primary key, so the database itself
/// rejects a second row with the same eventId (idempotency at the DB level).
/// </summary>
public class ProcessedEvent
{
    public string EventId { get; set; } = null!;
    public string TicketId { get; set; } = null!;
    public TicketEventType Type { get; set; }
    public TicketStatus Status { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }

    /// <summary>False when the event was recorded but not applied because it was older than the ticket state.</summary>
    public bool Applied { get; set; }
}
