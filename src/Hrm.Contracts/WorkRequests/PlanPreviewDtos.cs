namespace Hrm.Contracts.WorkRequests;

public sealed record PreviewRoute(
    string Tier,
    string Cli,
    string Model,
    int TimeoutMinutes,
    IReadOnlyList<string> Reasons
);

public sealed record PreviewPackage(
    string Id,
    string Title,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> FilesScope,
    PreviewRoute? Routing,
    decimal EstimatedCostMin,
    decimal EstimatedCostMax,
    int EstimatedMinutesMin,
    int EstimatedMinutesMax
);

public sealed record PlanPreviewResult(
    Guid Id,
    Guid ProjectId,
    string RequestHash,
    string Plan,
    IReadOnlyList<PreviewPackage> Packages,
    decimal EstimatedCostMin,
    decimal EstimatedCostMax,
    int EstimatedMinutesMin,
    int EstimatedMinutesMax,
    IReadOnlyList<string> Warnings,
    DateTime ExpiresUtc,
    string PlanningSource,
    decimal? PlanningCostUsd,
    string ExecutionMode = "single-executor",
    bool CacheHit = false
);
