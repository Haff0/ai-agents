using System.Diagnostics;
using Hrm.Application.Abstractions.AiCli;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

/// <summary>
/// Runner tests with a fake CLI: <see cref="FakeAdapter"/> runs a shell one-liner
/// (cmd.exe /c on Windows, /bin/sh -c elsewhere) so no real AI CLI is needed.
/// </summary>
public class ProcessAiCliRunnerTests
{
    private const string FakeCli = "fake";

    private sealed class FakeAdapter : IAiCliAdapter
    {
        public string Name => FakeCli;

        public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
        {
            // The "prompt" is the shell script for the fake CLI.
            var (exe, flag) = OperatingSystem.IsWindows() ? ("cmd.exe", "/c") : ("/bin/sh", "-c");
            return new AiCliInvocation(
                exe,
                new[] { flag, request.Prompt },
                null,
                new Dictionary<string, string>()
            );
        }
    }

    private sealed class TestOptionsMonitor : IOptionsMonitor<AiCliOptions>
    {
        public TestOptionsMonitor(AiCliOptions value) => CurrentValue = value;

        public AiCliOptions CurrentValue { get; }

        public AiCliOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }

    private static ProcessAiCliRunner CreateRunner(
        int maxOutputBytes = 1_000_000,
        params string[] envWhitelist
    )
    {
        var options = new AiCliOptions { MaxOutputBytes = maxOutputBytes };
        options.Providers[FakeCli] = new AiCliProviderOptions
        {
            EnvWhitelist = envWhitelist.ToList(),
        };
        return new ProcessAiCliRunner(
            new TestOptionsMonitor(options),
            new IAiCliAdapter[] { new FakeAdapter(), new ClaudeCliAdapter() },
            NullLogger<ProcessAiCliRunner>.Instance
        );
    }

    private static AiCliRequest Script(
        string windows,
        string unix,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? env = null
    ) =>
        new(
            FakeCli,
            "fake-model",
            OperatingSystem.IsWindows() ? windows : unix,
            Path.GetTempPath(),
            timeout ?? TimeSpan.FromSeconds(30),
            null,
            env
        );

    private static AiCliRequest Sleep(TimeSpan timeout) =>
        Script("ping -n 60 127.0.0.1 >nul", "sleep 60", timeout);

    [Fact]
    public async Task Success_CapturesStdout()
    {
        var result = await CreateRunner()
            .RunAsync(Script("echo hello-cli", "echo hello-cli"), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello-cli", result.Stdout.Trim());
        Assert.False(result.TimedOut);
        Assert.False(result.Truncated);
        Assert.True(result.Duration > TimeSpan.Zero);
    }

    [Fact]
    public async Task RealProcess_DotnetVersion_Succeeds()
    {
        var options = new AiCliOptions();
        options.Providers["dotnet"] = new AiCliProviderOptions();
        var runner = new ProcessAiCliRunner(
            new TestOptionsMonitor(options),
            new IAiCliAdapter[] { new DotnetVersionAdapter() },
            NullLogger<ProcessAiCliRunner>.Instance
        );

        var result = await runner.RunAsync(
            new AiCliRequest(
                "dotnet",
                "n/a",
                "ignored",
                Path.GetTempPath(),
                TimeSpan.FromSeconds(60)
            ),
            CancellationToken.None
        );

        Assert.Equal(0, result.ExitCode);
        Assert.Matches(@"^\d+\.\d+\.\d+", result.Stdout.Trim());
    }

    private sealed class DotnetVersionAdapter : IAiCliAdapter
    {
        public string Name => "dotnet";

        public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options) =>
            new("dotnet", new[] { "--version" }, request.Prompt, new Dictionary<string, string>());
    }

