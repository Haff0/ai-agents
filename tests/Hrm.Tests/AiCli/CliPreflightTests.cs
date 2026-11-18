using System.Diagnostics;
using Hrm.Application.Abstractions.AiCli;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

/// <summary>
/// Preflight với CLI giả: provider trỏ vào cmd.exe /c (Windows) hoặc /bin/sh -c (nơi khác) qua <c>VersionArgs</c>,
/// nên không cần AI CLI thật. Riêng "CLI đủ" còn thử với <c>dotnet --version</c> thật.
/// </summary>
public class CliPreflightTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    private static AiCliProviderOptions Shell(string windows, string unix) =>
        new()
        {
            Executable = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            VersionArgs =
            {
                OperatingSystem.IsWindows() ? "/c" : "-c",
                OperatingSystem.IsWindows() ? windows : unix,
            },
        };

    private static AiCliProviderOptions Missing() =>
        new() { Executable = "hrm-no-such-cli-" + Guid.NewGuid().ToString("N") };

    private sealed class TestOptionsMonitor : IOptionsMonitor<AiCliOptions>
    {
        public TestOptionsMonitor(AiCliOptions value) => CurrentValue = value;

        public AiCliOptions CurrentValue { get; }

        public AiCliOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }

    private static CliPreflight Preflight(AiCliOptions options) =>
        new(
            new TestOptionsMonitor(options),
            new IAiCliAdapter[]
            {
                new ClaudeCliAdapter(),
                new CodexCliAdapter(),
                new GeminiCliAdapter(),
            }
        );

    // ---- Probe một CLI ----

    [Fact]
    public async Task Probe_PresentCli_IsAvailableWithVersion()
    {
        var result = await CliPreflight.ProbeAsync(
            "claude",
            Shell("echo claude-fake 9.9.9", "echo claude-fake 9.9.9"),
            Generous,
            CancellationToken.None
        );

        Assert.True(result.Available, result.Error);
        Assert.Equal("claude-fake 9.9.9", result.Version);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Probe_RealProcess_DotnetVersion_IsAvailable()
    {
        var provider = new AiCliProviderOptions { Executable = "dotnet" };

        var result = await CliPreflight.ProbeAsync(
            "dotnet",
            provider,
            Generous,
            CancellationToken.None
        );

        Assert.True(result.Available, result.Error);
        Assert.Matches(@"^\d+\.\d+\.\d+", result.Version);
    }

    [Fact]
    public async Task Probe_MissingExecutable_IsUnavailableWithClearReason()
    {
        var provider = Missing();

        var result = await CliPreflight.ProbeAsync(
            "claude",
            provider,
            Generous,
            CancellationToken.None
        );

        Assert.False(result.Available);
        Assert.Null(result.Version);
        Assert.Contains("không chạy được", result.Error);
        Assert.Contains(provider.Executable, result.Error);
    }

    [Fact]
    public async Task Probe_EmptyExecutable_FallsBackToCliName()
    {
        // Không cấu hình Executable thì dùng tên CLI (giống adapter); tên này không tồn tại nên phải báo thiếu, không ném.
        var cli = "hrm-no-such-cli-" + Guid.NewGuid().ToString("N");

        var result = await CliPreflight.ProbeAsync(
            cli,
            new AiCliProviderOptions(),
            Generous,
            CancellationToken.None
        );

        Assert.False(result.Available);
        Assert.Equal(cli, result.Executable);
    }

    [Fact]
    public async Task Probe_NonZeroExit_IsUnavailableWithExitCodeAndStderr()
    {
        var result = await CliPreflight.ProbeAsync(
            "codex",
            Shell("echo boom 1>&2 & exit /b 3", "echo boom 1>&2; exit 3"),
            Generous,
            CancellationToken.None
        );

        Assert.False(result.Available);
        Assert.Contains("mã 3", result.Error);
        Assert.Contains("boom", result.Error);
    }

    [Fact]
    public async Task Probe_ErrorOutput_IsRedacted()
    {
        var result = await CliPreflight.ProbeAsync(
            "gemini",
            Shell(
                "echo api_key=abcd1234efgh 1>&2 & exit /b 1",
                "echo api_key=abcd1234efgh 1>&2; exit 1"
            ),
            Generous,
            CancellationToken.None
        );

        Assert.False(result.Available);
        Assert.DoesNotContain("abcd1234efgh", result.Error);
        Assert.Contains("[REDACTED]", result.Error);
    }

    [Fact]
    public async Task Probe_HangingCli_TimesOutAndKillsTree()
    {
        var sw = Stopwatch.StartNew();

        var result = await CliPreflight.ProbeAsync(
            "claude",
            Shell("ping -n 60 127.0.0.1 >nul", "sleep 60"),
            TimeSpan.FromMilliseconds(800),
            CancellationToken.None
        );

        sw.Stop();
        Assert.False(result.Available);
        Assert.Contains("không kết thúc", result.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Preflight took {sw.Elapsed}");
    }

    [Fact]
    public async Task Probe_UnconfiguredProvider_IsUnavailable()
    {
        var result = await CliPreflight.ProbeAsync(
            "claude",
            null,
            Generous,
            CancellationToken.None
        );

        Assert.False(result.Available);
        Assert.Contains("AiCli:Providers:claude", result.Error);
    }

    [Fact]
    public async Task Probe_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CliPreflight.ProbeAsync(
                "claude",
                Shell("ping -n 60 127.0.0.1 >nul", "sleep 60"),
                Generous,
                cts.Token
            )
        );
    }

    // ---- Probe tất cả adapter ----

    [Fact]
    public async Task ProbeAll_ReportsEachAdapter_MissingAndPresent()
    {
        var options = new AiCliOptions { PreflightTimeoutSeconds = 30 };
        options.Providers["claude"] = Shell("echo claude 1.0.0", "echo claude 1.0.0");
        options.Providers["codex"] = Missing();
        // gemini: không có section cấu hình.

        var results = await Preflight(options).ProbeAllAsync(CancellationToken.None);

        Assert.Equal(new[] { "claude", "codex", "gemini" }, results.Select(r => r.Cli));
        Assert.True(results[0].Available, results[0].Error);
        Assert.False(results[1].Available);
        Assert.False(results[2].Available);
        Assert.Contains("chưa cấu hình", results[2].Error);
    }

    [Fact]
    public async Task ProbeAll_FeedsRegistry_OnlyAvailableCliIsUsable()
    {
        var options = new AiCliOptions { PreflightTimeoutSeconds = 30 };
        options.Providers["claude"] = Shell("echo claude 1.0.0", "echo claude 1.0.0");
        options.Providers["codex"] = Missing();
        var registry = new CliAvailabilityRegistry();

        registry.Report(await Preflight(options).ProbeAllAsync(CancellationToken.None));

        Assert.True(registry.HasProbed);
        Assert.True(registry.AnyAvailable);
        Assert.True(registry.IsAvailable("claude"));
        Assert.True(registry.IsAvailable("CLAUDE"));
        Assert.False(registry.IsAvailable("codex"));
        Assert.False(registry.IsAvailable("gemini"));
        Assert.False(registry.IsAvailable("not-an-adapter"));
    }

    // ---- Registry ----

    [Fact]
    public void Registry_BeforePreflight_TreatsEverythingAsAvailable()
    {
        var registry = new CliAvailabilityRegistry();

        Assert.False(registry.HasProbed);
        Assert.True(registry.AnyAvailable);
        Assert.True(registry.IsAvailable("claude"));
        Assert.True(registry.IsAvailable("anything"));
        Assert.Empty(registry.Results);
    }

    [Fact]
    public void Registry_AllMissing_NoneAvailable()
    {
        var registry = new CliAvailabilityRegistry();

        registry.Report(
            new[]
            {
                new CliProbeResult("claude", "claude", false, null, "x"),
                new CliProbeResult("codex", "codex", false, null, "y"),
            }
        );

        Assert.True(registry.HasProbed);
        Assert.False(registry.AnyAvailable);
        Assert.False(registry.IsAvailable("claude"));
        Assert.Equal(2, registry.Results.Count);
    }

    // ---- Môi trường con ----

    [Fact]
    public void BuildEnvironment_EmptyWhitelistedValue_IsNotForwarded()
    {
        // Unix: biến đặt rỗng (compose `KEY=${KEY:-}`) không được chuyển cho CLI. Windows coi đặt rỗng là xóa biến.
        const string name = "HRM_AICLI_TEST_EMPTY";
        Environment.SetEnvironmentVariable(name, string.Empty);
        try
        {
            var provider = new AiCliProviderOptions { EnvWhitelist = { name } };
            var request = new AiCliRequest("claude", "m", "p", ".", TimeSpan.FromSeconds(1));
            var invocation = new AiCliInvocation(
                "x",
                Array.Empty<string>(),
                null,
                new Dictionary<string, string>()
            );

            var env = ProcessAiCliRunner.BuildEnvironment(provider, request, invocation);

            Assert.False(env.ContainsKey(name));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Probe_UsesWhitelistedEnvironmentOnly()
    {
        Environment.SetEnvironmentVariable("HRM_PREFLIGHT_LEAK", "leak-value");
        Environment.SetEnvironmentVariable("HRM_PREFLIGHT_ALLOWED", "allowed-value");
        try
        {
            var provider = Shell(
                "echo leak=%HRM_PREFLIGHT_LEAK% allowed=%HRM_PREFLIGHT_ALLOWED%",
                "echo leak=$HRM_PREFLIGHT_LEAK allowed=$HRM_PREFLIGHT_ALLOWED"
            );
            provider.EnvWhitelist.Add("HRM_PREFLIGHT_ALLOWED");

            var result = await CliPreflight.ProbeAsync(
                "claude",
                provider,
                Generous,
                CancellationToken.None
            );

            Assert.True(result.Available, result.Error);
            Assert.DoesNotContain("leak-value", result.Version);
            Assert.Contains("allowed=allowed-value", result.Version);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_PREFLIGHT_LEAK", null);
            Environment.SetEnvironmentVariable("HRM_PREFLIGHT_ALLOWED", null);
        }
    }
}
