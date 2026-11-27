using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

[DbContext(typeof(ProviderDb))]
[Migration("202611260001_ProviderInitial")]
public sealed class ProviderInitial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE provider_records ("Id" uuid PRIMARY KEY,"RequestHash" text NOT NULL,"Reference" text NOT NULL,"Scenario" text NOT NULL,"State" text NOT NULL,"EffectCount" integer NOT NULL,"SubmitCount" integer NOT NULL,"LookupCount" integer NOT NULL,"CreatedAt" timestamptz NOT NULL);
        CREATE TABLE simulator_sessions ("Id" text PRIMARY KEY,"Scenario" text NOT NULL);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE simulator_sessions, provider_records");
}