    [Fact]
    public async Task NonZeroExitCode_IsReported_WithStderr()
    {
        var result = await CreateRunner()
            .RunAsync(
                Script("echo boom 1>&2 & exit /b 3", "echo boom 1>&2; exit 3"),
                CancellationToken.None
            );

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("boom", result.Stderr);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task SecretOutputIsRedactedAtTheProcessBoundaryWithoutChangingExitOrDuration()
    {
        const string token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        var result = await CreateRunner()
            .RunAsync(
                Script(
                    "echo %HRM_EMIT% & echo %HRM_EMIT% 1>&2",
                    "echo $HRM_EMIT; echo $HRM_EMIT >&2",
                    env: new Dictionary<string, string> { ["HRM_EMIT"] = token }
                ),
                default
            );
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Duration > TimeSpan.Zero);
        Assert.DoesNotContain(token, result.Stdout);
        Assert.DoesNotContain(token, result.Stderr);
        Assert.Contains("[REDACTED]", result.Stdout);
        Assert.Contains("[REDACTED]", result.Stderr);
    }

    [Fact]
    public async Task SecretTaskDataIsRemovedBeforeAdapterBuildsProviderInput()
    {
        var adapter = new CapturePromptAdapter();
        var options = new AiCliOptions();
        options.Providers[FakeCli] = new AiCliProviderOptions();
        var runner = new ProcessAiCliRunner(
            new TestOptionsMonitor(options),
            new[] { adapter },
            NullLogger<ProcessAiCliRunner>.Instance
        );
        await runner.RunAsync(
            Script("", "") with
            {
                Prompt = "task data AKIAABCDEFGHIJKLMNOP",
            },
            default
        );
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", adapter.Prompt);
        Assert.Contains("[REDACTED]", adapter.Prompt);
    }

    private sealed class CapturePromptAdapter : IAiCliAdapter
    {
        public string Name => FakeCli;
        public string Prompt = "";

        public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
        {
            Prompt = request.Prompt;
            return OperatingSystem.IsWindows()
                ? new(
                    "cmd.exe",
                    new[] { "/c", "echo okay" },
                    null,
                    new Dictionary<string, string>()
                )
                : new(
                    "/bin/sh",
                    new[] { "-c", "echo okay" },
                    null,
                    new Dictionary<string, string>()
                );
        }
    }

    [Fact]
    public async Task Timeout_KillsProcessTree_AndReturnsQuickly()
    {
        var sw = Stopwatch.StartNew();

        var result = await CreateRunner()
            .RunAsync(Sleep(TimeSpan.FromMilliseconds(800)), CancellationToken.None);

        sw.Stop();
        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Runner took {sw.Elapsed}");
    }

