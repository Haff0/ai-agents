namespace Hrm.Application.Abstractions.Routing;

public enum ModelTier
{
    T0 = 0,
    T1 = 1,
    T2 = 2,
    T3 = 3,
    T4 = 4,
}

public enum RoutingSource
{
    Rule,
    Triage,
    Fallback,
    Manual,
}

/// <summary>
/// Ràng buộc của project lên việc chọn model (plan 015). Giá trị null = không ràng buộc thêm.
/// Là tập con của trần hệ thống: <see cref="MaxTier"/> hạ trần tier, hai danh sách giới hạn CLI/model được phép.
/// </summary>
public sealed record ProjectRoutingPolicy(
    IReadOnlyList<string>? AllowedClis,
    IReadOnlyList<string>? AllowedModels,
    ModelTier? MaxTier
);

/// <summary>Không có tier/CLI/model nào thoả chính sách của project (cấu hình project loại hết lựa chọn).</summary>
public sealed class RoutingPolicyException : Exception
{
    public RoutingPolicyException(string message)
        : base(message) { }
}

public sealed record RoutingInput(
    string Title,
    string Description,
    IReadOnlyList<string> FilesScope,
    int ProjectsTouched = 0,
    ProjectRoutingPolicy? Policy = null,
    RoutingCostContext? CostContext = null
);

public sealed record RoutingCostContext(
    Guid WorkRequestId,
    Guid TenantId,
    Guid ProjectId,
    string? PlanId = null
);

public sealed record TriageResult(
    int Complexity,
    ModelTier Tier,
    string Risk,
    bool NeedsDesign,
    double Confidence,
    IReadOnlyList<string> Reasons
);

public sealed record RoutingDecision(
    ModelTier Tier,
    RoutingSource Source,
    string Model,
    string Cli,
    IReadOnlyList<string> Reasons,
    TriageResult? Triage,
    int TimeoutMinutes,
    ProjectRoutingPolicy? Policy = null
);

/// <summary>Abstraction over a fast/cheap LLM used for triage. Real implementation is wired by the orchestrator.</summary>
public interface ITriageModel
{
    Task<string> CompleteAsync(string prompt, CancellationToken ct);
    Task<string> CompleteAsync(string prompt, RoutingInput input, CancellationToken ct) =>
        CompleteAsync(prompt, ct);
}

public interface IComplexityTriage
{
    /// <summary>Returns null on any failure (timeout, error, invalid JSON). Never throws.</summary>
    Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct);
}

public interface IModelRouter
{
    Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct);

    /// <summary>Returns the decision one tier higher, or null when already at T4.</summary>
    RoutingDecision? Escalate(RoutingDecision current);
}
