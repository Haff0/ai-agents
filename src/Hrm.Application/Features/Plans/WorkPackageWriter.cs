using System.Text;
using Hrm.Application.Abstractions.Dispatch;

namespace Hrm.Application.Features.Plans;

/// <summary>
/// Xuất một package thành tệp đúng mẫu <c>director/work-package-template.md</c> để đường file-based
/// (<c>hrm-worker dispatch</c>) đọc lại bằng <c>WorkPackageParser</c>. Một định dạng duy nhất cho hai nguồn.
/// </summary>
public static class WorkPackageWriter
{
    public static string FileName(WorkPackage p) => p.Id + ".md";

    public static string Render(WorkPackage p)
    {
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("id: ").Append(p.Id).Append('\n');
        sb.Append("plan: ").Append(p.PlanId).Append('\n');
        sb.Append("title: ").Append(Quote(p.Title)).Append('\n');
        sb.Append("role: ").Append(p.Role).Append('\n');
        if (p.Tier is not null)
            sb.Append("tier: ").Append(p.Tier).Append('\n');
        if (p.RoutingSource is not null)
            sb.Append("routing_source: ").Append(p.RoutingSource).Append('\n');
        if (p.Cli is not null)
            sb.Append("cli: ").Append(p.Cli).Append('\n');
        List("depends_on", p.DependsOn, sb);
        List("files_scope", p.FilesScope, sb);
        List("read_scope", p.ReadScope, sb);
        sb.Append("branch: ").Append(p.Branch).Append('\n');
        sb.Append("timeout_minutes: ").Append(p.TimeoutMinutes).Append('\n');
        if (p.RepoAlias is not null)
            sb.Append("repo_alias: ").Append(p.RepoAlias).Append('\n');
        sb.Append("candidates: ").Append(p.Candidates).Append('\n');
        sb.Append("---\n\n").Append(p.Body.TrimEnd()).Append('\n');
        return sb.ToString();
    }

    private static void List(string key, IReadOnlyList<string> items, StringBuilder sb)
    {
        if (items.Count == 0)
        {
            sb.Append(key).Append(": []\n");
            return;
        }
        sb.Append(key).Append(":\n");
        foreach (var item in items)
            sb.Append("  - ").Append(Quote(item)).Append('\n');
    }

    private static string Quote(string value) =>
        "\""
        + value.Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ")
        + "\"";
}
