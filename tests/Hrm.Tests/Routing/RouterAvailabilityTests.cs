using System.Globalization;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Routing;
using Hrm.Infrastructure.Validation;
using Hrm.Infrastructure.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Routing;

/// <summary>Plan 017: adapter không khả dụng (preflight) bị router loại ra.</summary>
public class RouterAvailabilityTests
{
    private sealed class FakeModel : ITriageModel
    {
        private readonly string _reply;

        public FakeModel(string reply) => _reply = reply;

        public Task<string> CompleteAsync(string prompt, CancellationToken ct) =>
            Task.FromResult(_reply);
    }

    private static string Json(string tier, double conf = 0.9) =>
        $"{{\"complexity\":3,\"tier\":\"{tier}\",\"risk\":\"low\",\"needs_design\":false,\"confidence\":{conf.ToString(CultureInfo.InvariantCulture)},\"reasons\":[\"r\"]}}";

    private static CliAvailabilityRegistry Probed(params (string Cli, bool Available)[] clis)
    {
        var registry = new CliAvailabilityRegistry();
        registry.Report(
            clis.Select(c => new CliProbeResult(
                c.Cli,
                c.Cli,
                c.Available,
                c.Available ? "1.0.0" : null,
                c.Available ? null : "thiếu"
            ))
        );
        return registry;
    }

    private static ModelRouter Router(
        string triageReply,
        ICliAvailability? availability,
        Action<RoutingOptions>? cfg = null
    )
    {
        var options = new RoutingOptions();
        cfg?.Invoke(options);
        var opts = Options.Create(options);
        return new ModelRouter(
            new LlmComplexityTriage(new FakeModel(triageReply), opts),
            new RuleBasedGuard(opts),
            opts,
            availability
        );
    }

    private static readonly RoutingInput Plain = new(
        "Add endpoint",
        "Simple change",
        new[] { "src/Hrm.Api/A.cs" }
    );

    [Fact]
    public async Task UnavailableTierCli_UsesNearestHigherTierWithAvailableCli()
    {
        var router = Router(
            Json("T2"),
            Probed(("claude", false), ("codex", true)),
            o =>
                o.Tiers[ModelTier.T3] = new TierOptions
                {
                    Cli = "codex",
                    Model = "codex-model",
                    TimeoutMinutes = 30,
                }
        );

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal(ModelTier.T2, d.Tier);
        Assert.Equal("codex", d.Cli);
        Assert.Equal("codex-model", d.Model);
        Assert.Equal(15, d.TimeoutMinutes); // timeout theo tier được chọn (T2), không theo tier thay thế
        Assert.Contains(d.Reasons, r => r.Contains("không khả dụng") && r.Contains("claude"));
    }

    [Fact]
    public async Task UnavailableTierCli_PrefersHigherOverLowerTier()
    {
        var router = Router(
            Json("T2"),
            Probed(("claude", false), ("codex", true), ("gemini", true)),
            o =>
            {
                o.Tiers[ModelTier.T1] = new TierOptions
                {
                    Cli = "gemini",
                    Model = "gemini-low",
                    TimeoutMinutes = 5,
                };
                o.Tiers[ModelTier.T4] = new TierOptions
                {
                    Cli = "codex",
                    Model = "codex-high",
                    TimeoutMinutes = 45,
                };
            }
        );

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal("codex-high", d.Model);
    }

    [Fact]
    public async Task UnavailableTierCli_FallsBackToLowerTierWhenNothingHigher()
    {
        var router = Router(
            Json("T2"),
            Probed(("claude", false), ("codex", true)),
            o =>
                o.Tiers[ModelTier.T0] = new TierOptions
                {
                    Cli = "codex",
                    Model = "codex-low",
                    TimeoutMinutes = 5,
                }
        );

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal("codex", d.Cli);
        Assert.Equal("codex-low", d.Model);
    }

    [Fact]
    public async Task AvailableTierCli_IsUnchanged()
    {
        var router = Router(Json("T2"), Probed(("claude", true), ("codex", false)));

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal("claude", d.Cli);
        Assert.Equal("claude-sonnet-5-5", d.Model);
        Assert.DoesNotContain(d.Reasons, r => r.Contains("không khả dụng"));
    }

    [Fact]
    public async Task NoCliAvailable_ThrowsNoAvailableCliException()
    {
        var router = Router(
            Json("T2"),
            Probed(("claude", false), ("codex", false), ("gemini", false))
        );

        var ex = await Assert.ThrowsAsync<NoAvailableCliException>(() =>
            router.RouteAsync(Plain, CancellationToken.None)
        );

        Assert.Contains("claude", ex.Message);
    }

    [Fact]
    public async Task NotProbedYet_BehavesAsBefore()
    {
        var router = Router(Json("T2"), new CliAvailabilityRegistry());

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal("claude", d.Cli);
    }

    [Fact]
    public async Task NoAvailabilityService_BehavesAsBefore()
    {
        var router = Router(Json("T2"), availability: null);

        var d = await router.RouteAsync(Plain, CancellationToken.None);

        Assert.Equal("claude", d.Cli);
    }

    [Fact]
    public async Task Escalate_AlsoSkipsUnavailableCli()
    {
        var registry = Probed(("claude", true), ("codex", true));
        var router = Router(
            Json("T2"),
            registry,
            o =>
                o.Tiers[ModelTier.T4] = new TierOptions
                {
                    Cli = "codex",
                    Model = "codex-model",
                    TimeoutMinutes = 45,
                }
        );
        var first = await router.RouteAsync(Plain, CancellationToken.None);
        Assert.Equal("claude", first.Cli);

        registry.Report(
            new[]
            {
                new CliProbeResult("claude", "claude", false, null, "thiếu"),
                new CliProbeResult("codex", "codex", true, "1.0.0", null),
            }
        );
        var escalated = router.Escalate(first);

        Assert.NotNull(escalated);
        Assert.Equal(ModelTier.T3, escalated!.Tier);
        Assert.Equal("codex", escalated.Cli);
    }

    [Fact]
    public async Task Executor_NoCliAvailable_FailsRequestWithClearReason()
    {
        var registry = Probed(("claude", false));
        var router = Router(Json("T2"), registry);
        var wsOptions = new WorkspaceOptions();
        var repo = new WorkRepository(
            new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .Options
            )
        );
        var executor = new CliWorkRequestExecutor(
            router,
            new GitWorkspaceProvisioner(Options.Create(wsOptions)),
            new NeverRunner(),
            new RunResultValidator(Options.Create(wsOptions)),
            repo,
            NullLogger<CliWorkRequestExecutor>.Instance
        );
        var request = new WorkRequest(Guid.NewGuid(), "Add B", "Create class B");

        var ex = await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
            executor.ExecuteAsync(request, null, CancellationToken.None)
        );

        Assert.Contains("Không có AI CLI khả dụng", ex.Message);
    }

    private sealed class NeverRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new InvalidOperationException(
                "Runner must not be reached when no CLI is available."
            );
    }
}
