using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Cost;

namespace Hrm.Application.Features.Dispatch;

/// <param name="Merge">merged | conflict | not-merged (chưa/không hợp nhất vì không Accepted hoặc lỗi).</param>
public sealed record PackageReportRow(
    string Id,
    string Title,
    string Role,
    string Status,
    string? Tier,
    string? Cli,
    string? Model,
    int Runs,
    int Escalations,
    int ReviewRounds,
    int Rejections,
    double DurationSeconds,
    string? Branch,
    string Merge,
    string? Reason,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> Followups,
    IReadOnlyList<ReviewFinding> Findings
)
{
    public IReadOnlyList<Hrm.Application.Abstractions.Candidates.CandidateResult>? Candidates { get; init; }
    public IReadOnlyList<Hrm.Application.Abstractions.Guardrails.PolicyViolation>? PolicyViolations { get; init; }
}

/// <summary>Báo cáo tổng hợp một lần điều phối: package, model/tier, thời gian, số lần leo thang, kết quả review, tích hợp.</summary>
public sealed record DispatchReport(
    string PlanId,
    string BaseBranch,
    string? RepoUrl,
    DateTimeOffset StartedUtc,
    double DurationSeconds,
    int MaxParallel,
    int PeakParallel,
    int MaxRuns,
    int RunsUsed,
    IReadOnlyList<PackageReportRow> Packages,
    IReadOnlyList<IReadOnlyList<string>> Levels,
    string? IntegrationBranch,
    IReadOnlyList<string> Merged,
    IReadOnlyList<string> Conflicts,
    bool? BuildPassed,
    string? BuildLogTail,
    bool Cancelled,
    CostReport? Cost = null
)
{
    public int Accepted => Packages.Count(p => p.Status == nameof(PackageOutcomeStatus.Accepted));

    public int TotalEscalations => Packages.Sum(p => p.Escalations);

    public bool AllAccepted => Packages.Count > 0 && Accepted == Packages.Count;

    /// <summary>Plan xanh: mọi package Accepted và build/test của nhánh tích hợp đạt.</summary>
    public bool Green => AllAccepted && BuildPassed == true && !Cancelled;
}

