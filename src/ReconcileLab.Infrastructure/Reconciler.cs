using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ReconcileLab.Domain;

namespace ReconcileLab.Infrastructure;

public static class Registration
{
    public static IServiceCollection AddLab(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<LabDb>(options => options.UseNpgsql(config.GetConnectionString("Database") ?? "Host=localhost;Port=55432;Database=reconcilelab;Username=demo;Password=demo"));
        services.AddHttpClient("provider", client =>
        {
            client.BaseAddress = new Uri(config["Provider:BaseUrl"] ?? "http://localhost:5081");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Provider:TimeoutSeconds", 10), 1, 60));
        });
        services.AddScoped<Reconciler>();
        return services;
    }
}

public sealed class Reconciler(LabDb db, IHttpClientFactory clients, IConfiguration configuration)
{
    private readonly int maxAttempts = Math.Clamp(configuration.GetValue("Worker:MaxAttempts", 8), 1, 50);
    private readonly int leaseSeconds = Math.Clamp(configuration.GetValue("Worker:LeaseSeconds", 30), 15, 120);

    public async Task<bool> RunOnce(CancellationToken token = default)
    {
        // A database-side timestamp and row locking coordinate multiple processes.
        var lease = Guid.NewGuid();
        await using (var claim = await db.Database.BeginTransactionAsync(token))
        {
            var jobs = await db.Outbox.FromSqlRaw("""
                SELECT * FROM outbox WHERE "ProcessedAt" IS NULL AND "AvailableAt" <= now()
                  AND ("LeaseUntil" IS NULL OR "LeaseUntil" < now())
                ORDER BY "AvailableAt", "Id" FOR UPDATE SKIP LOCKED LIMIT 1
                """).ToListAsync(token);
            var job = jobs.FirstOrDefault();
            if (job is null) return false;
            job.LeaseOwner = lease;
            job.LeaseUntil = DateTimeOffset.UtcNow.AddSeconds(leaseSeconds);
            job.Attempts++;
            await db.SaveChangesAsync(token);
            await claim.CommitAsync(token);
            db.ChangeTracker.Clear();
            await Process(job.Id, lease, token);
        }
        return true;
    }

    private async Task Process(Guid jobId, Guid lease, CancellationToken token)
    {
        var job = await db.Outbox.AsNoTracking().SingleAsync(x => x.Id == jobId, token);
        var op = await db.Operations.AsNoTracking().SingleAsync(x => x.Id == job.OperationId, token);
        var result = "already_terminal";
        var next = op.State;
        if (!OperationRules.Terminal.Contains(op.State))
        {
            // Mark submitting durably before HTTP. A crash after this point requires lookup.
            if (op.State == "created")
            {
                await using var mark = await db.Database.BeginTransactionAsync(token);
                var current = await LockOperation(op.Id, token);
                db.Transition(current, "submitting", "submit_intent_persisted");
                await db.SaveChangesAsync(token);
                await mark.CommitAsync(token);
                db.ChangeTracker.Clear();
                op.State = "submitting";
            }
            var shouldLookup = job.Kind == "reconcile" || job.Attempts > 1;
            try
            {
                var client = clients.CreateClient("provider");
                if (shouldLookup)
                {
                    var lookup = await client.GetFromJsonAsync<ProviderResult>($"/provider/operations/{op.Id}", token) ?? throw new JsonException();
                    result = $"lookup_{lookup.State}";
                    next = lookup.State switch { "accepted" => "accepted", "rejected" => "rejected", _ => "uncertain" };
                    if (lookup.State == "not_found" && lookup.Conclusive && lookup.Idempotent && op.Scenario != "no_idempotency")
                        (next, result) = await Submit(client, op, token);
                    else if (!lookup.Idempotent && lookup.State is not ("accepted" or "rejected"))
                        next = "manual_review";
                }
                else (next, result) = await Submit(client, op, token);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                if (token.IsCancellationRequested) throw;
                next = op.Scenario == "no_idempotency" ? "manual_review" : "uncertain";
                result = "provider_response_uncertain";
            }
            if (next == "uncertain" && job.Attempts >= maxAttempts) { next = "manual_review"; result += "_attempt_limit"; }
            // Explicit demo fault injection: crash after HTTP, before saving its local outcome.
            if (configuration.GetValue("Worker:CrashAfterProvider", false)) Environment.Exit(70);
        }

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var lockedJobs = await db.Outbox.FromSqlInterpolated($"SELECT * FROM outbox WHERE \"Id\"={jobId} FOR UPDATE").ToListAsync(token);
        var locked = lockedJobs.Single();
        // Fencing: an old worker cannot complete a job after another worker reclaimed it.
        if (locked.LeaseOwner != lease || locked.LeaseUntil < DateTimeOffset.UtcNow) return;
        var currentOp = await LockOperation(op.Id, token);
        db.Attempts.Add(new Attempt { OperationId = op.Id, CorrelationId = lease.ToString(), ResultCode = result });
        if (!OperationRules.Terminal.Contains(currentOp.State)) db.Transition(currentOp, next, result);
        if (OperationRules.Terminal.Contains(currentOp.State)) locked.ProcessedAt = DateTimeOffset.UtcNow;
        else { locked.Kind = "reconcile"; locked.AvailableAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(30, Math.Pow(2, Math.Min(locked.Attempts, 4)))); }
        locked.LeaseOwner = null;
        locked.LeaseUntil = null;
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        db.ChangeTracker.Clear();
    }

    private async Task<Operation> LockOperation(Guid id, CancellationToken token) => (await db.Operations.FromSqlInterpolated($"SELECT * FROM operations WHERE \"Id\"={id} FOR UPDATE").ToListAsync(token)).Single();

    private static async Task<(string State, string Result)> Submit(HttpClient client, Operation op, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync("/provider/submit", new { providerKey = op.Id, op.AmountMinor, op.Currency, op.Reference, op.Scenario }, token);
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity) return ("rejected", "provider_invalid_request");
        response.EnsureSuccessStatusCode();
        var value = await response.Content.ReadFromJsonAsync<ProviderResult>(token) ?? throw new JsonException();
        return value.State switch { "accepted" => ("accepted", "provider_accepted"), "rejected" => ("rejected", "provider_rejected"), _ => ("uncertain", "provider_unknown") };
    }
}

public sealed record ProviderResult(string State, bool Conclusive = true, bool Idempotent = true, int EffectCount = 0);
