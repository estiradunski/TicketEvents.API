using TicketEvents.Api.Contracts;
using TicketEvents.Api.Data;

namespace TicketEvents.Api.Services;

/// <summary>An event that passed validation, with type/status already parsed.</summary>
public record ValidatedTicketEvent(
    string EventId,
    string TicketId,
    TicketEventType Type,
    TicketStatus Status,
    string? CustomerId,
    string? Subject,
    DateTimeOffset OccurredAt);

public static class TicketEventValidator
{
    public static (ValidatedTicketEvent? Event, Dictionary<string, string[]> Errors) Validate(TicketEventRequest? r)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];

        if (r is null)
        {
            Add("body", "Request body is required.");
            return (null, errors);
        }

        if (string.IsNullOrWhiteSpace(r.EventId)) Add("eventId", "eventId is required.");
        if (string.IsNullOrWhiteSpace(r.TicketId)) Add("ticketId", "ticketId is required.");
        if (r.OccurredAt is null) Add("occurredAt", "occurredAt is required.");

        // Exact, case-sensitive match. Enum.TryParse would also accept numbers like "1".
        TicketEventType? type = r.Type switch
        {
            nameof(TicketEventType.Created) => TicketEventType.Created,
            nameof(TicketEventType.StatusChanged) => TicketEventType.StatusChanged,
            _ => null
        };
        if (type is null) Add("type", "type must be 'Created' or 'StatusChanged'.");

        TicketStatus? status = r.Status switch
        {
            nameof(TicketStatus.Open) => TicketStatus.Open,
            nameof(TicketStatus.InProgress) => TicketStatus.InProgress,
            nameof(TicketStatus.Resolved) => TicketStatus.Resolved,
            _ => null
        };
        if (r.Status is not null && status is null)
            Add("status", "status must be 'Open', 'InProgress' or 'Resolved'.");

        if (type == TicketEventType.Created)
        {
            // Created always opens the ticket. status may be omitted, but if sent it must be Open.
            if (string.IsNullOrWhiteSpace(r.CustomerId)) Add("customerId", "customerId is required for Created.");
            if (string.IsNullOrWhiteSpace(r.Subject)) Add("subject", "subject is required for Created.");
            if (status is not null && status != TicketStatus.Open && !errors.ContainsKey("status"))
                Add("status", "A Created event must have status 'Open'.");
            status ??= TicketStatus.Open;
        }
        else if (type == TicketEventType.StatusChanged && !errors.ContainsKey("status"))
        {
            if (status is not (TicketStatus.InProgress or TicketStatus.Resolved))
                Add("status", "A StatusChanged event must have status 'InProgress' or 'Resolved'.");
        }

        if (errors.Count > 0) return (null, errors);

        return (new ValidatedTicketEvent(
            r.EventId!.Trim(),
            r.TicketId!.Trim(),
            type!.Value,
            status!.Value,
            r.CustomerId?.Trim(),
            r.Subject?.Trim(),
            r.OccurredAt!.Value), errors);
    }
}
