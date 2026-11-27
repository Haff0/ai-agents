namespace AgentGateway;

public sealed record Candidate(
    StepOptions Step,
    bool Eligible,
    string Reason,
    bool PolicyDenied = false
);

/// <summary>Orders the steps of a combo and marks the ones the policy denies or whose circuit is open. Never calls a provider.</summary>
public static class ComboRouter
{
    public static IReadOnlyList<Candidate> Rank(
        string comboName,
        ComboOptions combo,
        GatewayState state,
        DateTime nowUtc,
        bool advanceCursor,
        PolicyContext policy
    )
    {
        var ordered = Order(comboName, combo, state, advanceCursor);
        var candidates = ordered.Select(step => ToCandidate(step, state, nowUtc, policy)).ToList();
        // OrderByDescending is stable: healthy steps first, the strategy order is kept inside each group.
        return candidates.OrderByDescending(c => c.Eligible).ToList();
    }

    private static List<StepOptions> Order(
        string comboName,
        ComboOptions combo,
        GatewayState state,
        bool advanceCursor
    ) =>
        combo.Strategy switch
        {
            RoutingStrategy.CostOptimized => combo.Steps.OrderByDescending(s => s.Tier).ToList(),
            RoutingStrategy.RoundRobin => Rotate(
                combo.Steps,
                Cursor(comboName, state, advanceCursor)
            ),
            _ => combo.Steps.ToList(),
        };

    private static long Cursor(string comboName, GatewayState state, bool advance) =>
        advance ? state.AdvanceCursor(comboName) : state.PeekCursor(comboName);

    private static List<StepOptions> Rotate(List<StepOptions> steps, long cursor)
    {
        if (steps.Count == 0)
            return steps;
        var offset = (int)(cursor % steps.Count);
        return steps.Skip(offset).Concat(steps.Take(offset)).ToList();
    }

    private static Candidate ToCandidate(
        StepOptions step,
        GatewayState state,
        DateTime nowUtc,
        PolicyContext policy
    )
    {
        var denial = PolicyGuard.Deny(step, policy, state, nowUtc);
        if (denial is not null)
            return new Candidate(step, false, denial, PolicyDenied: true);

        var circuit = state.OpenCircuit(step.Connection, nowUtc);
        return circuit is null
            ? new Candidate(step, true, "healthy")
            : new Candidate(
                step,
                false,
                $"circuit open ({circuit.Reason}) until {circuit.OpenUntilUtc:O}"
            );
    }
}
