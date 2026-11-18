using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Diagnostics;

public sealed class RunnerCaptureTests
{
    [Fact]
    public async Task Runner_preserves_result_and_copies_redacted_artifacts_before_workspace_cleanup()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        var workspace = Path.Combine(rig.DirectoryPath, "workspace");
        Directory.CreateDirectory(Path.Combine(workspace, ".ai-run"));
        var original = new AiCliResult(
            0,
            "opaque-value-credential",
            "safe error",
            false,
            TimeSpan.FromSeconds(1),
            false
        );
        var fake = new ScriptedDiagnosticsRunner
        {
            Behavior = async (request, ct) =>
            {
                await File.WriteAllTextAsync(
                    Path.Combine(workspace, ".ai-run", "result.json"),
                    "{\"value\":\"opaque-value-credential\"}",
                    ct
                );
                await File.WriteAllTextAsync(
                    Path.Combine(workspace, ".ai-run", "changes.patch"),
                    "diff --git a/a b/a\n+opaque-value-credential\n",
                    ct
                );
                request.ObserveOutput?.Invoke("stdout", original.Stdout);
                request.ObserveOutput?.Invoke("stderr", original.Stderr);
                return original;
            },
        };
        var request = new AiCliRequest(
            "fake",
            "model",
            "do task",
            workspace,
            TimeSpan.FromSeconds(30),
            Env: new Dictionary<string, string> { ["MY_SECRET"] = "opaque-value-credential" }
        )
        {
            CaptureContext = rig.Context,
        };
        var result = await rig.Wrap(fake).RunAsync(request, default);
        Assert.Equal(original.Stdout, result.Stdout);
        Assert.Equal(original.ExitCode, result.ExitCode);
        Assert.Single(result.Capture()!.SensitiveValues);
        Assert.Equal(1, fake.Calls);
        Directory.Delete(workspace, true);
        var transcript = await rig.TextAsync("transcript.jsonl");
        Assert.DoesNotContain("opaque-value-credential", transcript);
        Assert.Contains("exit=0", transcript);
        Assert.DoesNotContain("opaque-value-credential", await rig.TextAsync("result.json"));
        Assert.DoesNotContain("opaque-value-credential", await rig.TextAsync("changes.patch"));
    }

    [Fact]
    public async Task Prompt_optout_does_not_leak_prompt_through_command_metadata()
    {
        using var rig = new DiagnosticsRig(o => o.CapturePrompt = false);
        await rig.SeedAsync();
        var fake = new ScriptedDiagnosticsRunner();
        await rig.Wrap(fake)
            .RunAsync(
                new(
                    "fake",
                    "model",
                    "private-instruction-value",
                    rig.DirectoryPath,
                    TimeSpan.FromSeconds(30)
                )
                {
                    CaptureContext = rig.Context,
                },
                default
            );
        var text = await rig.TextAsync("transcript.jsonl");
        Assert.DoesNotContain("private-instruction-value", text);
        Assert.DoesNotContain("\"Kind\":\"prompt\"", text);
        Assert.Contains("argv and environment values omitted", text);
    }

    [Fact]
    public async Task Cancellation_seals_captured_events_without_swallowing_cancellation()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new ScriptedDiagnosticsRunner
        {
            Behavior = async (request, ct) =>
            {
                entered.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    request.ObserveOutput?.Invoke("stderr", "interrupted output");
                    throw;
                }
                return new(0, "", "", false, TimeSpan.Zero, false);
            },
        };
        using var stop = new CancellationTokenSource();
        var running = rig.Wrap(fake)
            .RunAsync(
                new("fake", "model", "prompt", rig.DirectoryPath, TimeSpan.FromSeconds(30))
                {
                    CaptureContext = rig.Context,
                },
                stop.Token
            );
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        var page = await rig.Writer.ReadAsync(rig.Context, 0, 100, default);
        Assert.True(page.Sealed);
        Assert.Equal("cancelled", page.Items[^1].Text);
        Assert.Contains(page.Items, e => e.Text == "interrupted output");
    }

    [Fact]
    public async Task Storage_failure_cannot_retry_or_change_the_CLI_result()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        Directory.CreateDirectory(rig.DirectoryPath);
        rig.Options.RootPath = Path.Combine(rig.DirectoryPath, "not-a-directory");
        await File.WriteAllTextAsync(rig.Options.RootPath, "blocked");
        var fake = new ScriptedDiagnosticsRunner
        {
            Behavior = (_, _) =>
                Task.FromResult(
                    new AiCliResult(7, "output", "failure", false, TimeSpan.Zero, false)
                ),
        };
        var result = await rig.Wrap(fake)
            .RunAsync(
                new("fake", "model", "prompt", rig.DirectoryPath, TimeSpan.FromSeconds(30))
                {
                    CaptureContext = rig.Context,
                },
                default
            );
        Assert.Equal(7, result.ExitCode);
        Assert.Equal("failure", result.Stderr);
        Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task Validation_artifacts_are_numbered_immutable_and_redacted()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        var capture = rig.Services.GetRequiredService<IRunArtifactCapture>();
        await capture.CaptureValidationAsync(
            rig.Context,
            new { Passed = false, Output = "Bearer " + new string('a', 30) },
            default
        );
        await capture.CaptureValidationAsync(
            rig.Context,
            new { Passed = true, Output = "success" },
            default
        );
        Assert.DoesNotContain(new string('a', 30), await rig.TextAsync("validation-1.json"));
        Assert.Contains("success", await rig.TextAsync("validation-2.json"));
    }

    [Fact]
    public async Task Real_fake_process_output_split_between_pipe_reads_is_redacted_only_after_stream_completion()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        var options = new AiCliOptions { MaxOutputBytes = 4096 };
        options.Providers["fake"] = new();
        var process = new ProcessAiCliRunner(
            new Monitor(options),
            [new ShellAdapter()],
            NullLogger<ProcessAiCliRunner>.Instance
        );
        var script =
            "printf 'sk-'; sleep 0.1; printf 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'; printf '\\n'";
        var result = await rig.Wrap(process)
            .RunAsync(
                new("fake", "model", script, rig.DirectoryPath, TimeSpan.FromSeconds(5))
                {
                    CaptureContext = rig.Context,
                },
                default
            );
        Assert.Equal(0, result.ExitCode);
        var text = await rig.TextAsync("transcript.jsonl");
        Assert.DoesNotContain("sk-" + new string('a', 30), text);
        Assert.Contains("REDACTED", text);
    }

    [Fact]
    public async Task Host_process_capture_omits_clipped_output_instead_of_a_partial_credential()
    {
        if (OperatingSystem.IsWindows())
            return;
        var observed = new List<string>();
        var result = await HostProcessExecutor.RunAsync(
            new HostProcessSpec(
                "/bin/sh",
                ["-c", "printf 'opaque-credential-value'"],
                Path.GetTempPath(),
                new Dictionary<string, string>(),
                null,
                8,
                TimeSpan.FromSeconds(5)
            )
            {
                ObserveOutput = (_, text) => observed.Add(text),
            },
            new HostProcessHooks(),
            NullLogger.Instance,
            default
        );
        Assert.True(result.Truncated);
        Assert.Contains(
            observed,
            value => value.Contains("output omitted", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            observed,
            value => value.Contains("opaque", StringComparison.Ordinal)
        );
    }

    private sealed class ShellAdapter : IAiCliAdapter
    {
        public string Name => "fake";

        public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options) =>
            new("/bin/sh", ["-c", request.Prompt], null, new Dictionary<string, string>());
    }

    private sealed class Monitor(AiCliOptions options) : IOptionsMonitor<AiCliOptions>
    {
        public AiCliOptions CurrentValue => options;

        public AiCliOptions Get(string? name) => options;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }
}
