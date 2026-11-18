using Hrm.Application.Abstractions.Laya;
using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Laya;
using Hrm.Infrastructure.Laya;
using Hrm.Infrastructure.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Routing;

public class ShadowingComplexityTriageTests
{
    // ── helpers ────────────────────────────────────────────────────────────

    private sealed class FixedTriage(TriageResult? result) : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult(result);
    }

    private sealed class FakeLayaClient(LayaAskResponse? response) : ILayaClient
    {
        public LayaAskRequest? LastRequest { get; private set; }
        public int CallCount { get; private set; }

        public Task<LayaAskResponse?> AskAsync(LayaAskRequest request, CancellationToken ct)
        {
            LastRequest = request;
            CallCount++;
            return Task.FromResult(response);
        }

        public Task<bool> IsHealthyAsync(CancellationToken ct) =>
            Task.FromResult(response is not null);
    }

    private sealed class SlowLayaClient(TimeSpan delay) : ILayaClient
    {
        public Task<LayaAskResponse?> AskAsync(LayaAskRequest request, CancellationToken ct) =>
            Task.Delay(delay, ct)
                .ContinueWith(_ => (LayaAskResponse?)null, TaskContinuationOptions.None);

        public Task<bool> IsHealthyAsync(CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class CapturingShadowLogger : ILayaShadowLogger
    {
        private readonly TaskCompletionSource<LayaShadowLog> _tcs = new();

        public Task<LayaShadowLog> Captured => _tcs.Task;

        public Task LogAsync(LayaShadowLog entry, CancellationToken ct)
        {
            _tcs.TrySetResult(entry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<LayaShadowLog>> ExportAsync(
            DateTime? sinceUtc,
            int take,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<LayaShadowLog>>([]);
    }

    private static (ShadowingComplexityTriage triage, CapturingShadowLogger logger) Build(
        IComplexityTriage inner,
        ILayaClient laya
    )
    {
        var capLogger = new CapturingShadowLogger();
        var services = new ServiceCollection();
        services.AddSingleton<ILayaShadowLogger>(capLogger);
        var sp = services.BuildServiceProvider();

        var triage = new ShadowingComplexityTriage(
            inner,
            laya,
            sp.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ShadowingComplexityTriage>.Instance,
            Options.Create(new LayaOptions())
        );
        return (triage, capLogger);
    }

    private static LayaAskResponse Tier3Response() =>
        new(
            new Dictionary<string, LayaAnswer>
            {
                ["tier"] = new("T3", 0.87),
                ["risk"] = new("high", 0.72),
                ["complexity"] = new("4", 0.65),
            }
        );

    private static RoutingInput Input(string title = "Add OAuth login") =>
        new(title, "Implement OAuth 2.0 for the API", ["src/auth/OAuth.cs"]);

    // ── tests ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task HappyPath_ReturnLlmResult_AndLogShadow()
    {
        var llmResult = new TriageResult(3, ModelTier.T3, "high", true, 0.9, ["complex"]);
        var (triage, capLogger) = Build(
            new FixedTriage(llmResult),
            new FakeLayaClient(Tier3Response())
        );

        var result = await triage.TriageAsync(Input(), default);

        // Inner result must be returned unchanged
        Assert.Equal(llmResult, result);

        // Shadow log must eventually be written
        var log = await capLogger.Captured.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(log.LayaAvailable);
        Assert.Equal("T3", log.LayaTier);
        Assert.InRange(log.LayaConfidence!.Value, 0.8, 1.0);
        Assert.Equal("high", log.LayaRisk);
        Assert.Equal(4, log.LayaComplexity);
        Assert.Equal("T3", log.LlmTier);
        Assert.Equal(0.9, log.LlmConfidence);
        Assert.Equal(64, log.InputHash.Length); // SHA-256 hex
    }

    [Fact]
    public async Task LayaUnavailable_LogsWithAvailableFalse_LlmResultStillReturned()
    {
        var llmResult = new TriageResult(2, ModelTier.T2, "low", false, 0.75, []);
        var (triage, capLogger) = Build(new FixedTriage(llmResult), new FakeLayaClient(null));

        var result = await triage.TriageAsync(Input("Add endpoint"), default);

        Assert.Equal(llmResult, result);

        var log = await capLogger.Captured.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(log.LayaAvailable);
        Assert.Null(log.LayaTier);
        Assert.Equal("T2", log.LlmTier);
    }

    [Fact]
    public async Task LayaHangs_DoesNotBlockCriticalPath()
    {
        // Laya takes 10 s, but routing must return in < 1 s
        var (triage, _) = Build(
            new FixedTriage(new TriageResult(1, ModelTier.T1, "low", false, 0.8, [])),
            new SlowLayaClient(TimeSpan.FromSeconds(10))
        );

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await triage.TriageAsync(Input(), default);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"routing blocked for {sw.Elapsed}");
    }

    [Fact]
    public async Task InnerTriageReturnsNull_LogsUnknownTier_ReturnsNull()
    {
        var (triage, capLogger) = Build(new FixedTriage(null), new FakeLayaClient(Tier3Response()));

        var result = await triage.TriageAsync(Input(), default);

        Assert.Null(result);

        var log = await capLogger.Captured.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("unknown", log.LlmTier);
    }

    [Fact]
    public void SameInput_ProducesSameHash()
    {
        var input = Input("Add endpoint");

        var hash1 = ShadowingComplexityTriage.ComputeHash(input);
        var hash2 = ShadowingComplexityTriage.ComputeHash(input);

        Assert.Equal(hash1, hash2);
        Assert.Equal(64, hash1.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash1);
    }

    [Fact]
    public void DifferentInput_ProducesDifferentHash()
    {
        var h1 = ShadowingComplexityTriage.ComputeHash(Input("Add endpoint"));
        var h2 = ShadowingComplexityTriage.ComputeHash(Input("Refactor auth"));

        Assert.NotEqual(h1, h2);
    }

    [Fact]
    public void FileOrderDoesNotAffectHash()
    {
        var a = new RoutingInput("t", "d", ["z.cs", "a.cs"]);
        var b = new RoutingInput("t", "d", ["a.cs", "z.cs"]);

        Assert.Equal(
            ShadowingComplexityTriage.ComputeHash(a),
            ShadowingComplexityTriage.ComputeHash(b)
        );
    }
}

public class ShadowingDiWiringTests
{
    [Fact]
    public void LayaEnabled_WrapsWithShadowingTriage()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Laya:Enabled"] = "true",
                    ["Routing:TriageCacheMinutes"] = "0",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        services.AddLaya(config);
        services.AddSingleton<IAiCliRunner, FakeRunner>();
        services.AddComplexityRouting(config);
        services.AddSingleton<ITriageModel, CliTriageModel>();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<ShadowingComplexityTriage>(provider.GetRequiredService<IComplexityTriage>());
    }

    [Fact]
    public void LayaDisabled_NoShadowingWrapper()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Laya:Enabled"] = "false",
                    ["Routing:TriageCacheMinutes"] = "0",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        services.AddLaya(config);
        services.AddSingleton<IAiCliRunner, FakeRunner>();
        services.AddComplexityRouting(config);
        services.AddSingleton<ITriageModel, CliTriageModel>();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<LlmComplexityTriage>(provider.GetRequiredService<IComplexityTriage>());
    }

    private sealed class FakeRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
