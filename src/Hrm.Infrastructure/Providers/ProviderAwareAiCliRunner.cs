using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Providers;

/// <summary>Exactly one invocation, or a structured non-invocation when the gate is closed.</summary>
public sealed class ProviderAwareAiCliRunner(
    IAiCliRunner inner,
    IProviderGate gate,
    IProviderErrorClassifier classifier,
    TimeProvider time,
    ILogger<ProviderAwareAiCliRunner> logger
) : IProviderAwareAiCliRunner
{
    public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        var admission = await gate.EnterAsync(request.Cli, ct);
        if (admission.Rejection is { } denied)
            return new(-2, "", denied.Message, false, TimeSpan.Zero, false)
            {
                ProviderFailure = denied,
                InvocationStarted = false,
            };
        using var lease = admission.Lease!;
        ct.ThrowIfCancellationRequested();
        request.InvocationStarting?.Invoke();
        var result = await inner.RunAsync(request, ct);
        var failure = classifier.Classify(request.Cli, result, time.GetUtcNow().UtcDateTime);
        lease.Report(failure, result.ExitCode == 0 && !result.TimedOut && failure is null);
        if (failure?.Kind == ProviderFailureKind.AuthExpired)
            logger.LogError(
                "AI provider {Cli} authentication expired or is invalid; operator login/credential repair is required. No automatic login or auth retry.",
                request.Cli
            );
        return result with { ProviderFailure = failure };
    }
}
