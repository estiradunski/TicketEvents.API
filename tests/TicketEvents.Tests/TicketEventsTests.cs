using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TicketEvents.Api.Contracts;
using TicketEvents.Api.Data;

namespace TicketEvents.Tests;

public class TicketEventsTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly HttpClient _client;

    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-10-20T10:30:00Z");

    public TicketEventsTests() => _client = _app.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private static object Created(string eventId, string ticketId = "T-501", DateTimeOffset? at = null) => new
    {
        eventId,
        ticketId,
        customerId = "C-100",
        type = "Created",
        status = "Open",
        subject = "Customer cannot log in",
        occurredAt = at ?? T0
    };

    private static object StatusChanged(string eventId, string status, DateTimeOffset at, string ticketId = "T-501") => new
    {
        eventId,
        ticketId,
        type = "StatusChanged",
        status,
        occurredAt = at
    };

    private async Task<TicketEventResponse> PostOk(object body)
    {
        var res = await _client.PostAsJsonAsync("/api/ticket-events", body);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<TicketEventResponse>())!;
    }

    private async Task<TicketResponse> GetTicket(string ticketId = "T-501") =>
        (await _client.GetFromJsonAsync<TicketResponse>($"/api/tickets/{ticketId}"))!;

    // ---------- Idempotency (required test) ----------

    [Fact]
    public async Task Same_eventId_sent_twice_does_not_change_data_twice()
    {
        await PostOk(Created("evt-1"));
        await PostOk(StatusChanged("evt-2", "InProgress", T0.AddMinutes(10)));
        await PostOk(StatusChanged("evt-3", "Resolved", T0.AddMinutes(20)));

        // evt-2 arrives again after the ticket was already resolved.
        var retry = await PostOk(StatusChanged("evt-2", "InProgress", T0.AddMinutes(10)));

        Assert.Equal("Duplicate", retry.Result);

        var ticket = await GetTicket();
        Assert.Equal("Resolved", ticket.Status);              // not moved back to InProgress
        Assert.Equal(T0.AddMinutes(20), ticket.UpdatedAt);

        var processedCount = await _app.WithDbAsync(db => db.ProcessedEvents.CountAsync());
        Assert.Equal(3, processedCount);                       // evt-2 stored once
    }

    [Fact]
    public async Task Same_Created_event_sent_twice_returns_Duplicate_and_one_ticket()
    {
        var first = await PostOk(Created("evt-1"));
        var second = await PostOk(Created("evt-1"));

        Assert.Equal("Applied", first.Result);
        Assert.Equal("Duplicate", second.Result);
        Assert.Equal(1, await _app.WithDbAsync(db => db.Tickets.CountAsync()));
    }

    [Fact]
    public async Task Concurrent_requests_with_same_eventId_are_applied_once()
    {
        await PostOk(Created("evt-1"));

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => _client.PostAsJsonAsync("/api/ticket-events",
                StatusChanged("evt-2", "InProgress", T0.AddMinutes(5))));
        var responses = await Task.WhenAll(tasks);

        var results = new List<string>();
        foreach (var r in responses)
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            results.Add((await r.Content.ReadFromJsonAsync<TicketEventResponse>())!.Result);
        }

        Assert.Single(results, "Applied");
        Assert.Equal(9, results.Count(r => r == "Duplicate"));
        Assert.Equal(1, await _app.WithDbAsync(db => db.ProcessedEvents.CountAsync(p => p.EventId == "evt-2")));
    }

    [Fact]
    public async Task Database_rejects_a_second_row_with_the_same_eventId()
    {
        // Proves the duplicate protection exists in the schema itself, not only in application code.
        await PostOk(Created("evt-1"));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => _app.WithDbAsync(async db =>
        {
            db.ProcessedEvents.Add(new ProcessedEvent
            {
                EventId = "evt-1",
                TicketId = "T-501",
                Type = TicketEventType.Created,
                Status = TicketStatus.Open,
                OccurredAt = T0,
                ProcessedAt = DateTimeOffset.UtcNow,
                Applied = true
            });
            return await db.SaveChangesAsync();
        }));

        Assert.Contains("UNIQUE", ex.InnerException!.Message);
    }

    // ---------- Business rules ----------

    [Fact]
    public async Task Get_returns_current_state_of_ticket()
    {
        await PostOk(Created("evt-1"));
        await PostOk(StatusChanged("evt-2", "InProgress", T0.AddMinutes(10)));

        var ticket = await GetTicket();

        Assert.Equal("T-501", ticket.TicketId);
        Assert.Equal("C-100", ticket.CustomerId);
        Assert.Equal("Customer cannot log in", ticket.Subject);
        Assert.Equal("InProgress", ticket.Status);
        Assert.Equal(T0.AddMinutes(10), ticket.UpdatedAt);
    }

    [Fact]
    public async Task Older_status_event_arriving_late_does_not_overwrite_newer_state()
    {
        await PostOk(Created("evt-1"));
        await PostOk(StatusChanged("evt-3", "Resolved", T0.AddMinutes(20)));

        var late = await PostOk(StatusChanged("evt-2", "InProgress", T0.AddMinutes(10)));

        Assert.Equal("IgnoredStale", late.Result);
        Assert.Equal("Resolved", (await GetTicket()).Status);
    }

    [Fact]
    public async Task Get_unknown_ticket_returns_404()
    {
        var res = await _client.GetAsync("/api/tickets/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task StatusChanged_for_unknown_ticket_returns_422()
    {
        var res = await _client.PostAsJsonAsync("/api/ticket-events",
            StatusChanged("evt-9", "Resolved", T0, ticketId: "T-999"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    [Fact]
    public async Task Correlation_id_from_caller_is_returned_in_response()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/ticket-events")
        {
            Content = JsonContent.Create(Created("evt-1"))
        };
        request.Headers.Add("X-Correlation-Id", "corr-123");

        var res = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("corr-123", res.Headers.GetValues("X-Correlation-Id").Single());
    }

    // ---------- Validation ----------

    public static TheoryData<object, string> InvalidEvents => new()
    {
        { new { ticketId = "T-1", customerId = "C", type = "Created", subject = "s", occurredAt = T0 }, "eventId" },
        { new { eventId = "e", customerId = "C", type = "Created", subject = "s", occurredAt = T0 }, "ticketId" },
        { new { eventId = "e", ticketId = "T-1", customerId = "C", type = "Deleted", subject = "s", occurredAt = T0 }, "type" },
        { new { eventId = "e", ticketId = "T-1", type = "StatusChanged", status = "Closed", occurredAt = T0 }, "status" },
        { new { eventId = "e", ticketId = "T-1", type = "StatusChanged", status = "Open", occurredAt = T0 }, "status" },
        { new { eventId = "e", ticketId = "T-1", type = "StatusChanged", occurredAt = T0 }, "status" },
        { new { eventId = "e", ticketId = "T-1", type = "Created", subject = "s", occurredAt = T0 }, "customerId" },
        { new { eventId = "e", ticketId = "T-1", customerId = "C", type = "Created", occurredAt = T0 }, "subject" },
        { new { eventId = "e", ticketId = "T-1", customerId = "C", type = "Created", subject = "s" }, "occurredAt" },
    };

    [Theory]
    [MemberData(nameof(InvalidEvents))]
    public async Task Invalid_event_returns_400_and_saves_nothing(object body, string expectedField)
    {
        var res = await _client.PostAsJsonAsync("/api/ticket-events", body);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        // The response is a ValidationProblem: { "errors": { "<field>": [ "..." ] } }
        using var json = System.Text.Json.JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty(expectedField, out _),
            $"Expected a validation error for '{expectedField}'.");
        Assert.Equal(0, await _app.WithDbAsync(db => db.ProcessedEvents.CountAsync()));
    }

    [Fact]
    public async Task StatusChanged_without_subject_and_customerId_is_valid()
    {
        await PostOk(Created("evt-1"));
        var res = await PostOk(StatusChanged("evt-2", "Resolved", T0.AddMinutes(1)));
        Assert.Equal("Applied", res.Result);
    }
}