/// <summary>Dựng và ghi báo cáo vào <c>director/reports/&lt;plan&gt;.md</c> (và <c>.json</c> cho máy đọc).</summary>
public static class DispatchReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string RenderJson(DispatchReport report) =>
        JsonSerializer.Serialize(report, JsonOptions);

    public static string RenderMarkdown(DispatchReport r)
    {
        var sb = new StringBuilder();
        AppendSummary(sb, r);
        AppendDag(sb, r);
        AppendPackageTable(sb, r);
        AppendIntegration(sb, r);
        AppendCandidates(sb, r);
        AppendAttention(sb, r);
        AppendReviewerFindings(sb, r);
        AppendPolicyViolations(sb, r);
        AppendFollowups(sb, r);
        if (r.Cost is not null)
        {
            sb.AppendLine();
            sb.AppendLine(CostReportMarkdown.Render(r.Cost, "Chi phí của lần dispatch"));
        }
        return sb.ToString();
    }

    private static void AppendSummary(StringBuilder sb, DispatchReport r)
    {
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"# Báo cáo điều phối — plan {r.PlanId}");
        sb.AppendLine();
        sb.AppendLine(
            $"- Kết quả: **{(r.Green ? "XANH" : r.Cancelled ? "ĐÃ HUỶ" : "CHƯA ĐẠT")}** — {r.Accepted}/{r.Packages.Count} package Accepted, {r.TotalEscalations} lần leo thang."
        );
        sb.AppendLine(
            $"- Bắt đầu (UTC): {r.StartedUtc:yyyy-MM-dd HH:mm:ss}; tổng thời gian: {FormatSeconds(r.DurationSeconds)}."
        );
        sb.AppendLine(
            $"- Nhánh gốc: `{r.BaseBranch}`"
                + (
                    r.IntegrationBranch is null
                        ? "; chưa có nhánh tích hợp."
                        : $"; nhánh tích hợp: `{r.IntegrationBranch}`."
                )
        );
        sb.AppendLine(
            $"- max_parallel: {r.MaxParallel} (đỉnh quan sát: {r.PeakParallel}); max_runs: {(r.MaxRuns > 0 ? r.MaxRuns.ToString(inv) : "không giới hạn")}, đã dùng: {r.RunsUsed}."
        );
        sb.AppendLine();
    }

    private static void AppendDag(StringBuilder sb, DispatchReport r)
    {
        sb.AppendLine("## DAG");
        sb.AppendLine();
        for (var i = 0; i < r.Levels.Count; i++)
        {
            sb.AppendLine($"- Tầng {i}: {string.Join(", ", r.Levels[i].Select(id => $"`{id}`"))}");
        }

        sb.AppendLine();
    }

    private static void AppendPackageTable(StringBuilder sb, DispatchReport r)
    {
        sb.AppendLine("## Kết quả theo package");
        sb.AppendLine();
        sb.AppendLine(
            "| Package | Role | Tier | CLI / model | Run | Leo thang | Review (lượt / từ chối) | Thời gian | Kết quả | Hợp nhất |"
        );
        sb.AppendLine(
            "|---------|------|------|-------------|-----|-----------|--------------------------|-----------|---------|----------|"
        );
        foreach (var p in r.Packages)
        {
            var model = p.Cli is null
                ? "-"
                : $"{p.Cli} / {(string.IsNullOrEmpty(p.Model) ? "(mặc định)" : p.Model)}";
            sb.AppendLine(
                $"| `{p.Id}` | {p.Role} | {p.Tier ?? "-"} | {Cell(model)} | {p.Runs} | {p.Escalations} | {p.ReviewRounds} / {p.Rejections} | {FormatSeconds(p.DurationSeconds)} | {p.Status} | {p.Merge} |"
            );
        }

        sb.AppendLine();
    }

    private static void AppendIntegration(StringBuilder sb, DispatchReport r)
    {
        sb.AppendLine("## Tích hợp");
        sb.AppendLine();
        if (r.IntegrationBranch is null)
        {
            sb.AppendLine("Không có package nào được hợp nhất.");
            return;
        }

        sb.AppendLine(
            $"- Đã hợp nhất theo thứ tự: {(r.Merged.Count == 0 ? "(không)" : string.Join(" → ", r.Merged.Select(m => $"`{m}`")))}"
        );
        if (r.Conflicts.Count > 0)
            sb.AppendLine(
                $"- Xung đột: {string.Join(", ", r.Conflicts.Select(c => $"`{c}`"))} (package Blocked; cần role integrator)."
            );
        sb.AppendLine(
            $"- Build/test trên nhánh tích hợp: **{(r.BuildPassed is null ? "chưa chạy" : r.BuildPassed == true ? "ĐẠT" : "KHÔNG ĐẠT")}**."
        );
        if (!string.IsNullOrWhiteSpace(r.BuildLogTail))
        {
            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(r.BuildLogTail.Trim());
            sb.AppendLine("```");
        }
    }

    private static void AppendCandidates(StringBuilder sb, DispatchReport r)
    {
        var inv = CultureInfo.InvariantCulture;
        foreach (var package in r.Packages.Where(p => p.Candidates?.Count > 0))
        {
            sb.AppendLine().AppendLine($"## Candidates — {Cell(package.Id)}").AppendLine();
            sb.AppendLine("| Index | Verdict | Skipped | Lint | Diff lines | Cost USD | Reason |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var c in package.Candidates!)
                sb.AppendLine(
                    $"| {c.Index} | {Cell(c.Verdict)} | {c.Score?.SkippedTests} | {c.Score?.LintErrors} | {c.Score?.DiffLines} | {(c.CostUsd ?? c.Score?.CostUsd)?.ToString(inv) ?? "unknown"} | {Cell(c.Reason)} |"
                );
        }
    }

    private static void AppendAttention(StringBuilder sb, DispatchReport r)
    {
        var attention = r
            .Packages.Where(p => p.Status != nameof(PackageOutcomeStatus.Accepted))
            .ToList();
        if (attention.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("## Cần người xử lý");
        sb.AppendLine();
        foreach (var p in attention)
            sb.AppendLine($"- `{p.Id}` — {p.Status}: {p.Reason ?? "(không có lý do)"}");
    }

    private static void AppendReviewerFindings(StringBuilder sb, DispatchReport r)
    {
        var findings = r.Packages.Where(p => p.Findings.Count > 0).ToList();
        if (findings.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("## Findings của reviewer");
        sb.AppendLine();
        foreach (var p in findings)
        {
            sb.AppendLine($"### `{p.Id}`");
            foreach (var f in p.Findings)
                sb.AppendLine($"- [{f.Severity}] {f.File}:{f.Line} — {f.Issue}");
        }
    }

    private static void AppendPolicyViolations(StringBuilder sb, DispatchReport r)
    {
        var policyRows = r.Packages.Where(p => p.PolicyViolations?.Count > 0).ToList();
        if (policyRows.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("## Change-policy violations");
        sb.AppendLine();
        foreach (var p in policyRows)
        {
            foreach (var violation in p.PolicyViolations!)
                sb.AppendLine(
                    $"- {Hrm.Application.Features.Guardrails.UntrustedData.Header(p.Id)}: {violation.Rule} — "
                        + Hrm.Application.Features.Guardrails.UntrustedData.Header(violation.Path)
                        + " — "
                        + violation.Detail
                );
        }
    }

    private static void AppendFollowups(StringBuilder sb, DispatchReport r)
    {
        var followups = r.Packages.Where(p => p.Followups.Count > 0).ToList();
        if (followups.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("## Followups");
        sb.AppendLine();
        foreach (var p in followups)
        {
            foreach (var f in p.Followups)
                sb.AppendLine($"- `{p.Id}`: {f}");
        }
    }

    /// <summary>Ghi <c>&lt;plan&gt;.md</c> và <c>&lt;plan&gt;.json</c>; trả về đường dẫn file markdown.</summary>
    public static async Task<string> WriteAsync(
        DispatchReport report,
        string directory,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(directory);
        var markdown = Path.Combine(directory, report.PlanId + ".md");
        await File.WriteAllTextAsync(markdown, RenderMarkdown(report), new UTF8Encoding(false), ct)
            .ConfigureAwait(false);
        await File.WriteAllTextAsync(
                Path.Combine(directory, report.PlanId + ".json"),
                RenderJson(report),
                new UTF8Encoding(false),
                ct
            )
            .ConfigureAwait(false);
        return markdown;
    }

    private static string Cell(string text) => text.Replace("|", "\\|").Replace("\n", " ");

    private static string FormatSeconds(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h{t.Minutes:00}m"
            : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m{t.Seconds:00}s"
            : $"{t.TotalSeconds:0.#}s";
    }
}
