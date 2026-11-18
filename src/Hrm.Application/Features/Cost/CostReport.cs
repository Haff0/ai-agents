using System.Globalization;
using System.Text;

namespace Hrm.Application.Features.Cost;

/// <summary>Một dòng AgentRun đã rút gọn cho báo cáo chi phí.</summary>
public sealed record CostRunRow(
    Guid RunId,
    Guid WorkRequestId,
    Guid ProjectId,
    string Cli,
    string Model,
    string Tier,
    string? PlanId,
    DateTime StartedUtc,
    string Status,
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    string? UsageSource,
    string? PackageId = null
);

public sealed record CostRunFilter(
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyCollection<Guid>? ProjectIds,
    Guid? WorkRequestId,
    string? PlanId,
    int MaxRows
);

/// <summary>Nguồn dữ liệu báo cáo: các AgentRun trong khoảng thời gian (đã lọc theo tenant ở tầng persistence).</summary>
public interface ICostReportQueries
{
    /// <summary>Tối đa <c>MaxRows + 1</c> dòng (dòng thừa cho biết dữ liệu bị cắt) theo thời gian bắt đầu.</summary>
    Task<IReadOnlyList<CostRunRow>> ListRunsAsync(CostRunFilter filter, CancellationToken ct);
}

public static class CostGroupBy
{
    public const string Model = "model";
    public const string Plan = "plan";
    public const string Day = "day";
    public const string Cli = "cli";
    public const string Tier = "tier";
    public const string Project = "project";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Model,
        Plan,
        Day,
        Cli,
        Tier,
        Project,
    };

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

/// <param name="PricedRuns">Số run có chi phí USD; <c>Runs - PricedRuns</c> là run chưa biết chi phí (model lạ, gói thuê bao, chưa xong).</param>
public sealed record CostGroup(
    string Key,
    int Runs,
    int PricedRuns,
    long InputTokens,
    long OutputTokens,
    decimal CostUsd
);

/// <summary>
/// Báo cáo chi phí. <c>TotalCostUsd</c> luôn bằng tổng <c>CostUsd</c> của các run trong khoảng (và bằng tổng các nhóm):
/// báo cáo không tự suy diễn con số nào ngoài việc cộng giá trị đã ghi trên từng AgentRun.
/// </summary>
public sealed record CostReport(
    DateTime FromUtc,
    DateTime ToUtc,
    string GroupBy,
    int Runs,
    int PricedRuns,
    long InputTokens,
    long OutputTokens,
    decimal TotalCostUsd,
    bool Truncated,
    IReadOnlyList<CostGroup> Groups
);

public static class CostReportBuilder
{
    public static CostReport Build(
        IEnumerable<CostRunRow> rows,
        string groupBy,
        DateTime fromUtc,
        DateTime toUtc,
        bool truncated = false
    )
    {
        var list = rows.ToList();

        var groups = list.GroupBy(r => KeyOf(r, groupBy), StringComparer.Ordinal)
            .Select(g => new CostGroup(
                g.Key,
                g.Count(),
                g.Count(r => r.CostUsd is not null),
                g.Sum(r => r.InputTokens ?? 0),
                g.Sum(r => r.OutputTokens ?? 0),
                g.Sum(r => r.CostUsd ?? 0m)
            ))
            // Chi phí giảm dần để nhóm tốn nhất lên đầu; khoá làm tie-break để kết quả ổn định.
            .OrderByDescending(g => g.CostUsd)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        return new CostReport(
            fromUtc,
            toUtc,
            groupBy,
            list.Count,
            list.Count(r => r.CostUsd is not null),
            list.Sum(r => r.InputTokens ?? 0),
            list.Sum(r => r.OutputTokens ?? 0),
            list.Sum(r => r.CostUsd ?? 0m),
            truncated,
            groups
        );
    }

    public static string KeyOf(CostRunRow r, string groupBy) =>
        groupBy switch
        {
            CostGroupBy.Model => r.Model,
            CostGroupBy.Cli => r.Cli,
            CostGroupBy.Tier => r.Tier,
            CostGroupBy.Project => r.ProjectId.ToString("D"),
            CostGroupBy.Day => r.StartedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            // Request đơn lẻ chưa có plan id: dùng chính mã package của nó (WR-<id>) để vẫn gom theo từng request.
            CostGroupBy.Plan => string.IsNullOrWhiteSpace(r.PlanId)
                ? $"WR-{r.WorkRequestId:N}"
                : r.PlanId!,
            _ => r.Model,
        };
}

/// <summary>Dựng bản Markdown để ghi vào <c>director/reports/&lt;plan-id&gt;.md</c> khi plan xong.</summary>
public static class CostReportMarkdown
{
    public static string Render(CostReport report, string? title = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("# ")
            .AppendLine(string.IsNullOrWhiteSpace(title) ? "Báo cáo chi phí" : title.Trim());
        sb.AppendLine();
        sb.Append("- Khoảng thời gian (UTC): ")
            .Append(report.FromUtc.ToString("yyyy-MM-dd HH:mm", inv))
            .Append(" → ")
            .Append(report.ToUtc.ToString("yyyy-MM-dd HH:mm", inv))
            .AppendLine();
        sb.Append("- Gom theo: `").Append(report.GroupBy).AppendLine("`");
        sb.Append("- Số run: ")
            .Append(report.Runs.ToString(inv))
            .Append(" (có chi phí USD: ")
            .Append(report.PricedRuns.ToString(inv))
            .AppendLine(")");
        sb.Append("- Token vào/ra: ")
            .Append(report.InputTokens.ToString(inv))
            .Append(" / ")
            .Append(report.OutputTokens.ToString(inv))
            .AppendLine();
        sb.Append("- **Tổng chi phí: ")
            .Append(report.TotalCostUsd.ToString("0.000000", inv))
            .AppendLine(" USD**");
        if (report.Runs > report.PricedRuns)
            sb.AppendLine(
                "- Lưu ý: một số run không có chi phí USD (model chưa có giá, gói thuê bao hoặc chưa kết thúc); tổng chỉ cộng các run có giá."
            );
        if (report.Truncated)
            sb.AppendLine(
                "- Cảnh báo: dữ liệu bị cắt do vượt giới hạn số dòng; hãy thu hẹp khoảng thời gian."
            );
        sb.AppendLine();
        sb.Append("| ")
            .Append(report.GroupBy)
            .AppendLine(" | Run | Có giá | Token vào | Token ra | USD |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (var g in report.Groups)
        {
            sb.Append("| ")
                .Append(Escape(g.Key))
                .Append(" | ")
                .Append(g.Runs.ToString(inv))
                .Append(" | ")
                .Append(g.PricedRuns.ToString(inv))
                .Append(" | ")
                .Append(g.InputTokens.ToString(inv))
                .Append(" | ")
                .Append(g.OutputTokens.ToString(inv))
                .Append(" | ")
                .Append(g.CostUsd.ToString("0.000000", inv))
                .AppendLine(" |");
        }

        return sb.ToString();
    }

    private static string Escape(string text) =>
        text.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
}
