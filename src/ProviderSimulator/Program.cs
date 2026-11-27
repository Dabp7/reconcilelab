using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReconcileLab.Domain;

var builder = WebApplication.CreateBuilder(args.Where(x => x is not ("--migrate" or "--migrate-only")).ToArray());
builder.Services.AddDbContext<ProviderDb>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("ProviderDatabase") ?? "Host=localhost;Port=55432;Database=reconcile_provider;Username=demo;Password=demo"));
var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (ArgumentException ex) { await Results.Problem(statusCode: 400, title: ex.Message).ExecuteAsync(context); }
    catch (Exception ex) { app.Logger.LogError(ex, "Provider request failed"); if (!context.RequestAborted.IsCancellationRequested) await Results.Problem(statusCode: 500, title: "Simulator error").ExecuteAsync(context); }
});
app.MapGet("/health", async (ProviderDb db) => await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok", mode = "simulation" }) : Results.StatusCode(503));
app.MapPost("/simulator/scenarios", async (ScenarioInput input, HttpContext context, ProviderDb db) =>
{
    if (!OperationRules.Scenarios.Contains(input.Name)) throw new ArgumentException("Escenario inválido.");
    var session = context.Request.Headers["X-Demo-Session"].FirstOrDefault() ?? "demo";
    if (session.Length is < 1 or > 64) throw new ArgumentException("Sesión inválida.");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO simulator_sessions (\"Id\", \"Scenario\") VALUES ({session},{input.Name}) ON CONFLICT (\"Id\") DO UPDATE SET \"Scenario\"=EXCLUDED.\"Scenario\"");
    return Results.Ok(new { scenario = input.Name, session });
});
app.MapPost("/provider/submit", async (SubmitInput input, HttpContext context, ProviderDb db) =>
{
    OperationRules.Validate(input.AmountMinor, input.Currency, input.Reference);
    if (input.ProviderKey == Guid.Empty) throw new ArgumentException("providerKey requerido.");
    var scenario = input.Scenario;
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({input.ProviderKey.ToString()}))");
    var row = await db.Records.SingleOrDefaultAsync(x => x.Id == input.ProviderKey);
    if (row is null)
    {
        if (scenario is null)
        {
            var session = context.Request.Headers["X-Demo-Session"].FirstOrDefault() ?? "demo";
            var configured = await db.Sessions.SingleOrDefaultAsync(x => x.Id == session);
            scenario = configured?.Scenario ?? "accept";
            if (configured is not null) { db.Sessions.Remove(configured); }
        }
        if (!OperationRules.Scenarios.Contains(scenario)) throw new ArgumentException("Escenario inválido.");
        row = new ProviderRecord { Id = input.ProviderKey, RequestHash = OperationRules.Hash(input.AmountMinor, input.Currency, input.Reference, scenario), Scenario = scenario, Reference = input.Reference, State = scenario == "reject" ? "rejected" : scenario == "transient_error" ? "not_found" : "accepted", EffectCount = scenario is "reject" or "transient_error" ? 0 : 1, SubmitCount = 1 };
        db.Records.Add(row);
    }
    else
    {
        if (row.RequestHash != OperationRules.Hash(input.AmountMinor, input.Currency, input.Reference, row.Scenario)) return Results.Conflict(new { state = "payload_mismatch" });
        row.SubmitCount++;
        if (row.Scenario == "no_idempotency") row.EffectCount++;
        if (row.State == "not_found") { row.State = "accepted"; row.EffectCount = 1; }
    }
    await db.SaveChangesAsync(); await tx.CommitAsync();
    if (row.Scenario == "transient_error" && row.SubmitCount == 1) return Results.StatusCode(503);
    if (row.Scenario is "accept_then_timeout" or "delayed_lookup" or "no_idempotency" && row.SubmitCount == 1)
    {
        // Commit the effect before severing HTTP: this is the failure under investigation.
        await Task.Delay(250, CancellationToken.None);
        context.Abort();
        return Results.Empty;
    }
    return row.State == "rejected" ? Results.UnprocessableEntity(new { state = "rejected", conclusive = true, idempotent = true, row.EffectCount }) : Results.Ok(new { row.State, conclusive = true, idempotent = row.Scenario != "no_idempotency", row.EffectCount });
});
app.MapGet("/provider/operations/{id:guid}", async (Guid id, ProviderDb db) =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var row = (await db.Records.FromSqlInterpolated($"SELECT * FROM provider_records WHERE \"Id\"={id} FOR UPDATE").ToListAsync()).SingleOrDefault();
    if (row is null) return Results.Ok(new { state = "not_found", conclusive = true, idempotent = true, effectCount = 0 });
    row.LookupCount++;
    await db.SaveChangesAsync(); await tx.CommitAsync();
    var stale = row.Scenario == "delayed_lookup" && row.LookupCount <= 2;
    return Results.Ok(new { state = stale ? "unknown" : row.State, conclusive = !stale, idempotent = row.Scenario != "no_idempotency", row.EffectCount, row.SubmitCount, row.LookupCount });
});
app.MapGet("/provider/records", async (ProviderDb db) => await db.Records.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id, x.Reference, x.Scenario, x.State, x.EffectCount, x.SubmitCount, x.LookupCount }).ToListAsync());
if (args.Contains("--migrate"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<ProviderDb>().Database.MigrateAsync();
    if (args.Contains("--migrate-only")) return;
}
await app.RunAsync();

public sealed class ProviderRecord
{
    public Guid Id { get; set; }
    public string RequestHash { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string State { get; set; } = "";
    public int EffectCount { get; set; }
    public int SubmitCount { get; set; }
    public int LookupCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class SimulatorSession
{
    public string Id { get; set; } = "";
    public string Scenario { get; set; } = "accept";
}
public sealed class ProviderDb(DbContextOptions<ProviderDb> options) : DbContext(options)
{
    public DbSet<ProviderRecord> Records => Set<ProviderRecord>();
    public DbSet<SimulatorSession> Sessions => Set<SimulatorSession>();
    protected override void OnModelCreating(ModelBuilder model) { model.Entity<ProviderRecord>().ToTable("provider_records"); model.Entity<SimulatorSession>().ToTable("simulator_sessions"); }
}
record SubmitInput(Guid ProviderKey, long AmountMinor, string Currency, string Reference, string? Scenario);
record ScenarioInput(string Name);
