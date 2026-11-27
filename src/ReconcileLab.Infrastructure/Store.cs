using Microsoft.EntityFrameworkCore;
using ReconcileLab.Domain;

namespace ReconcileLab.Infrastructure;

public sealed class Operation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ActorId { get; set; } = "demo";
    public string ClientKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "GTQ";
    public string Reference { get; set; } = "";
    public string Scenario { get; set; } = "accept_then_timeout";
    public string State { get; set; } = "created";
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class OutboxJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OperationId { get; set; }
    public string Kind { get; set; } = "submit";
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public Guid? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public int Attempts { get; set; }
}
public sealed class AuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OperationId { get; set; }
    public string PreviousState { get; set; } = "";
    public string NextState { get; set; } = "";
    public string Evidence { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class Attempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OperationId { get; set; }
    public string CorrelationId { get; set; } = "";
    public string ResultCode { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class ProviderEvent
{
    public Guid Id { get; set; }
    public Guid OperationId { get; set; }
}

public sealed class LabDb(DbContextOptions<LabDb> options) : DbContext(options)
{
    public DbSet<Operation> Operations => Set<Operation>();
    public DbSet<OutboxJob> Outbox => Set<OutboxJob>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Attempt> Attempts => Set<Attempt>();
    public DbSet<ProviderEvent> ProviderEvents => Set<ProviderEvent>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Operation>().ToTable("operations").HasIndex(x => new { x.ActorId, x.ClientKey }).IsUnique();
        model.Entity<Operation>().Property(x => x.Version).IsConcurrencyToken();
        model.Entity<OutboxJob>().ToTable("outbox").HasIndex(x => new { x.ProcessedAt, x.AvailableAt });
        model.Entity<AuditEvent>().ToTable("audit_events");
        model.Entity<Attempt>().ToTable("attempts");
        model.Entity<ProviderEvent>().ToTable("provider_events");
        model.Entity<OutboxJob>().HasOne<Operation>().WithMany().HasForeignKey(x => x.OperationId);
        model.Entity<AuditEvent>().HasOne<Operation>().WithMany().HasForeignKey(x => x.OperationId);
        model.Entity<Attempt>().HasOne<Operation>().WithMany().HasForeignKey(x => x.OperationId);
    }

    public void Transition(Operation op, string next, string evidence)
    {
        if (!OperationRules.CanTransition(op.State, next)) throw new InvalidOperationException($"Transición inválida: {op.State} -> {next}");
        if (op.State == next) return;
        AuditEvents.Add(new AuditEvent { OperationId = op.Id, PreviousState = op.State, NextState = next, Evidence = evidence });
        op.State = next;
        op.Version++;
    }
}
