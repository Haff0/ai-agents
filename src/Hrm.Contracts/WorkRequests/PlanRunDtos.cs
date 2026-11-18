using System.ComponentModel.DataAnnotations;

namespace Hrm.Contracts.WorkRequests;

/// <summary>Nguồn plan: <c>repo</c> (tệp trong repo của project) hoặc <c>content</c> (nội dung gửi lên).</summary>
public sealed record CreatePlanRunRequest(
    [Required, RegularExpression("^(repo|content)$")] string Source,
    [Range(typeof(decimal), "0.000001", "100000")] decimal BudgetUsd,
    [Range(1, 1000)] int MaxRuns,
    [StringLength(200)] string? PlanPath = null,
    [StringLength(200)] string? Ref = null,
    [StringLength(64)] string? PlanId = null,
    [StringLength(524288)] string? Content = null,
    [StringLength(200)] string? BaseBranch = null,
    bool AllowUnapproved = false,
    bool Refine = false,
    IReadOnlyList<PlanRepoDto>? Repos = null
);

/// <summary>Repo đích bổ sung cho package có <c>repo_alias</c>; phải nằm trong danh sách cho phép của project (plan 037).</summary>
public sealed record PlanRepoDto(
    [Required, RegularExpression("^[a-z0-9][a-z0-9_-]{0,31}$")] string Alias,
    [Required, StringLength(500)] string RepoUrl
);

public sealed record PlanPackageDto(
    [Required, StringLength(64)] string Id,
    [Required, StringLength(120)] string Title,
    [Required, StringLength(32)] string Role,
    [StringLength(8)] string? Tier,
    [StringLength(32)] string? Cli,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> FilesScope,
    IReadOnlyList<string> ReadScope,
    [Range(1, 240)] int TimeoutMinutes,
    [Required, StringLength(100000)] string Body,
    [StringLength(64)] string? RepoAlias = null,
    [Range(1, 3)] int Candidates = 1
);

public sealed record PlanIssueDto(string Severity, string Code, string Message, string? PackageId);

public sealed record PlanEstimateDto(
    decimal CostMin,
    decimal CostMax,
    int ExpectedRuns,
    int MinutesCriticalMin,
    int MinutesCriticalMax,
    int MinutesWallMax,
    int MaxParallel,
    string Label,
    IReadOnlyList<string> Warnings
);

public sealed record PlanRunDagDto(
    int Version,
    string Hash,
    string Origin,
    IReadOnlyList<PlanPackageDto> Packages,
    IReadOnlyList<PlanIssueDto> Issues,
    PlanEstimateDto? Estimate,
    DateTime CreatedUtc
);

public sealed record PackageRunDto(
    string PackageId,
    string State,
    int Attempts,
    string? Tier,
    string? Cli,
    string? ReviewOutcome,
    bool Merged,
    decimal CostUsd,
    DateTime? StartedUtc,
    DateTime? FinishedUtc
);

public sealed record PlanRunSummaryDto(
    Guid Id,
    Guid ProjectId,
    string PlanId,
    string State,
    int DagVersion,
    string? ApprovedSnapshotHash,
    decimal BudgetUsd,
    decimal CostUsd,
    int MaxRuns,
    string CreatedBy,
    string? PauseReason,
    string? PullRequestUrl,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    IReadOnlyDictionary<string, string>? Repos = null,
    IReadOnlyDictionary<string, string>? PullRequests = null
);

public sealed record PlanRunDetailDto(
    PlanRunSummaryDto Run,
    PlanRunDagDto Dag,
    IReadOnlyList<PackageRunDto> Packages
);

public sealed record UpdatePlanRunDagRequest(
    [Range(1, int.MaxValue)] int ExpectedVersion,
    [Required, MinLength(1), MaxLength(64)] IReadOnlyList<PlanPackageDto> Packages
);

public sealed record PlanRunDecisionRequest(
    [Required, StringLength(64, MinimumLength = 64)] string ExpectedHash,
    [StringLength(1000)] string? Reason = null
);

public sealed record PlanRunEventDto(
    long Sequence,
    string Kind,
    string? PackageId,
    string DataJson,
    DateTime CreatedUtc
);

public sealed record PlanRunEventsPage(IReadOnlyList<PlanRunEventDto> Events, bool Terminal);

public sealed record PlanRunReasonRequest([StringLength(500)] string? Reason = null);

/// <summary>Một package ở định dạng tệp của <c>director/work-package-template.md</c> (xuất/nhập giữa PlanRun và đường file-based).</summary>
public sealed record PlanPackageFileDto(
    [Required, StringLength(100)] string Name,
    [Required, StringLength(262144)] string Content
);

public sealed record ImportPlanPackagesRequest(
    [Range(1, int.MaxValue)] int ExpectedVersion,
    [Required, MinLength(1), MaxLength(64)] IReadOnlyList<PlanPackageFileDto> Files
);
