using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Diagnostics;

/// <summary>The outer provider-aware marker and admission callback remain intact; capture never retries a CLI invocation.</summary>
public sealed class TranscriptAiCliRunner(
    IAiCliRunner inner,
    IRunTranscriptWriter writer,
    IRunArtifactCapture artifacts,
    IOutputRedactor redactor,
    RunDiagnosticsOptions options,
    ILogger<TranscriptAiCliRunner> logger
) : IProviderAwareAiCliRunner
{
    private static readonly string[] SecretKeyMarkers = { "KEY", "TOKEN", "SECRET", "PASSWORD" };

    public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        if (!options.Enabled || request.Capture() is not { } context)
            return await inner.RunAsync(request, ct);
        context = context with { SensitiveValues = SensitiveValuesOf(context, request) };
        request = request with { Prompt = redactor.Redact(UntrustedData.Sanitize(request.Prompt)) };
        await using var session = await writer.StartAsync(context, ct);
        if (session is null)
            return await inner.RunAsync(request, ct);
        AppendStart(session, request);
        var (observed, gate) = (new HashSet<string>(StringComparer.Ordinal), new object());
        var previous = request.ObserveOutput;
        request = request with
        {
            ObserveOutput = (kind, text) =>
            {
                lock (gate)
                {
                    observed.Add(kind);
                    Append(session, kind, text);
                }
                try
                {
                    previous?.Invoke(kind, text);
                }
                catch { }
            },
        };
        var status = "failed";
        try
        {
            var result = await inner.RunAsync(request, ct);
            status = StatusOf(result);
            lock (gate)
                AppendUnobservedOutput(session, observed, result);
            Append(
                session,
                "status",
                $"exit={result.ExitCode}; timedOut={result.TimedOut}; invocationStarted={result.InvocationStarted}"
            );
            return result with { CaptureContext = context };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            status = "cancelled";
            throw;
        }
        finally
        {
            await FinishAsync(session, context, request.WorkDir, status);
        }
    }

    /// <summary>Giá trị nhạy cảm đã biết cộng với giá trị của các biến môi trường có tên chứa KEY/TOKEN/SECRET/PASSWORD.</summary>
    private static string[] SensitiveValuesOf(RunCaptureContext context, AiCliRequest request) =>
        context
            .SensitiveValues.Concat(
                (request.Env ?? new Dictionary<string, string>())
                    .Where(p =>
                        SecretKeyMarkers.Any(s =>
                            p.Key.Contains(s, StringComparison.OrdinalIgnoreCase)
                        )
                    )
                    .Select(p => p.Value)
            )
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Ghi transcript không bao giờ được làm hỏng lần chạy: lỗi chỉ để lại một cảnh báo.</summary>
    private void Append(IRunTranscriptSession session, string kind, string text)
    {
        try
        {
            session.Append(kind, text);
        }
        catch
        {
            logger.LogWarning("A run transcript event was omitted.");
        }
    }

    private void AppendStart(IRunTranscriptSession session, AiCliRequest request)
    {
        Append(session, "status", "starting");
        if (options.CapturePrompt)
            Append(session, "prompt", request.Prompt);
        Append(
            session,
            "command",
            "AI CLI: "
                + request.Cli
                + "; model: "
                + request.Model
                + "; argv and environment values omitted"
        );
    }

    private static string StatusOf(AiCliResult result) =>
        result.TimedOut ? "timed-out"
        : result.ExitCode == 0 ? "completed"
        : "failed";

    /// <summary>Stdout/stderr chưa được quan sát theo luồng thì ghi một lần từ kết quả cuối (hoặc báo bị cắt).</summary>
    private void AppendUnobservedOutput(
        IRunTranscriptSession session,
        HashSet<string> observed,
        AiCliResult result
    )
    {
        if (!observed.Contains("stdout"))
            Append(
                session,
                "stdout",
                result.Truncated ? "[output omitted: capture limit reached]" : result.Stdout
            );
        if (!observed.Contains("stderr"))
            Append(
                session,
                "stderr",
                result.Truncated ? "[output omitted: capture limit reached]" : result.Stderr
            );
    }

    private async Task FinishAsync(
        IRunTranscriptSession session,
        RunCaptureContext context,
        string workDir,
        string status
    )
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await artifacts.CaptureWorkspaceAsync(context, workDir, timeout.Token);
        }
        catch
        {
            logger.LogWarning("Final run artifact capture was incomplete.");
        }
        await session.CompleteAsync(status);
    }
}
