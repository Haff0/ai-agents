using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Chiếu <see cref="DispatchReport"/> thành hợp đồng an toàn để lưu và trả qua API: bỏ log build, chỉ đếm finding,
/// redact lý do (văn bản do AI/reviewer sinh có thể chứa bí mật).
/// </summary>
public static class DispatchReportProjection
{
    public static DispatchReportInfo ToInfo(
        Guid workRequestId,
        string status,
        DispatchReport report,
        Func<string?, string> redact,
        DateTime updatedUtc
    ) =>
        new(
            workRequestId,
            report.PlanId,
            status,
            report.Green,
            report.Cancelled,
            report.BaseBranch,
            report.IntegrationBranch,
            report.StartedUtc,
            report.DurationSeconds,
            report.MaxParallel,
            report.PeakParallel,
            report.MaxRuns,
            report.RunsUsed,
            report.BuildPassed,
            report.Levels,
            report.Merged,
            report.Conflicts,
            report
                .Packages.Select(p => new DispatchPackageInfo(
                    p.Id,
                    p.Title,
                    p.Role,
                    p.Status,
                    p.Tier,
                    p.Cli,
                    p.Model,
                    p.Runs,
                    p.Escalations,
                    p.ReviewRounds,
                    p.Rejections,
                    p.DurationSeconds,
                    p.Branch,
                    p.Merge,
                    p.Reason is null ? null : redact(p.Reason),
                    p.DependsOn,
                    p.Findings.Count
                ))
                .ToArray(),
            report.Cost?.TotalCostUsd,
            updatedUtc
        );
}
