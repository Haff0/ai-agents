using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Features.Routing;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Routing;

public class RoutingReportBuilderTests
{
    private static readonly DateTime Fixed = new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SampleData_ProducesExpectedCalibrationReport()
    {
        var r = RoutingReportBuilder.Build(SampleRoutingLogs.Create(), Fixed.AddDays(-30), Fixed);

        Assert.Equal(13, r.Runs);
        Assert.Equal(1, r.PendingRuns);
        Assert.Equal(1, r.CancelledRuns);
        Assert.Equal(10, r.Episodes);
        Assert.Equal(3, r.EscalatedEpisodes);
        Assert.Equal(0.3, r.EscalationRate, 6);
        Assert.Equal(2, r.RecoveredByEscalation);
        Assert.Equal(3, r.Unresolved);
        Assert.Equal(0.2, r.UnderTriageRate, 6);

        var triage = r.BySource.Single(s => s.Source == "Triage");
        Assert.Equal(
            (7, 5, 3, 2, 2),
            (
                triage.Episodes,
                triage.Succeeded,
                triage.Escalated,
                triage.RecoveredByEscalation,
                triage.Unresolved
            )
        );
        Assert.Equal(2.0 / 7, triage.UnderTriageRate, 6);
        var fallback = r.BySource.Single(s => s.Source == "Fallback");
        Assert.Equal(
            (2, 1, 0, 0, 1),
            (
                fallback.Episodes,
                fallback.Succeeded,
                fallback.Escalated,
                fallback.RecoveredByEscalation,
                fallback.Unresolved
            )
        );
        Assert.Equal(0, fallback.UnderTriageRate);
        var rule = r.BySource.Single(s => s.Source == "Rule");
        Assert.Equal((1, 1), (rule.Episodes, rule.Succeeded));

        Assert.Equal(new[] { "T1", "T2", "T3", "T4" }, r.ByTier.Select(t => t.Tier).ToArray());
        Assert.Equal(
            new[] { (1, 0), (7, 4), (4, 3), (1, 0) },
            r.ByTier.Select(t => (t.Runs, t.Succeeded)).ToArray()
        );
        Assert.Equal(4.0 / 7, r.ByTier.Single(t => t.Tier == "T2").SuccessRate, 6);

        Assert.Equal(10, r.Triage.Episodes);
        Assert.Equal(2, r.Triage.ParseFailures);
        Assert.Equal(0.2, r.Triage.ParseFailureRate, 6);
        Assert.Equal(0.85625, r.Triage.MeanConfidence!.Value, 6);
        Assert.Equal(1640, r.Triage.MeanRoutingMs, 6);
        Assert.Equal(211_300, r.Triage.MeanRunMs, 6);
        Assert.Equal(1640.0 / 211_300, r.Triage.CostRatio, 9);
        Assert.True(r.Triage.CostWithinTarget);

        Assert.Equal(2, r.UnderTriagedCases.Count);
        var first = r.UnderTriagedCases.Single(c =>
            c.WorkRequestId == SampleRoutingLogs.WorkRequest(3)
        );
        Assert.Equal(
            ("T1", "T2", "Triage", "ContractViolation"),
            (first.FirstTier, first.FinalTier, first.FirstSource, first.FirstFailureKind)
        );
        Assert.Equal(1, first.TriageComplexity);
    }

    [Fact]
    public void CommittedSampleReport_MatchesBuilderOutput()
    {
        // scripts/samples/routing-report.sample.json is what `scripts/routing-report.ps1 -InputFile` renders in the docs;
        // keep it equal to the builder output for the sample data so the two cannot drift apart.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
        };
        var expected = JsonSerializer.Serialize(
            RoutingReportBuilder.Build(SampleRoutingLogs.Create(), Fixed.AddDays(-30), Fixed),
            options
        );
        var committed = JsonSerializer.Deserialize<RoutingReport>(
            File.ReadAllText(
                Path.Combine(RepoRoot.Path(), "scripts", "samples", "routing-report.sample.json")
            ),
            options
        );

