using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

public sealed class ModelRouter : IModelRouter, Hrm.Application.Abstractions.Preview.IPreviewRouter
{
    private readonly IComplexityTriage _triage;
    private readonly RuleBasedGuard _guard;
    private readonly RoutingOptions _options;
    private readonly ICliAvailability? _availability;

    /// <param name="availability">
    /// Kết quả preflight CLI (plan 017). Null hoặc chưa preflight = mọi CLI coi như khả dụng (hành vi cũ).
    /// </param>
    public ModelRouter(
        IComplexityTriage triage,
        RuleBasedGuard guard,
        IOptions<RoutingOptions> options,
        ICliAvailability? availability = null
    )
    {
        _triage = triage;
        _guard = guard;
        _options = options.Value;
        _availability = availability;
    }

    public async Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct)
    {
        TriageResult? triage;
        try
        {
            triage = await _triage.TriageAsync(input, ct).ConfigureAwait(false);
        }
        catch
        {
            triage = null;
        }

        return Decide(input, triage);
    }

    public RoutingDecision Preview(RoutingInput input, ModelTier? floor = null)
    {
        // API availability is not the Worker's availability. Estimate configured policy, warn separately.
        var view = new ModelRouter(_triage, _guard, Options.Create(_options));
        var decision = view.Decide(input, null);
        while (floor is { } min && decision.Tier < min)
            decision =
                view.Escalate(decision)
                ?? throw new RoutingPolicyException(
                    "No permitted tier satisfies preview role floor."
                );
        return decision;
    }

    private RoutingDecision Decide(RoutingInput input, TriageResult? triage)
    {
        var guard = _guard.Evaluate(input);
        var reasons = new List<string>(guard.Reasons);
        var baseTier = triage?.Tier ?? ModelTier.T2;
        if (triage is null)
            reasons.Add("triage unavailable => fallback T2");
        else
            reasons.AddRange(triage.Reasons);

        var tier = (ModelTier)Math.Max((int)guard.Floor, (int)baseTier);
        var ruleChanged = tier != baseTier;

        if (guard.Bump)
            tier = Up(tier);
        if (triage is not null && triage.Confidence < _options.LowConfidenceThreshold)
        {
            tier = Up(tier);
            reasons.Add($"low confidence ({triage.Confidence:0.##}) => +1 tier");
        }

        if (guard.Ceiling is { } ceiling && tier > ceiling)
        {
            tier = ceiling;
            ruleChanged = true;
        }

        // Chính sách của project (plan 015) áp SAU cùng: là trần cứng của project, kể cả đè lên sàn của guard
        // (sàn chỉ bảo vệ chất lượng, còn project chủ động chọn không trả tiền cho tier cao hơn).
        var policy = input.Policy;
        if (policy?.MaxTier is { } projectMax && tier > projectMax)
        {
            tier = projectMax;
            ruleChanged = true;
            reasons.Add($"project policy: max tier {projectMax}");
        }

        var source =
            ruleChanged ? RoutingSource.Rule
            : triage is null ? RoutingSource.Fallback
            : RoutingSource.Triage;
        return policy is null
            ? Build(tier, source, reasons, triage)
            : BuildWithPolicy(tier, source, reasons, triage, policy);
    }

    public RoutingDecision? Escalate(RoutingDecision current)
    {
        if (current.Tier >= ModelTier.T4)
            return null;
        var next = Up(current.Tier);

        if (current.Policy is { } policy)
        {
            // Leo thang chỉ đi lên, trong trần tier của project và chỉ qua tier có CLI/model được phép và khả dụng.
            var max = policy.MaxTier ?? ModelTier.T4;
            for (var candidate = next; candidate <= max; candidate++)
            {
                if (!IsAllowed(candidate, policy) || !CliAvailable(candidate))
                    continue;
                var reasonsWithPolicy = new List<string>(current.Reasons)
                {
                    $"escalated {current.Tier} => {candidate}",
                };
                return Build(candidate, current.Source, reasonsWithPolicy, current.Triage, policy);
            }
            return null; // project không cho lên cao hơn (trần tier hoặc danh sách model)
        }

        var reasons = new List<string>(current.Reasons) { $"escalated {current.Tier} => {next}" };
        return Build(next, current.Source, reasons, current.Triage);
    }

    private static ModelTier Up(ModelTier t) => t >= ModelTier.T4 ? ModelTier.T4 : t + 1;

    private TierOptions TierConfig(ModelTier tier) =>
        _options.Tiers.TryGetValue(tier, out var c) ? c : new TierOptions();

    private bool CliAvailable(ModelTier tier) =>
        _availability is null || _availability.IsAvailable(TierConfig(tier).Cli);

    private bool IsAllowed(ModelTier tier, ProjectRoutingPolicy policy)
    {
        var cfg = TierConfig(tier);
        return (
                policy.AllowedClis is null
                || policy.AllowedClis.Contains(cfg.Cli, StringComparer.OrdinalIgnoreCase)
            )
            && (
                policy.AllowedModels is null
                || policy.AllowedModels.Contains(cfg.Model, StringComparer.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Chọn tier gần nhất (ưu tiên cao hơn khi cách đều) có CLI/model được project cho phép và CLI khả dụng, trong [T0, MaxTier].
    /// Chọn thẳng tier hợp lệ nên không cần tới cơ chế thay thế CLI không khả dụng của <see cref="Build"/>
    /// (cơ chế đó có thể trả CLI mà project đã cấm).
    /// </summary>
    private RoutingDecision BuildWithPolicy(
        ModelTier tier,
        RoutingSource source,
        List<string> reasons,
        TriageResult? triage,
        ProjectRoutingPolicy policy
    )
    {
        var max = policy.MaxTier ?? ModelTier.T4;
        if (tier > max)
            tier = max;

        var anyAllowed = false;
        foreach (var candidate in NearestFirst(tier, max))
        {
            if (!IsAllowed(candidate, policy))
                continue;
            anyAllowed = true;
            if (!CliAvailable(candidate))
                continue;

            if (candidate != tier)
            {
                reasons.Add(
                    $"project policy: {tier} model/CLI not allowed or unavailable => {candidate}"
                );
                source = RoutingSource.Rule;
            }
            return Build(candidate, source, reasons, triage, policy);
        }

        if (anyAllowed)
            throw new NoAvailableCliException(
                $"Không có AI CLI khả dụng thoả chính sách của project (tier tối đa {max}; kiểm tra log preflight của Worker)."
            );

        throw new RoutingPolicyException(
            $"No model tier up to {max} uses an AI CLI/model allowed by the project's policy."
        );
    }

    private static IEnumerable<ModelTier> NearestFirst(ModelTier start, ModelTier max)
    {
        yield return start;
        for (var d = 1; d <= (int)ModelTier.T4; d++)
        {
            var up = (int)start + d;
            if (up <= (int)max)
                yield return (ModelTier)up;
            var down = (int)start - d;
            if (down >= (int)ModelTier.T0)
                yield return (ModelTier)down;
        }
    }

    private RoutingDecision Build(
        ModelTier tier,
        RoutingSource source,
        IReadOnlyList<string> reasons,
        TriageResult? triage,
        ProjectRoutingPolicy? policy = null
    )
    {
        var cfg = TierConfig(tier);
        if (_availability is not null && !_availability.IsAvailable(cfg.Cli))
        {
            var (altTier, alt) =
                FindAvailableTier(tier)
                ?? throw new NoAvailableCliException(
                    $"Không có AI CLI khả dụng cho tier {tier} (CLI '{cfg.Cli}' thiếu; kiểm tra log preflight của Worker)."
                );
            reasons = new List<string>(reasons)
            {
                $"CLI '{cfg.Cli}' của {tier} không khả dụng => dùng {altTier} ({alt.Cli}/{alt.Model})",
            };
            // Model/CLI lấy từ tier thay thế; timeout giữ theo tier được chọn vì phản ánh độ phức tạp của việc.
            cfg = new TierOptions
            {
                Cli = alt.Cli,
                Model = alt.Model,
                TimeoutMinutes = cfg.TimeoutMinutes,
            };
        }

        return new RoutingDecision(
            tier,
            source,
            cfg.Model,
            cfg.Cli,
            reasons,
            triage,
            cfg.TimeoutMinutes,
            policy
        );
    }

    /// <summary>Tier gần nhất có CLI khả dụng: ưu tiên cùng hoặc cao hơn (tăng dần), rồi mới xuống thấp hơn.</summary>
    private (ModelTier Tier, TierOptions Options)? FindAvailableTier(ModelTier wanted)
    {
        var candidates = Enum.GetValues<ModelTier>()
            .Where(t => t >= wanted)
            .OrderBy(t => t)
            .Concat(Enum.GetValues<ModelTier>().Where(t => t < wanted).OrderByDescending(t => t));
        foreach (var t in candidates)
        {
            if (_options.Tiers.TryGetValue(t, out var cfg) && _availability!.IsAvailable(cfg.Cli))
                return (t, cfg);
        }

        return null;
    }
}
