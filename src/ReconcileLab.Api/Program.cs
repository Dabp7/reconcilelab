using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ReconcileLab.Domain;
using ReconcileLab.Infrastructure;

var builder = WebApplication.CreateBuilder(args.Where(x => x is not ("--migrate" or "--migrate-only")).ToArray());
builder.Services.AddLab(builder.Configuration);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (ArgumentException ex) { await Error(context, 400, "invalid_request", ex.Message); }
    catch (BadHttpRequestException) { await Error(context, 400, "invalid_json", "JSON inválido."); }
    catch (Exception ex) when (ex is NpgsqlException or DbUpdateException)
    { app.Logger.LogError(ex, "Database failure {CorrelationId}", context.TraceIdentifier); await Error(context, 503, "database_unavailable", "Base de datos no disponible. Reintentá más tarde."); }
    catch (Exception ex)
    { app.Logger.LogError(ex, "Request failure {CorrelationId}", context.TraceIdentifier); await Error(context, 500, "internal_error", "No se pudo completar la solicitud."); }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapOpenApi();
app.MapGet("/health", async (LabDb db) => await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok", mode = "simulation" }) : Results.StatusCode(503));
app.MapGet("/api/scenarios", () => OperationRules.Scenarios);
app.MapPost("/simulator/scenarios", (ScenarioInput input) => OperationRules.Scenarios.Contains(input.Name) ? Results.Ok(new { scenario = input.Name, instruction = "Incluí scenario en la próxima operación; no existe estado global entre sesiones." }) : Results.BadRequest(new { code = "invalid_scenario", message = "Escenario no admitido." }));
app.MapPost("/api/operations", async (CreateInput input, HttpContext context, LabDb db) =>
{
    var actor = Actor(context);
    var key = context.Request.Headers["Idempotency-Key"].ToString();
    if (key.Length is < 1 or > 128) throw new ArgumentException("Idempotency-Key requerido (1 a 128 caracteres).");
    var currency = input.Currency?.ToUpperInvariant() ?? "";
    var reference = input.Reference?.Trim() ?? "";
    var scenario = input.Scenario ?? "accept_then_timeout";
    OperationRules.Validate(input.AmountMinor, currency, reference);
    if (!OperationRules.Scenarios.Contains(scenario)) throw new ArgumentException("Escenario no admitido.");
    var hash = OperationRules.Hash(input.AmountMinor, currency, reference, scenario);
    await using var tx = await db.Database.BeginTransactionAsync();
    // Transaction-scoped advisory lock serializes equal HTTP keys across API processes.
    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({actor + ":" + key}))");
    var existing = await db.Operations.SingleOrDefaultAsync(x => x.ActorId == actor && x.ClientKey == key);
    if (existing is not null)
        return existing.RequestHash == hash ? Results.Accepted($"/api/operations/{existing.Id}", new { operationId = existing.Id, existing.State, replay = true }) : Results.Conflict(new { code = "idempotency_conflict", message = "La clave ya identifica otro contenido.", correlationId = context.TraceIdentifier });
    var op = new Operation { ActorId = actor, ClientKey = key, RequestHash = hash, AmountMinor = input.AmountMinor, Currency = currency, Reference = reference, Scenario = scenario };
    db.Operations.Add(op);
    db.Outbox.Add(new OutboxJob { OperationId = op.Id });
    db.AuditEvents.Add(new AuditEvent { OperationId = op.Id, PreviousState = "", NextState = "created", Evidence = "operation_and_outbox_committed" });
    await db.SaveChangesAsync();
    await tx.CommitAsync();
    return Results.Accepted($"/api/operations/{op.Id}", new { operationId = op.Id, op.State, replay = false });
});
app.MapGet("/api/operations", async (HttpContext context, LabDb db, int? limit) =>
{
    var actor = Actor(context);
    return Results.Ok(await db.Operations.AsNoTracking().Where(x => x.ActorId == actor).OrderByDescending(x => x.CreatedAt).Take(Math.Clamp(limit ?? 50, 1, 100)).Select(x => new { x.Id, x.AmountMinor, x.Currency, x.Reference, x.Scenario, x.State, x.Version, x.CreatedAt }).ToListAsync());
});
app.MapGet("/api/operations/{id:guid}", async (Guid id, HttpContext context, LabDb db) =>
{
    var actor = Actor(context);
    var op = await db.Operations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ActorId == actor);
    if (op is null) return Results.NotFound();
    return Results.Ok(new { operation = new { op.Id, op.AmountMinor, op.Currency, op.Reference, op.Scenario, op.State, op.Version, op.CreatedAt }, timeline = await db.AuditEvents.AsNoTracking().Where(x => x.OperationId == id).OrderBy(x => x.At).ToListAsync(), attempts = await db.Attempts.AsNoTracking().Where(x => x.OperationId == id).OrderBy(x => x.StartedAt).ToListAsync() });
});
app.MapPost("/api/operations/{id:guid}/reconcile", async (Guid id, HttpContext context, LabDb db) =>
{
    var actor = Actor(context);
    await using var tx = await db.Database.BeginTransactionAsync();
    var op = (await db.Operations.FromSqlInterpolated($"SELECT * FROM operations WHERE \"Id\"={id} AND \"ActorId\"={actor} FOR UPDATE").ToListAsync()).SingleOrDefault();
    if (op is null) return Results.NotFound();
    if (OperationRules.Terminal.Contains(op.State)) return Results.Conflict(new { code = "terminal_state", message = "La operación ya está en un estado terminal.", correlationId = context.TraceIdentifier });
    var active = await db.Outbox.SingleOrDefaultAsync(x => x.OperationId == id && x.ProcessedAt == null);
    if (active is null) db.Outbox.Add(new OutboxJob { OperationId = id, Kind = "reconcile" });
    else if (active.LeaseOwner is null) active.AvailableAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(); await tx.CommitAsync();
    return Results.Accepted($"/api/operations/{id}", new { operationId = id, op.State });
});
app.MapPost("/api/operations/{id:guid}/events", async (Guid id, CallbackInput input, HttpContext context, LabDb db) =>
{
    var actor = Actor(context);
    await using var tx = await db.Database.BeginTransactionAsync();
    var op = (await db.Operations.FromSqlInterpolated($"SELECT * FROM operations WHERE \"Id\"={id} AND \"ActorId\"={actor} FOR UPDATE").ToListAsync()).SingleOrDefault();
    if (op is null) return Results.NotFound();
    if (input.EventId == Guid.Empty) throw new ArgumentException("EventId requerido.");
    if (await db.ProviderEvents.AnyAsync(x => x.Id == input.EventId)) return Results.Ok(new { duplicate = true });
    db.ProviderEvents.Add(new ProviderEvent { Id = input.EventId, OperationId = id });
    db.AuditEvents.Add(new AuditEvent { OperationId = id, PreviousState = op.State, NextState = op.State, Evidence = "provider_event_received_lookup_required" });
    if (!OperationRules.Terminal.Contains(op.State) && !await db.Outbox.AnyAsync(x => x.OperationId == id && x.ProcessedAt == null)) db.Outbox.Add(new OutboxJob { OperationId = id, Kind = "reconcile" });
    await db.SaveChangesAsync(); await tx.CommitAsync();
    return Results.Accepted(value: new { duplicate = false });
});
app.MapGet("/api/operations/{id:guid}/export", async (Guid id, HttpContext context, LabDb db) =>
{
    var actor = Actor(context);
    var op = await db.Operations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ActorId == actor);
    if (op is null) return Results.NotFound();
    var data = new { mode = "simulation", operation = new { op.Id, op.AmountMinor, op.Currency, op.Reference, op.Scenario, op.State }, timeline = await db.AuditEvents.AsNoTracking().Where(x => x.OperationId == id).OrderBy(x => x.At).ToListAsync(), attempts = await db.Attempts.AsNoTracking().Where(x => x.OperationId == id).ToListAsync() };
    return Results.File(JsonSerializer.SerializeToUtf8Bytes(data, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), "application/json", $"simulation-{id}.json");
});
if (args.Contains("--migrate"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<LabDb>().Database.MigrateAsync();
    if (args.Contains("--migrate-only")) return;
}
app.MapFallbackToFile("index.html");
await app.RunAsync();

static string Actor(HttpContext context)
{
    var actor = context.Request.Headers["X-Demo-Actor"].FirstOrDefault() ?? "demo";
    if (actor.Length is < 1 or > 64 || actor.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw new ArgumentException("Actor de demo inválido.");
    return actor;
}
static Task Error(HttpContext context, int status, string code, string message) => Results.Problem(statusCode: status, title: message, extensions: new Dictionary<string, object?> { ["code"] = code, ["message"] = message, ["correlationId"] = context.TraceIdentifier }).ExecuteAsync(context);
record CreateInput(long AmountMinor, string? Currency, string? Reference, string? Scenario);
record ScenarioInput(string Name);
record CallbackInput(Guid EventId);