    [Fact]
    public async Task Cancellation_KillsProcess_AndThrows()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateRunner().RunAsync(Sleep(TimeSpan.FromSeconds(60)), cts.Token)
        );

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Runner took {sw.Elapsed}");
    }

    [Fact]
    public async Task Cancellation_KillsGrandchildProcess()
    {
        var childName = OperatingSystem.IsWindows() ? "PING" : "sleep";
        var before = Process.GetProcessesByName(childName).Select(p => p.Id).ToHashSet();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateRunner()
                .RunAsync(
                    Script("ping -n 60 127.0.0.1 >nul", "sleep 60; true", TimeSpan.FromSeconds(60)),
                    cts.Token
                )
        );

        var deadline = DateTime.UtcNow.AddSeconds(5);
        List<int> leaked;
        do
        {
            leaked = Process
                .GetProcessesByName(childName)
                .Select(p => p.Id)
                .Where(id => !before.Contains(id))
                .ToList();
            if (leaked.Count == 0)
            {
                break;
            }

            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);

        Assert.Empty(leaked);
    }

    [Fact]
    public async Task Timeout_KillsGrandchildProcess()
    {
        var childName = OperatingSystem.IsWindows() ? "PING" : "sleep";
        var before = Process.GetProcessesByName(childName).Select(p => p.Id).ToHashSet();

        var result = await CreateRunner()
            .RunAsync(
                Script(
                    "ping -n 61 127.0.0.1 >nul",
                    "sleep 61; true",
                    TimeSpan.FromMilliseconds(1500)
                ),
                CancellationToken.None
            );
        Assert.True(result.TimedOut);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        List<int> leaked;
        do
        {
            leaked = Process
                .GetProcessesByName(childName)
                .Select(p => p.Id)
                .Where(id => !before.Contains(id))
                .ToList();
            if (leaked.Count == 0)
            {
                break;
            }

            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);

        Assert.Empty(leaked);
    }

    [Fact]
    public async Task OutputOverLimit_IsTruncated()
    {
        const string line = "0123456789012345678901234567890123456789";
        var result = await CreateRunner(maxOutputBytes: 1000)
            .RunAsync(
                Script(
                    $"for /L %i in (1,1,500) do @echo {line}",
                    $"i=0; while [ $i -lt 500 ]; do echo {line}; i=$((i+1)); done"
                ),
                CancellationToken.None
            );

        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Truncated);
        Assert.Equal(1000, result.Stdout.Length);
        Assert.StartsWith(line, result.Stdout);
    }

    [Fact]
    public async Task UnknownCli_ThrowsInvalidOperation()
    {
        var request = Script("echo x", "echo x") with { Cli = "not-configured" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateRunner().RunAsync(request, CancellationToken.None)
        );
        Assert.Contains("not-configured", ex.Message);
    }

    [Fact]
    public async Task ConfiguredCli_WithoutAdapter_ThrowsInvalidOperation()
    {
        var options = new AiCliOptions();
        options.Providers["orphan"] = new AiCliProviderOptions();
        var runner = new ProcessAiCliRunner(
            new TestOptionsMonitor(options),
            Array.Empty<IAiCliAdapter>(),
            NullLogger<ProcessAiCliRunner>.Instance
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(
                Script("echo x", "echo x") with
                {
                    Cli = "orphan",
                },
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task Environment_OnlyWhitelistBaselineAndRequestVars()
    {
        Environment.SetEnvironmentVariable("HRM_AICLI_TEST_LEAK", "leak-value");
        Environment.SetEnvironmentVariable("HRM_AICLI_TEST_ALLOWED", "allowed-value");
        try
        {
            var runner = CreateRunner(1_000_000, "HRM_AICLI_TEST_ALLOWED");
            var env = new Dictionary<string, string> { ["HRM_AICLI_TEST_REQ"] = "req-value" };

            var result = await runner.RunAsync(
                Script("set", "env", env: env),
                CancellationToken.None
            );

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("HRM_AICLI_TEST_LEAK", result.Stdout);
            Assert.DoesNotContain("leak-value", result.Stdout);
            Assert.Contains("HRM_AICLI_TEST_ALLOWED=allowed-value", result.Stdout);
            Assert.Contains("HRM_AICLI_TEST_REQ=req-value", result.Stdout);
            Assert.Contains("PATH=", result.Stdout, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_AICLI_TEST_LEAK", null);
            Environment.SetEnvironmentVariable("HRM_AICLI_TEST_ALLOWED", null);
        }
    }

    [Fact]
    public void BuildEnvironment_RequestEnvOverridesWhitelist()
    {
        Environment.SetEnvironmentVariable("HRM_AICLI_TEST_OVR", "parent");
        try
        {
            var provider = new AiCliProviderOptions
            {
                EnvWhitelist = { "HRM_AICLI_TEST_OVR", "HRM_AICLI_TEST_MISSING" },
            };
            var request = new AiCliRequest(
                FakeCli,
                "m",
                "p",
                ".",
                TimeSpan.FromSeconds(1),
                Env: new Dictionary<string, string> { ["HRM_AICLI_TEST_OVR"] = "request" }
            );
            var invocation = new AiCliInvocation(
                "x",
                Array.Empty<string>(),
                null,
                new Dictionary<string, string>()
            );

            var env = ProcessAiCliRunner.BuildEnvironment(provider, request, invocation);

            Assert.Equal("request", env["HRM_AICLI_TEST_OVR"]);
            Assert.False(env.ContainsKey("HRM_AICLI_TEST_MISSING"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_AICLI_TEST_OVR", null);
        }
    }
}
