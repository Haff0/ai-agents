using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Plans;

namespace Hrm.Infrastructure.Plans;

/// <summary>Chuyển đổi giữa thực thể PlanRun, package của dispatch và DTO của API.</summary>
internal static class PlanRunMapping
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PlanPackageDto ToDto(WorkPackage p) =>
        new(
            p.Id,
            p.Title,
            p.Role,
            p.Tier,
            p.Cli,
            p.DependsOn,
            p.FilesScope,
            p.ReadScope,
            p.TimeoutMinutes,
            p.Body,
            p.RepoAlias,
            p.Candidates
        );

    /// <summary>Plan id và nhánh luôn do hệ thống đặt; client không chọn được.</summary>
    public static WorkPackage ToPackage(
        PlanPackageDto d,
        string planId,
        WorkPackage? previous = null
    ) =>
        new(
            d.Id,
            planId,
            d.Title,
            d.Role,
            d.Tier,
            d.Cli,
            d.DependsOn,
            d.FilesScope,
            d.ReadScope,
            $"ai/{planId}/{d.Id}",
            d.TimeoutMinutes,
            d.Body.TrimEnd(),
            d.Tier is null ? null
                : previous is not null && previous.Tier == d.Tier ? previous.RoutingSource
                : "manual",
            d.Candidates,
            d.RepoAlias
        );

    public static PlanIssueDto ToDto(PackageIssue i) =>
        new(i.Severity.ToString(), i.Code, i.Message, i.PackageId);

    public static PlanEstimateDto ToDto(PlanEstimate e) =>
        new(
            e.CostMin,
            e.CostMax,
            e.ExpectedRuns,
            e.MinutesCriticalMin,
            e.MinutesCriticalMax,
            e.MinutesWallMax,
            e.MaxParallel,
            e.Label,
            e.Warnings
        );

    public static PlanRunSummaryDto ToDto(PlanRun r) =>
        new(
            r.Id,
            r.ProjectId,
            r.PlanId,
            r.State.ToString(),
            r.DagVersion,
            r.ApprovedSnapshotHash,
            r.BudgetUsd,
            r.CostUsd,
            r.MaxRuns,
            r.CreatedBy,
            r.PauseReason,
            r.PullRequestUrl,
            r.CreatedUtc,
            r.UpdatedUtc,
            ReposOf(r.ReposJson),
            ReposOf(r.PullRequestsJson)
        );

    internal static IReadOnlyDictionary<string, string>? ReposOf(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json);

    public static PackageRunDto ToDto(PackageRun p) =>
        new(
            p.PackageId,
            p.State.ToString(),
            p.Attempts,
            p.Tier,
            p.Cli,
            p.ReviewOutcome,
            p.Merged,
            p.CostUsd,
            p.StartedUtc,
            p.FinishedUtc
        );

    public static PlanRunDagDto ToDto(PlanRunDag d)
    {
        var issues = JsonSerializer.Deserialize<List<PlanIssueDto>>(d.IssuesJson, Json) ?? [];
        var estimate =
            d.EstimateJson.Length > 2
                ? JsonSerializer.Deserialize<PlanEstimateDto>(d.EstimateJson, Json)
                : null;
        return new PlanRunDagDto(
            d.Version,
            d.Hash,
            d.Origin.ToString(),
            PlanDagJson.Deserialize(d.PackagesJson).Select(ToDto).ToList(),
            issues,
            estimate,
            d.CreatedUtc
        );
    }

    public static string IssuesJson(IEnumerable<PackageIssue> issues) =>
        JsonSerializer.Serialize(issues.Select(ToDto).ToList(), Json);

    public static string EstimateJson(PlanEstimate? e) =>
        e is null ? "{}" : JsonSerializer.Serialize(ToDto(e), Json);
}
