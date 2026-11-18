using System.Text;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Plans;

namespace Hrm.Infrastructure.Plans;

/// <summary>Mô tả PR của một PlanRun, sinh từ dữ liệu bền vững (không phụ thuộc engine nên dựng lại được sau khi khởi động lại).</summary>
public static class PlanRunPrDescription
{
    public const int MaxLength = 20_000;

    /// <param name="mergeOrder">
    /// Khi PlanRun trải trên nhiều repo: các PR theo thứ tự nên merge (alias rỗng = repo chính) và URL nếu đã mở.
    /// </param>
    public static string Build(
        PlanRun run,
        IReadOnlyList<PackageRun> packages,
        int dagVersion,
        IReadOnlyList<(string Alias, string? Url)>? mergeOrder = null,
        string alias = ""
    )
    {
        var sb = new StringBuilder();
        sb.Append("## AI plan run: ").Append(run.PlanId).Append('\n').Append('\n');
        sb.Append("- Plan run: `")
            .Append(run.Id)
            .Append("` (DAG v")
            .Append(dagVersion)
            .Append(")\n");
        sb.Append("- Approved snapshot: `").Append(run.ApprovedSnapshotHash).Append("`\n");
        sb.Append("- Approved by: ").Append(run.ApprovedBy ?? "n/a").Append('\n');
        sb.Append("- Cost (ledger): ")
            .Append(run.CostUsd.ToString("0.####"))
            .Append(" USD of ")
            .Append(run.BudgetUsd.ToString("0.####"))
            .Append(" USD budget\n");
        if (alias.Length > 0)
            sb.Append("- Repository alias: `").Append(alias).Append("`\n");
        if (run.ReplanCount > 0)
            sb.Append("- Replans: ").Append(run.ReplanCount).Append('\n');
        sb.Append(
            "\n### Packages\n\n| Package | State | Tier | Attempts | Review |\n|---|---|---|---|---|\n"
        );
        foreach (var p in packages.OrderBy(p => p.PackageId, StringComparer.Ordinal))
            sb.Append("| ")
                .Append(p.PackageId)
                .Append(" | ")
                .Append(p.State)
                .Append(" | ")
                .Append(p.Tier ?? "-")
                .Append(" | ")
                .Append(p.Attempts)
                .Append(" | ")
                .Append(p.ReviewOutcome ?? "-")
                .Append(" |\n");
        if (mergeOrder is { Count: > 1 })
        {
            sb.Append("\n### Merge order (multi-repository)\n\n");
            for (var i = 0; i < mergeOrder.Count; i++)
                sb.Append(i + 1)
                    .Append(". ")
                    .Append(
                        mergeOrder[i].Alias.Length == 0 ? "primary repository" : mergeOrder[i].Alias
                    )
                    .Append(mergeOrder[i].Url is { } url ? $": {url}" : ": (opened next)")
                    .Append('\n');
            sb.Append(
                "\nMerge in this order; each PR was verified on its own integration branch only.\n"
            );
        }
        sb.Append("\n### Verification\n\n");
        sb.Append(
            "- Build/test of the integration branch passed in the sandbox before this PR was opened.\n"
        );
        sb.Append("\n### Not verified\n\n");
        sb.Append(
            "- Behaviour in a running environment, performance and security review beyond the automated gates.\n"
        );
        sb.Append("- Packages marked Skipped were not implemented by AI.\n");
        sb.Append(
            "\nNothing was merged into the base branch; a human must review and merge this PR.\n"
        );
        var text = SecretRedactor.Redact(sb.ToString());
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }
}

/// <summary>
/// Mở đúng MỘT PR cho mỗi repo từ <c>integration/&lt;plan&gt;</c> vào nhánh gốc (plan 055 phase 13–14). Host Git chỉ cho đẩy
/// nhánh <c>ai/*</c> hoặc <c>integration/*</c> nên không có đường ghi vào nhánh gốc. <c>PublishAsync</c> tái dùng PR đang mở
/// của cùng nhánh, và PlanRun nhớ các PR đã mở nên Worker khởi động lại cũng không mở thêm.
/// </summary>
public static class PlanRunPullRequest
{
    public static Task<PullRequestInfo> PublishAsync(
        IGitHost host,
        PlanRun run,
        IReadOnlyList<PackageRun> packages,
        int dagVersion,
        string repoUrl,
        string repoPath,
        string alias,
        IReadOnlyList<(string Alias, string? Url)>? mergeOrder,
        CancellationToken ct
    ) =>
        host.PublishAsync(
            new GitPublishRequest(
                repoUrl,
                repoPath,
                PlanDispatcher.IntegrationBranchName(run.PlanId),
                run.BaseBranch,
                alias.Length == 0
                    ? $"feat(plan-{run.PlanId}): AI integration"
                    : $"feat(plan-{run.PlanId}): AI integration ({alias})",
                PlanRunPrDescription.Build(run, packages, dagVersion, mergeOrder, alias)
            ),
            ct
        );
}
