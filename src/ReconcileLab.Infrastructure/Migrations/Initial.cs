using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReconcileLab.Infrastructure.Migrations;

[DbContext(typeof(LabDb))]
[Migration("202611260001_Initial")]
public sealed class Initial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations ("Id" uuid PRIMARY KEY,"ActorId" text NOT NULL,"ClientKey" text NOT NULL,"RequestHash" text NOT NULL,"AmountMinor" bigint NOT NULL CHECK ("AmountMinor">0),"Currency" text NOT NULL,"Reference" text NOT NULL,"Scenario" text NOT NULL,"State" text NOT NULL,"Version" integer NOT NULL,"CreatedAt" timestamptz NOT NULL);
        CREATE UNIQUE INDEX "IX_operations_ActorId_ClientKey" ON operations("ActorId","ClientKey");
        CREATE TABLE outbox ("Id" uuid PRIMARY KEY,"OperationId" uuid NOT NULL REFERENCES operations("Id"),"Kind" text NOT NULL,"AvailableAt" timestamptz NOT NULL,"ProcessedAt" timestamptz,"LeaseOwner" uuid,"LeaseUntil" timestamptz,"Attempts" integer NOT NULL);
        CREATE INDEX "IX_outbox_ProcessedAt_AvailableAt" ON outbox("ProcessedAt","AvailableAt");
        CREATE TABLE audit_events ("Id" uuid PRIMARY KEY,"OperationId" uuid NOT NULL REFERENCES operations("Id"),"PreviousState" text NOT NULL,"NextState" text NOT NULL,"Evidence" text NOT NULL,"At" timestamptz NOT NULL);
        CREATE TABLE attempts ("Id" uuid PRIMARY KEY,"OperationId" uuid NOT NULL REFERENCES operations("Id"),"CorrelationId" text NOT NULL,"ResultCode" text NOT NULL,"StartedAt" timestamptz NOT NULL);
        CREATE TABLE provider_events ("Id" uuid PRIMARY KEY,"OperationId" uuid NOT NULL);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE provider_events, attempts, audit_events, outbox, operations");
}