        Assert.NotNull(committed);
        Assert.Equal(expected, JsonSerializer.Serialize(committed, options));
    }

    [Fact]
    public void Empty_IsAllZero_AndWithinCostTarget()
    {
        var r = RoutingReportBuilder.Build(Array.Empty<RoutingDecisionLog>());
        Assert.Equal(0, r.Episodes);
        Assert.Equal(0, r.EscalationRate);
        Assert.Equal(0, r.UnderTriageRate);
        Assert.Null(r.Triage.MeanConfidence);
        Assert.True(r.Triage.CostWithinTarget);
        Assert.Empty(r.BySource);
        Assert.Empty(r.ByTier);
    }

    [Fact]
    public void CostRatio_AboveFivePercent_IsFlagged()
    {
        var slow = RoutingDecisionLog.Start(
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "T2",
            "Triage",
            "claude",
            "m",
            new[] { "r" },
            routingDurationMs: 6_000,
            triageComplexity: 3,
            triageTier: "T2",
            triageRisk: "low",
            triageConfidence: 0.9
        );
        slow.Complete(RoutingOutcome.Succeeded, null, 100_000);

        var r = RoutingReportBuilder.Build(new[] { slow });

        Assert.Equal(0.06, r.Triage.CostRatio, 6);
        Assert.False(r.Triage.CostWithinTarget);
    }

    [Fact]
    public void RetriedRequest_CountsEachExecutionAsOwnEpisode()
    {
        var wr = Guid.NewGuid();
        RoutingDecisionLog Run(int idx, RoutingOutcome outcome)
        {
            var l = RoutingDecisionLog.Start(
                wr,
                Guid.NewGuid(),
                idx,
                "T2",
                "Triage",
                "claude",
                "m",
                new[] { "r" },
                100
            );
            l.Complete(outcome, outcome == RoutingOutcome.Failed ? "ExitCode" : null, 1000);
            return l;
        }

        // lần chạy 1 hỏng vì CLI (không leo thang); user retry -> execution mới bắt đầu lại ở EscalationIndex 0
        var r = RoutingReportBuilder.Build(
            new[] { Run(0, RoutingOutcome.Failed), Run(0, RoutingOutcome.Succeeded) }
        );

        Assert.Equal(2, r.Episodes);
        Assert.Equal(0, r.EscalatedEpisodes);
        Assert.Equal(1, r.Unresolved);
    }
}

public class RoutingDecisionLogStoreTests
{
    private static AppDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );

    [Fact]
    public async Task Add_Update_List_RoundTrip()
    {
        using var db = NewDb();
        var store = new Hrm.Infrastructure.Routing.EfRoutingDecisionLog(db);
        var entry = RoutingDecisionLog.Start(
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "T2",
            "Triage",
            "claude",
            "m",
            new[] { "a", "b" },
            120,
            3,
            "T2",
            "low",
            0.8
        );

        await store.AddAsync(entry, default);
        entry.Complete(RoutingOutcome.Failed, "Timeout", 4500);
        await store.UpdateAsync(entry, default);

        var stored = Assert.Single(await store.ListAsync(null, 10, default));
        Assert.Equal(("T2", "Triage", "a; b"), (stored.Tier, stored.Source, stored.Reasons));
        Assert.Equal(
            (RoutingOutcome.Failed, "Timeout", 4500L, 120L),
            (stored.Outcome, stored.FailureKind, stored.RunDurationMs, stored.RoutingDurationMs)
        );
        Assert.True(stored.TriageParsed);
        Assert.NotNull(stored.CompletedUtc);
    }

    [Fact]
    public async Task List_FiltersBySince_NewestFirst_AndHonoursTake()
    {
        using var db = NewDb();
        var store = new Hrm.Infrastructure.Routing.EfRoutingDecisionLog(db);
        for (var i = 0; i < 5; i++)
        {
            await store.AddAsync(
                RoutingDecisionLog.Start(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    0,
                    "T1",
                    "Rule",
                    "claude",
                    "m",
                    new[] { "r" },
                    i
                ),
                default
            );
            await Task.Delay(5);
        }

        Assert.Equal(
            5,
            (await store.ListAsync(DateTime.UtcNow.AddMinutes(-1), 100, default)).Count
        );
        Assert.Empty(await store.ListAsync(DateTime.UtcNow.AddMinutes(1), 100, default));
        var two = await store.ListAsync(null, 2, default);
        Assert.Equal(new long[] { 4, 3 }, two.Select(l => l.RoutingDurationMs).ToArray());
    }

    [Fact]
    public void Complete_Twice_Throws()
    {
        var e = RoutingDecisionLog.Start(
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "T1",
            "Rule",
            "claude",
            "m",
            new[] { "r" },
            1
        );
        e.Complete(RoutingOutcome.Succeeded, null, 1);
        Assert.Throws<InvalidOperationException>(() => e.Complete(RoutingOutcome.Failed, "x", 1));
        Assert.Throws<ArgumentException>(() =>
            RoutingDecisionLog
                .Start(Guid.NewGuid(), Guid.NewGuid(), 0, "T1", "Rule", "c", "m", new[] { "r" }, 1)
                .Complete(RoutingOutcome.Pending, null, 1)
        );
    }

    [Fact]
    public void Migration_CreatesRoutingDecisionLogsTable_WithUniqueRunIndex()
    {
        using var db = AppDbContextFactory.Create(null);

        var script = Microsoft
            .EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(
                db
            )
            .GenerateScript(
                options: Microsoft
                    .EntityFrameworkCore
                    .Migrations
                    .MigrationsSqlGenerationOptions
                    .Idempotent
            );

        Assert.Contains("CREATE TABLE \"RoutingDecisionLogs\"", script);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_RoutingDecisionLogs_AgentRunId\"", script);
        Assert.DoesNotContain("TriageParsed", script);
    }
}

