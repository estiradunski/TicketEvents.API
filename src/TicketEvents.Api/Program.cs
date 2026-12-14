using Microsoft.EntityFrameworkCore;
using TicketEvents.Api.Contracts;
using TicketEvents.Api.Data;
using TicketEvents.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Structured (JSON) logs, including scopes such as CorrelationId / EventId / TicketId.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

var connectionString = builder.Configuration.GetConnectionString("Default") ?? "Data Source=tickets.db";
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));
builder.Services.AddScoped<TicketEventProcessor>();
builder.Services.AddProblemDetails();

var app = builder.Build();

// Simple schema creation for the assignment. In production: EF Core migrations.
using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
}

// Correlation id: taken from the caller (X-Correlation-Id) or generated, returned in the response,
// and attached to every log line of the request, so one request can be followed across the logs.
app.Use(async (context, next) =>
{
    const string header = "X-Correlation-Id";
    var correlationId = context.Request.Headers[header].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId)) correlationId = Guid.NewGuid().ToString();
    context.Response.Headers[header] = correlationId;

    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Request");
    using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        await next();
    }
});

app.MapPost("/api/ticket-events", async (
    TicketEventRequest? request,
    TicketEventProcessor processor,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var (ev, errors) = TicketEventValidator.Validate(request);
    if (ev is null) return Results.ValidationProblem(errors);

    // Every log line inside this scope carries eventId and ticketId.
    using var _ = logger.BeginScope(new Dictionary<string, object>
    {
        ["EventId"] = ev.EventId,
        ["TicketId"] = ev.TicketId
    });

    var result = await processor.ProcessAsync(ev, ct);
    var body = new TicketEventResponse(ev.EventId, result.ToString());

    return result switch
    {
        ProcessResult.Applied or ProcessResult.Duplicate or ProcessResult.IgnoredStale => Results.Ok(body),
        ProcessResult.TicketNotFound => Results.Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity,
            title: $"Ticket '{ev.TicketId}' does not exist. A Created event must arrive first."),
        ProcessResult.TicketAlreadyExists => Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"Ticket '{ev.TicketId}' already exists."),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
});

app.MapGet("/api/tickets/{ticketId}", async (string ticketId, AppDbContext db, CancellationToken ct) =>
{
    var t = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.TicketId == ticketId, ct);
    return t is null
        ? Results.NotFound()
        : Results.Ok(new TicketResponse(t.TicketId, t.CustomerId, t.Subject, t.Status.ToString(), t.UpdatedAt));
});

app.Run();

// Lets the integration tests reference Program with WebApplicationFactory.
public partial class Program { }
