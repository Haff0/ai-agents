using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Providers;

/// <summary>Signals InvocationStarting only after admission; cancellation in the gate consumes no CLI budget.</summary>
public interface IProviderAwareAiCliRunner : IAiCliRunner { }

/// <summary>Thrown only after a physical attempt has recorded cost/failure and cleaned its workspace.</summary>
public sealed class ProviderExecutionException(
    ProviderFailure failure,
    Guid? runId = null,
    string role = "executor"
) : Exception(failure.Message)
{
    public string Role { get; } = role;
    public ProviderFailure Failure { get; } = failure;
    public Guid? RunId { get; } = runId;
}

public sealed record ProviderWait(
    Guid? RunId,
    ProviderFailure Failure,
    DateTime RetryAfterUtc,
    bool Waiting
);

public interface IProviderResilience
{
    IDisposable BeginOperation();
    Task<T> ExecuteAsync<T>(
        string role,
        RoutingDecision decision,
        Func<RoutingDecision, CancellationToken, Task<T>> attempt,
        Func<ProviderWait, CancellationToken, Task>? onWait,
        CancellationToken ct
    );
}

public interface IProviderFallbackRouter
{
    RoutingDecision? Next(
        RoutingDecision primary,
        RoutingDecision current,
        IReadOnlySet<string> visited
    );
}
