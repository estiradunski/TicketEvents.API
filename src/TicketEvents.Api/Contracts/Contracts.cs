namespace TicketEvents.Api.Contracts;

/// <summary>
/// Incoming event. type/status are strings on purpose, so invalid values return a clear
/// validation error instead of a generic JSON binding failure.
/// </summary>
public record TicketEventRequest(
    string? EventId,
    string? TicketId,
    string? CustomerId,
    string? Type,
    string? Status,
    string? Subject,
    DateTimeOffset? OccurredAt);

public record TicketResponse(
    string TicketId,
    string CustomerId,
    string Subject,
    string Status,
    DateTimeOffset UpdatedAt);

public record TicketEventResponse(string EventId, string Result);
