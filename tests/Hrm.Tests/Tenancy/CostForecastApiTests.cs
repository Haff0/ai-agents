using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

/// <summary>API cảnh báo/dự báo/chính sách chi phí (plan 058 phase 6) qua host đầy đủ, DB in-memory.</summary>
public sealed class CostForecastApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _c;

    public CostForecastApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _c = new TenancyClient(factory);
    }

    [Fact]
    public async Task List_is_newest_first_filterable_and_cursor_pages_return_every_alert_once()
    {
        var (project, ids) = await ArrangeAsync();
        var path = $"/api/projects/{project}/cost/alerts";

        var (status, all, _) = await _c.GetAsync(Alice, path);
        var (_, anomalies, _) = await _c.GetAsync(Alice, path + "?kind=anomaly");
        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var (_, page, _) = await _c.GetAsync(
                Alice,
                path + "?take=1" + (cursor is null ? "" : "&cursor=" + cursor)
            );
            seen.AddRange(
                page.GetProperty("items")
                    .EnumerateArray()
                    .Select(i => i.GetProperty("id").GetGuid())
            );
            cursor =
                page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null
                    ? null
                    : page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            new[] { ids.Anomaly, ids.Forecast, ids.Threshold },
            all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())
        );
        Assert.Equal(
            ids.Anomaly,
            Assert
                .Single(anomalies.GetProperty("items").EnumerateArray())
                .GetProperty("id")
                .GetGuid()
        );
        Assert.Equal(new[] { ids.Anomaly, ids.Forecast, ids.Threshold }, seen);
    }

    [Fact]
    public async Task Invalid_filters_and_cursors_are_400_with_fixed_codes()
    {
        var (project, _) = await ArrangeAsync();
        var path = $"/api/projects/{project}/cost/alerts";

        foreach (
            var query in new[]
            {
                "?kind=x",
                "?state=x",
                "?severity=x",
                "?take=0",
                "?take=101",
                "?cursor=zz",
            }
        )
        {
            var (status, body, _) = await _c.GetAsync(Alice, path + query);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains("invalid_", body.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task Viewer_reads_but_cannot_change_and_other_tenant_gets_404_everywhere()
    {
        var (project, ids) = await ArrangeAsync();
        await _c.AddMemberAsync(Alice, project, Bob, "Viewer");
        var alert = $"/api/projects/{project}/cost/alerts/{ids.Anomaly}";

        var viewerRead = await _c.GetAsync(Bob, $"/api/projects/{project}/cost/alerts");
        var viewerAck = await _c.PostAsync(Bob, alert + "/acknowledge");
        var viewerPolicy = await _c.PutAsync(
            Bob,
            $"/api/projects/{project}/cost/policy",
            new { enabled = false, thresholds = new[] { 90 } }
        );

        Assert.Equal(HttpStatusCode.OK, viewerRead.Status);
        Assert.Equal(HttpStatusCode.Forbidden, viewerAck.Status);
        Assert.Equal(HttpStatusCode.Forbidden, viewerPolicy.Status);
        foreach (var attempt in await OtherTenantAttemptsAsync(project, ids.Anomaly))
            Assert.Equal(HttpStatusCode.NotFound, attempt);
    }

    [Fact]
    public async Task Lifecycle_acknowledge_snooze_resolve_with_bounds_audit_and_terminal_resolved()
    {
        var (project, ids) = await ArrangeAsync();
        var alert = $"/api/projects/{project}/cost/alerts/{ids.Anomaly}";

        var ack = await _c.PostAsync(Alice, alert + "/acknowledge");
        var noReason = await _c.PostAsync(
            Alice,
            alert + "/snooze",
            new { untilUtc = DateTime.UtcNow.AddHours(2), reason = "" }
        );
        var tooLong = await _c.PostAsync(
            Alice,
            alert + "/snooze",
            new { untilUtc = DateTime.UtcNow.AddDays(30), reason = "maintenance" }
        );
        var past = await _c.PostAsync(
            Alice,
            alert + "/snooze",
            new { untilUtc = DateTime.UtcNow.AddHours(-1), reason = "maintenance" }
        );
        var snooze = await _c.PostAsync(
            Alice,
            alert + "/snooze",
            new { untilUtc = DateTime.UtcNow.AddDays(1), reason = "planned load test" }
        );
        var snoozed = await _c.GetAsync(
            Alice,
            $"/api/projects/{project}/cost/alerts?state=snoozed"
        );
        var open = await _c.GetAsync(Alice, $"/api/projects/{project}/cost/alerts?state=open");
        var resolve = await _c.PostAsync(Alice, alert + "/resolve", new { reason = "fixed" });
        var again = await _c.PostAsync(Alice, alert + "/acknowledge");
        var unknown = await _c.PostAsync(
            Alice,
            $"/api/projects/{project}/cost/alerts/{Guid.NewGuid()}/acknowledge"
        );

        Assert.Equal("acknowledged", ack.Body.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, noReason.Status);
        Assert.Equal("snooze_too_long", tooLong.Body.GetProperty("detail").GetString());
        Assert.Equal("snooze_not_in_future", past.Body.GetProperty("detail").GetString());
        Assert.Equal("snoozed", snooze.Body.GetProperty("state").GetString());
        Assert.Equal(
            ids.Anomaly,
            Assert
                .Single(snoozed.Body.GetProperty("items").EnumerateArray())
                .GetProperty("id")
                .GetGuid()
        );
        Assert.DoesNotContain(
            open.Body.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == ids.Anomaly
        );
        Assert.Equal("resolved", resolve.Body.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("already_resolved", again.Body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(3, await CountAuditAsync("cost.alert."));
    }

    [Fact]
    public async Task Policy_defaults_then_project_override_with_validation_and_audit()
    {
        var (project, _) = await ArrangeAsync();
        var path = $"/api/projects/{project}/cost/policy";

        var initial = await _c.GetAsync(Alice, path);
        var invalidEmpty = await _c.PutAsync(
            Alice,
            path,
            new { enabled = true, thresholds = Array.Empty<int>() }
        );
        var invalidRange = await _c.PutAsync(
            Alice,
            path,
            new { enabled = true, thresholds = new[] { 0 } }
        );
        var updated = await _c.PutAsync(
            Alice,
            path,
            new { enabled = false, thresholds = new[] { 90, 50 } }
        );
        var after = await _c.GetAsync(Alice, path);

        Assert.Equal("default", initial.Body.GetProperty("source").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, invalidEmpty.Status);
        Assert.Equal("invalid_policy", invalidEmpty.Body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, invalidRange.Status);
        Assert.Equal(HttpStatusCode.OK, updated.Status);
        Assert.Equal("project", after.Body.GetProperty("source").GetString());
        Assert.False(after.Body.GetProperty("enabled").GetBoolean());
        Assert.Equal(
            new[] { 50, 90 },
            after.Body.GetProperty("thresholds").EnumerateArray().Select(t => t.GetInt32())
        );
        Assert.Equal(1, await CountAuditAsync("cost.policy.updated"));
    }

    [Fact]
    public async Task Forecast_without_open_budgets_is_an_empty_list()
    {
        var (project, _) = await ArrangeAsync();

        var (status, body, _) = await _c.GetAsync(Alice, $"/api/projects/{project}/cost/forecast");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, body.GetArrayLength());
    }

    private async Task<HttpStatusCode[]> OtherTenantAttemptsAsync(Guid project, Guid alert)
    {
        var path = $"/api/projects/{project}/cost";
        var calls = new[]
        {
            await _c.GetAsync(Mallory, path + "/forecast"),
            await _c.GetAsync(Mallory, path + "/alerts"),
            await _c.GetAsync(Mallory, path + "/policy"),
            await _c.PutAsync(
                Mallory,
                path + "/policy",
                new { enabled = true, thresholds = new[] { 80 } }
            ),
            await _c.PostAsync(Mallory, $"{path}/alerts/{alert}/acknowledge"),
            await _c.PostAsync(
                Mallory,
                $"{path}/alerts/{alert}/snooze",
                new { untilUtc = DateTime.UtcNow.AddHours(1), reason = "x" }
            ),
            await _c.PostAsync(Mallory, $"{path}/alerts/{alert}/resolve"),
        };
        return calls.Select(call => call.Status).ToArray();
    }

    private async Task<int> CountAuditAsync(string actionPrefix)
    {
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.CountAsync(a => a.Action.StartsWith(actionPrefix));
    }

    private sealed record AlertIds(Guid Threshold, Guid Forecast, Guid Anomaly);

    private async Task<(Guid Project, AlertIds Ids)> ArrangeAsync()
    {
        var project = await _c.CreateProjectAsync(
            Alice,
            "Cost " + Guid.NewGuid().ToString("N")[..8],
            repoUrl: "https://example.com/a.git"
        );
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var threshold = ThresholdAlert(project, now.AddMinutes(-3));
        var forecast = ForecastAlert(project, now.AddMinutes(-2));
        var anomaly = AnomalyAlert(project, now.AddMinutes(-1));
        db.CostAlerts.Add(threshold);
        db.CostForecastAlerts.Add(forecast);
        db.CostAnomalyAlerts.Add(anomaly);
        await db.SaveChangesAsync();
        return (project, new(threshold.Id, forecast.Id, anomaly.Id));
    }

    private static CostAlert ThresholdAlert(Guid project, DateTime createdUtc) =>
        CostAlert.Create(
            new()
            {
                TenantId = TenantA,
                ProjectId = project,
                BudgetId = Guid.NewGuid(),
                Scope = BudgetScope.Day,
                ScopeKey = createdUtc.ToString("yyyy-MM-dd"),
                PeriodStartUtc = createdUtc.Date,
                PeriodEndUtc = createdUtc.Date.AddDays(1),
                ThresholdPercent = 80,
                LimitUsd = 100m,
                SpentUsd = 81m,
            },
            createdUtc
        );

    private static CostForecastAlert ForecastAlert(Guid project, DateTime createdUtc)
    {
        var start = new DateTime(createdUtc.Year, createdUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return CostForecastAlert.Create(
            new()
            {
                TenantId = TenantA,
                ProjectId = project,
                BudgetId = Guid.NewGuid(),
                Scope = BudgetScope.Month,
                ScopeKey = start.ToString("yyyy-MM"),
                PeriodStartUtc = start,
                PeriodEndUtc = start.AddMonths(1),
                ThresholdPercent = 100,
                LimitUsd = 300m,
                ObservedKnownUsd = 200m,
                LowUsd = 310m,
                ExpectedUsd = 320m,
                HighUsd = 340m,
                DataAsOfUtc = createdUtc,
                Evidence = CostForecastEvidence.LowerScenario,
                AlgorithmVersion = "wma-weekday-winsor-v1",
            },
            createdUtc
        );
    }

    private static CostAnomalyAlert AnomalyAlert(Guid project, DateTime createdUtc) =>
        CostAnomalyAlert.Create(
            new()
            {
                TenantId = TenantA,
                ProjectId = project,
                Rule = CostAnomalyRules.SourceSpend,
                SubjectKey = "api",
                WindowStartUtc = createdUtc.AddHours(-1),
                Severity = CostAnomalySeverities.Warning,
                ObservedValue = 10m,
                BaselineValue = 2m,
                Ratio = 5m,
                Sensitivity = "Medium",
                AlgorithmVersion = "mad-ratio-hourly-v1",
                ExplainJson = "{}",
            },
            createdUtc
        );
}
