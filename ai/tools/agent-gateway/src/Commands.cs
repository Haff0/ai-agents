using ConnectAI.Abstractions;

namespace AgentGateway;

/// <summary>One method per CLI command. Each returns the process exit code and prints one JSON document.</summary>
public static class Commands
{
    public const int ExitOk = 0;
    public const int ExitAllFailed = 1;
    public const int ExitBadConfig = 2;
    public const int ExitPolicyBlocked = 3;

    public static int Validate(GatewayHost host)
    {
        var errors = new List<string>();
        // Only connections that a combo uses are checked; an unused one must not fail validation.
        var used = host
            .Options.Combos.Values.SelectMany(c => c.Steps)
            .Select(s => s.Connection)
            .Distinct()
            .ToList();
        foreach (var name in used.Where(host.Connections.ContainsKey))
        {
            errors.AddRange(host.ConnectionFactory.Validate(name));
            errors.AddRange(MissingKeyVariable(host.Connections[name], name));
        }
        errors.AddRange(UnknownStepConnections(host));
        errors.AddRange(UnknownPolicyConnections(host));

        Output.Write(
            new
            {
                ok = errors.Count == 0,
                errors,
                warnings = UnlistedPolicyWarnings(host, used),
                unusedConnections = host
                    .Connections.Keys.Except(used, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
            }
        );
        return errors.Count == 0 ? ExitOk : ExitBadConfig;
    }

    public static int Route(GatewayHost host, string comboName, Sensitivity declared)
    {
        var combo = host.GetCombo(comboName);
        var state = StateStore.Load(host.StatePath);
        var policy = new PolicyContext(host.Options.Policy, declared, declared);
        var candidates = ComboRouter.Rank(
            comboName,
            combo,
            state,
            DateTime.UtcNow,
            advanceCursor: false,
            policy
        );

        Output.Write(
            new
            {
                ok = true,
                combo = comboName,
                strategy = combo.Strategy,
                sensitivity = declared,
                liveRequestExecuted = false,
                candidates = candidates.Select(c => new
                {
                    connection = c.Step.Connection,
                    tier = c.Step.Tier,
                    model = c.Step.Model,
                    eligible = c.Eligible,
                    reason = c.Reason,
                }),
            }
        );
        return ExitOk;
    }

    public static int Status(GatewayHost host)
    {
        var state = StateStore.Load(host.StatePath);
        var now = DateTime.UtcNow;
        var open = state
            .Circuits.Where(c => c.Value.OpenUntilUtc > now)
            .Select(c => new
            {
                connection = c.Key,
                reason = c.Value.Reason,
                openUntilUtc = c.Value.OpenUntilUtc,
            });
        var today = host.Connections.Keys.Select(name => new
        {
            connection = name,
            calls = state.CallsToday(name, now),
            limit = host.Options.Policy.Connections.GetValueOrDefault(name)?.DailyCalls ?? 0,
        });

        Output.Write(
            new
            {
                ok = true,
                openCircuits = open,
                callsTodayUtc = today.Where(t => t.calls > 0),
            }
        );
        return ExitOk;
    }

    public static async Task<int> RunAsync(
        GatewayHost host,
        string comboName,
        AiTextRequest request,
        Sensitivity declared,
        CancellationToken ct
    )
    {
        var options = host.Options.Policy;
        if (PolicyGuard.PromptTooLong(request.Prompt, options) is { } tooLong)
            return Output.Error(ExitPolicyBlocked, tooLong);

        var combo = host.GetCombo(comboName);
        var state = StateStore.Load(host.StatePath);
        var policy = PolicyGuard.Context(options, declared, request.Prompt);

        var result = await host.Executor.RunAsync(
            new RunInput(comboName, combo, request, policy),
            state,
            ct
        );

        StateStore.Save(host.StatePath, state);
        UsageLog.Append(host.UsagePath, result, DateTime.UtcNow);
        Output.Write(result);
        return ExitCodeFor(result);
    }

    /// <summary>Runs one request against a state the caller owns and saves. Used by the HTTP server.</summary>
    public static async Task<RunResult> RunCoreAsync(
        GatewayHost host,
        string comboName,
        AiTextRequest request,
        Sensitivity declared,
        GatewayState state,
        CancellationToken ct,
        string? caller = null
    )
    {
        var options = host.Options.Policy;
        var policy = PolicyGuard.Context(options, declared, request.Prompt);
        if (PolicyGuard.PromptTooLong(request.Prompt, options) is { } tooLong)
        {
            var blocked = new RunResult(
                false, comboName, policy.Effective, policy.EscalatedBySecretScan, true,
                null, null, null, null, null,
                new[] { new Attempt("-", "skipped", tooLong, 0) }, 0
            );
            UsageLog.Append(host.UsagePath, blocked, DateTime.UtcNow, caller);
            return blocked;
        }
        var result = await host.Executor.RunAsync(
            new RunInput(comboName, host.GetCombo(comboName), request, policy),
            state,
            ct
        );
        UsageLog.Append(host.UsagePath, result, DateTime.UtcNow, caller);
        return result;
    }

    private static int ExitCodeFor(RunResult result) =>
        result.Ok ? ExitOk
        : result.PolicyBlocked ? ExitPolicyBlocked
        : ExitAllFailed;

    /// <summary>ConnectAI does not require a key for openai-compatible servers, but a hosted one answers 401 without it.</summary>
    private static IEnumerable<string> MissingKeyVariable(
        AiConnectionOptions connection,
        string name
    )
    {
        var variable = connection.ApiKeyEnv;
        var missing =
            connection.Kind == AiConnectionKind.Http
            && variable.Length > 0
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable));
        if (missing)
            yield return $"Connection '{name}' needs the environment variable {variable}.";
    }

    private static IEnumerable<string> UnknownStepConnections(GatewayHost host) =>
        host.Options.Combos.SelectMany(combo =>
            combo
                .Value.Steps.Where(step => !host.Connections.ContainsKey(step.Connection))
                .Select(step => $"Combo '{combo.Key}' uses unknown connection '{step.Connection}'.")
        );

    private static IEnumerable<string> UnknownPolicyConnections(GatewayHost host) =>
        host
            .Options.Policy.Connections.Keys.Where(name => !host.Connections.ContainsKey(name))
            .Select(name => $"Policy lists unknown connection '{name}'.");

    private static IEnumerable<string> UnlistedPolicyWarnings(
        GatewayHost host,
        IEnumerable<string> used
    ) =>
        used.Where(name => !host.Options.Policy.Connections.ContainsKey(name))
            .Select(name =>
                $"Connection '{name}' has no policy entry, so it is treated as Public with no daily budget."
            );
}