public sealed class RoutingReportEndpointTests : IClassFixture<RoutingReportEndpointTests.Factory>
{
    private const string ReadKey = "read-key";
    private const string NoScopeKey = "other-key";

    public sealed class Factory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        public string DbName { get; } = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        )
        {
            builder.ConfigureServices(s =>
            {
                foreach (
                    var d in s.Where(x =>
                            x.ServiceType == typeof(DbContextOptions<AppDbContext>)
                            || x.ServiceType == typeof(DbContextOptions)
                        )
                        .ToList()
                )
                    s.Remove(d);
                s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(DbName));
            });
            builder.ConfigureAppConfiguration(
                (_, cfg) =>
                    cfg.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Auth:ApiKeys:0:Name"] = "reader",
                            ["Auth:ApiKeys:0:KeyHash"] = Hash(ReadKey),
                            ["Auth:ApiKeys:0:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:1:Name"] = "other",
                            ["Auth:ApiKeys:1:KeyHash"] = Hash(NoScopeKey),
                            ["Auth:ApiKeys:1:Scopes:0"] = "search:read",
                        }
                    )
            );
        }
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    private readonly Factory _factory;

    public RoutingReportEndpointTests(Factory factory)
    {
        _factory = factory;
        using var scope = factory.Services.CreateScope();
        // Seed ngoài request: DI cấp context rỗng (fail-closed), nên seed ở chế độ hệ thống. Dòng seed thuộc tenant mặc định,
        // cũng là tenant của các API key không khai báo TenantId.
        scope
            .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            .SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!db.RoutingDecisionLogs.Any())
        {
            db.RoutingDecisionLogs.AddRange(SampleRoutingLogs.Create());
            db.SaveChanges();
        }
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? key)
    {
        var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }
        );
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
            req.Headers.Add("X-Api-Key", key);
        return await client.SendAsync(req);
    }

    [Fact]
    public async Task Report_ReturnsCalibrationNumbers_FromStoredLog()
    {
        var res = await GetAsync("/api/routing/report?days=7", ReadKey);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var report = await res.Content.ReadFromJsonAsync<RoutingReport>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            }
        );
        Assert.NotNull(report);
        Assert.Equal(10, report!.Episodes);
        Assert.Equal(2, report.RecoveredByEscalation);
        Assert.Equal(0.2, report.UnderTriageRate, 6);
        // Stored routing durations alone cannot prove the USD target.
        Assert.False(report.Triage.CostWithinTarget);
        Assert.False(report.Triage.CostMeasured);
        Assert.Equal("usd", report.Triage.CostBasis);
    }

    [Fact]
    public async Task NoKey_Returns401() =>
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await GetAsync("/api/routing/report", null)).StatusCode
        );

    [Fact]
    public async Task WrongScope_Returns403() =>
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await GetAsync("/api/routing/report", NoScopeKey)).StatusCode
        );

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task InvalidDays_Returns400(int days) =>
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await GetAsync($"/api/routing/report?days={days}", ReadKey)).StatusCode
        );
}
