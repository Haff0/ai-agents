using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Observability;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Observability;

public sealed class MetricsApiTests : IClassFixture<MetricsApiTests.Factory>
{
    public sealed class Factory : TenancyApiFactory
    {
        protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
            new Dictionary<string, string?> { ["Auth:ApiKeys:0:Scopes:6"] = "metrics:read" };
    }

    private readonly Factory _factory;
    private readonly TenancyClient _client;

    public MetricsApiTests(Factory factory)
    {
        _factory = factory;
        _client = new TenancyClient(factory);
    }

    [Fact]
    public async Task MetricsRequiresDedicatedScope_AndExportsActualHrmInstruments()
    {
        var http = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Bob, "/metrics")).Status);
        HrmTelemetry.RecordRun("completed", "plan007-test", "T1", 0.25);
        HrmTelemetry.RecordUsage("plan007-test", 100, 20, 0.12m);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Add("X-Api-Key", KeyOf(Alice));
        var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("hrm_runs_total", text);
        Assert.Contains("hrm_run_duration_seconds", text);
        Assert.Contains("hrm_cost_usd_total", text);
        Assert.Contains("plan007-test", text);
    }

    [Fact]
    public async Task ApiCorrelationAndW3cContextSurviveTheTransactionalOutbox()
    {
        const string traceId = "11111111111111111111111111111111";
        const string parent = "00-" + traceId + "-2222222222222222-01";
        var (status, body, response) = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new { title = "trace test", description = "never log this prompt" },
            ("X-Correlation-Id", "plan007-correlation"),
            ("traceparent", parent)
        );
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(
            "plan007-correlation",
            response.Headers.GetValues("X-Correlation-Id").Single()
        );
        var id = body.GetProperty("id").GetGuid();
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, Alice);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var message = (await db.Set<OutboxMessage>().ToListAsync()).Single(m =>
            m.Type == "WorkRequestCreatedEvent" && m.Payload.Contains(id.ToString())
        );
        Assert.Equal("plan007-correlation", message.CorrelationId);
        using var payload = JsonDocument.Parse(message.Payload);
        var captured = payload.RootElement.GetProperty("TraceParent").GetString();
        Assert.True(ActivityContext.TryParse(captured, null, out var context));
        Assert.Equal(traceId, context.TraceId.ToString());
        Assert.Contains(
            await db.AuditEntries.ToListAsync(),
            a => a.TargetId == id.ToString("D") && a.CorrelationId == "plan007-correlation"
        );
    }
}
