using System.Diagnostics;
using ConnectAI.Abstractions;

namespace AgentGateway;

public sealed record Attempt(string Connection, string Outcome, string? Detail, long Milliseconds);

public sealed record RunInput(
    string ComboName,
    ComboOptions Combo,
    AiTextRequest Request,
    PolicyContext Policy
);

public sealed record RunResult(
    bool Ok,
    string Combo,
    Sensitivity Sensitivity,
    bool EscalatedBySecretScan,
    bool PolicyBlocked,
    string? Connection,
    Tier? Tier,
    string? Model,
    string? Text,
    AiUsage? Usage,
    IReadOnlyList<Attempt> Attempts,
    long TotalMilliseconds
);

/// <summary>Runs one prompt through the steps of a combo until one answers. Failed steps open a circuit.</summary>
public sealed class ComboExecutor(
    IAiConnectionFactory connections,
    FreeModelResolver freeModels,
    TimeProvider clock
)
{
    public async Task<RunResult> RunAsync(RunInput input, GatewayState state, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var attempts = new List<Attempt>();
        var candidates = ComboRouter.Rank(
            input.ComboName,
            input.Combo,
            state,
            Now(),
            advanceCursor: true,
            input.Policy
        );

        foreach (var candidate in candidates)
        {
            if (!candidate.Eligible)
            {
                attempts.Add(
                    new Attempt(candidate.Step.Connection, "skipped", candidate.Reason, 0)
                );
                continue;
            }

            var (attempt, result) = await TryStepAsync(candidate.Step, input, state, ct);
            attempts.Add(attempt);
            if (result is not null)
                return Succeeded(input, candidate.Step, result, attempts, watch);
        }

        return Failed(input, candidates, attempts, watch);
    }

    private async Task<(Attempt Attempt, AiTextResult? Result)> TryStepAsync(
        StepOptions step,
        RunInput input,
        GatewayState state,
        CancellationToken ct
    )
    {
        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(input.Combo.StepTimeoutSeconds));
        try
        {
            // Check and count in one step, so parallel jobs cannot both pass the last free call of a limit.
            string? denied;
            lock (state)
            {
                denied = PolicyGuard.Deny(step, input.Policy, state, Now());
                if (denied is null)
                    state.CountCall(step.Connection, Now());
            }
            if (denied is not null)
                return (new Attempt(step.Connection, "skipped", denied, 0), null);

            var model = await ChooseModelAsync(step, input.Policy.Options, state, timeout.Token);
            var client = connections.Get(step.Connection);
            var result = await client.GenerateAsync(
                input.Request with
                {
                    Model = model ?? input.Request.Model,
                },
                timeout.Token
            );
            state.Close(step.Connection);
            return (new Attempt(step.Connection, "ok", null, watch.ElapsedMilliseconds), result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failure = FailurePolicy.Classify(ex, Now());
            state.Open(step.Connection, failure.Reason, failure.OpenUntilUtc);
            return (
                new Attempt(step.Connection, "failed", failure.Reason, watch.ElapsedMilliseconds),
                null
            );
        }
    }

    private async Task<string?> ChooseModelAsync(
        StepOptions step,
        PolicyOptions policy,
        GatewayState state,
        CancellationToken ct
    )
    {
        if (
            !string.Equals(
                step.Model,
                StepOptions.AutoFreeModel,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return step.Model;

        // A free model is never guessed: when none can be confirmed the step fails instead of falling back to a paid one.
        return await freeModels.ResolveAsync(step.Connection, policy, state, ct)
            ?? throw new InvalidOperationException(
                $"No model with zero price could be confirmed for '{step.Connection}'."
            );
    }

    private static RunResult Succeeded(
        RunInput input,
        StepOptions step,
        AiTextResult result,
        List<Attempt> attempts,
        Stopwatch watch
    ) =>
        new(
            true,
            input.ComboName,
            input.Policy.Effective,
            input.Policy.EscalatedBySecretScan,
            false,
            step.Connection,
            step.Tier,
            result.Model,
            result.Text,
            result.Usage,
            attempts,
            watch.ElapsedMilliseconds
        );

    private static RunResult Failed(
        RunInput input,
        IReadOnlyList<Candidate> candidates,
        List<Attempt> attempts,
        Stopwatch watch
    ) =>
        new(
            false,
            input.ComboName,
            input.Policy.Effective,
            input.Policy.EscalatedBySecretScan,
            candidates.Count > 0 && candidates.All(c => c.PolicyDenied),
            null,
            null,
            null,
            null,
            null,
            attempts,
            watch.ElapsedMilliseconds
        );

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
