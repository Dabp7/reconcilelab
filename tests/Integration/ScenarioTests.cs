using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ReconcileLab.Tests;

// Integration tests target actual independent API/worker/provider processes and PostgreSQL.
// The orchestration scripts boot them; no mocked provider or in-memory database is used.
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RECONCILE_INTEGRATION") != "1") Skip = "Run scripts/test-integration.ps1 (real API, worker, provider and PostgreSQL required).";
    }
}
public sealed class IntegrationTheoryAttribute : TheoryAttribute
{
    public IntegrationTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("RECONCILE_INTEGRATION") != "1") Skip = "Run scripts/test-integration.ps1 (real API, worker, provider and PostgreSQL required).";
    }
}

[Trait("Category", "Integration")]
public sealed class ScenarioTests
{
    private static HttpClient Api(string? actor = null)
    {
        var client = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable("RECONCILE_API") ?? "http://localhost:5080") };
        client.DefaultRequestHeaders.Add("X-Demo-Actor", actor ?? $"test_{Guid.NewGuid():N}");
        return client;
    }
    private static object Payload(string scenario) => new { amountMinor = 12500, currency = "GTQ", reference = "synthetic-test", scenario };
    private static async Task<Guid> Create(HttpClient api, string scenario, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/operations") { Content = JsonContent.Create(Payload(scenario)) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        using var response = await api.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("operationId").GetGuid();
    }
    private static async Task<JsonElement> AwaitState(HttpClient api, Guid id, string state)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(120);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var detail = await api.GetFromJsonAsync<JsonElement>($"/api/operations/{id}");
            if (detail.GetProperty("operation").GetProperty("state").GetString() == state) return detail;
            await Task.Delay(300);
        }
        throw new TimeoutException($"Operation {id} did not reach {state}");
    }

    [IntegrationTheory]
    [InlineData("accept", "accepted", 1)]
    [InlineData("accept_then_timeout", "accepted", 1)]
    [InlineData("delayed_lookup", "accepted", 1)]
    [InlineData("reject", "rejected", 0)]
    [InlineData("transient_error", "accepted", 1)]
    [InlineData("no_idempotency", "manual_review", 1)]
    public async Task ScenariosConvergeWithoutDuplicateEffects(string scenario, string expectedState, int expectedEffects)
    {
        using var api = Api();
        var id = await Create(api, scenario);
        var detail = await AwaitState(api, id, expectedState);
        using var provider = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable("RECONCILE_PROVIDER") ?? "http://localhost:5081") };
        var record = await provider.GetFromJsonAsync<JsonElement>($"/provider/operations/{id}");
        Assert.Equal(expectedEffects, record.GetProperty("effectCount").GetInt32());
        if (scenario is "accept_then_timeout" or "delayed_lookup") Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("nextState").GetString() == "uncertain");
        if (scenario == "no_idempotency") Assert.Equal(1, record.GetProperty("submitCount").GetInt32());
    }

    [IntegrationFact]
    public async Task ConcurrentIdenticalRequestsHaveOneIdAndDifferentPayloadConflicts()
    {
        using var api = Api();
        var key = Guid.NewGuid().ToString();
        var ids = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Create(api, "accept_then_timeout", key)));
        Assert.Single(ids.Distinct());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/operations") { Content = JsonContent.Create(new { amountMinor = 999, currency = "GTQ", reference = "other", scenario = "accept" }) };
        request.Headers.Add("Idempotency-Key", key);
        using var response = await api.SendAsync(request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AwaitState(api, ids[0], "accepted");
    }

    [IntegrationFact]
    public async Task ActorIsolationCallbacksAndExportAreEnforced()
    {
        using var api = Api();
        using var other = Api();
        var id = await Create(api, "duplicate_callback");
        await AwaitState(api, id, "accepted");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/operations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/operations/{id}/export")).StatusCode);
        var eventId = Guid.NewGuid();
        using var first = await api.PostAsJsonAsync($"/api/operations/{id}/events", new { eventId });
        using var second = await api.PostAsJsonAsync($"/api/operations/{id}/events", new { eventId });
        Assert.False((await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
        Assert.True((await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
        var detail = await api.GetFromJsonAsync<JsonElement>($"/api/operations/{id}");
        Assert.Single(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("evidence").GetString() == "provider_event_received_lookup_required");
        Assert.Equal("accepted", detail.GetProperty("operation").GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await api.PostAsync($"/api/operations/{id}/reconcile", null)).StatusCode);
        var export = await api.GetFromJsonAsync<JsonElement>($"/api/operations/{id}/export");
        Assert.Equal("simulation", export.GetProperty("mode").GetString());
    }
}
