using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Dispatch;
using Hrm.Domain.Plans;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Plans;

/// <param name="Diff">Khác biệt so với DAG luật: <c>+id</c> thêm, <c>-id</c> bỏ, <c>~id</c> đổi.</param>
public sealed record RefineResult(
    IReadOnlyList<WorkPackage> Packages,
    IReadOnlyList<PackageIssue> Issues,
    PlanDagOrigin Origin,
    IReadOnlyList<string> Diff,
    decimal CostUsd
);

/// <summary>
/// Đề nghị LLM sửa DAG của bộ chia luật. Đầu ra của mô hình là không tin cậy: JSON theo schema chặt, mọi package đi qua
/// <see cref="DagValidator"/>, phạm vi không được vượt quá phạm vi đã có trong DAG luật và đề xuất sai bị loại (giữ DAG luật).
/// </summary>
public sealed class LlmDecomposerRefiner(
    IDagRefinerModel? model,
    IAgentPrompts prompts,
    IOptions<DagRefineOptions> options
)
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "id",
        "title",
        "depends_on",
        "files_scope",
        "read_scope",
        "tier",
        "timeout_minutes",
        "body",
    };

    public async Task<RefineResult> RefineAsync(
        PlanDocument plan,
        DecomposeResult rules,
        CancellationToken ct
    )
    {
        var o = options.Value;
        var keep = new RefineResult(rules.Packages, [], PlanDagOrigin.Rules, [], 0m);
        if (!o.Enabled || model is null || !rules.Ok)
            return keep;

        var planData = prompts.EncodeData(plan.Content);
        var baseline = DagValidator.Validate(rules.Packages).Packages;
        var dagData = prompts.EncodeData(PlanDagJson.Serialize(baseline));
        if (planData.Length + dagData.Length > o.MaxInputChars)
            return keep with
            {
                Issues = [Rejected("Đầu vào vượt giới hạn cho bước tinh chỉnh; dùng DAG luật.")],
            };

        var spent = 0m;
        var feedback = "";
        for (var round = 1; round <= Math.Clamp(o.MaxRounds, 1, 5); round++)
        {
            if (spent >= o.MaxCostUsd)
                return keep with
                {
                    CostUsd = spent,
                    Issues = [Rejected("Hết ngân sách tinh chỉnh; dùng DAG luật.")],
                };

            var prompt = prompts
                .Render(
                    "director",
                    new Dictionary<string, string>
                    {
                        ["instruction"] = "Respond with the JSON object only.",
                        ["boundary"] = "DAG-" + Guid.NewGuid().ToString("N"),
                        ["feedback_data"] = feedback,
                        ["plan_data"] = planData,
                        ["dag_data"] = dagData,
                    }
                )
                .Text;

            DagRefineReply reply;
            try
            {
                reply = await model.CompleteAsync(prompt, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return keep with
                {
                    CostUsd = spent,
                    Issues = [Rejected("Mô hình không khả dụng; dùng DAG luật.")],
                };
            }

            spent += reply.CostUsd ?? 0m;
            if (spent > o.MaxCostUsd)
                return keep with
                {
                    CostUsd = spent,
                    Issues = [Rejected("Vượt ngân sách tinh chỉnh; dùng DAG luật.")],
                };

            var (packages, problem) = TryParse(reply.Text, plan, baseline);
            if (packages is not null)
            {
                var checkedDag = DagValidator.Validate(packages);
                if (checkedDag.HasErrors)
                    problem = string.Join(
                        "; ",
                        checkedDag.Issues.Where(i => i.IsError).Take(3).Select(i => i.Code)
                    );
                else if (checkedDag.Issues.Any(i => i.Code == DagIssueCodes.TierRaised))
                    problem = "Đề xuất hạ tier ở vùng nhạy cảm hoặc dưới tier tối thiểu.";
                else
                    return new RefineResult(
                        checkedDag.Packages,
                        [
                            new PackageIssue(
                                IssueSeverity.Warning,
                                "LLM_REFINED",
                                "DAG đã được tinh chỉnh bằng LLM; cần người duyệt."
                            ),
                        ],
                        PlanDagOrigin.Llm,
                        Diff(baseline, checkedDag.Packages),
                        spent
                    );
            }

            feedback =
                "Previous proposal was rejected: " + prompts.EncodeData(problem ?? "invalid");
        }

        return keep with
        {
            CostUsd = spent,
            Issues = [Rejected("Đề xuất không hợp lệ sau số vòng cho phép; dùng DAG luật.")],
        };
    }

    private static PackageIssue Rejected(string message) =>
        new(IssueSeverity.Warning, "LLM_REJECTED", message);

    private static (List<WorkPackage>? Packages, string? Problem) TryParse(
        string text,
        PlanDocument plan,
        IReadOnlyList<WorkPackage> baseline
    )
    {
        try
        {
            using var doc = JsonDocument.Parse(Strip(text));
            if (
                doc.RootElement.ValueKind != JsonValueKind.Object
                || doc.RootElement.EnumerateObject().Count() != 1
                || !doc.RootElement.TryGetProperty("packages", out var array)
                || array.ValueKind != JsonValueKind.Array
                || array.GetArrayLength() is 0 or > 64
            )
                return (null, "schema");

            var allowedScopes = baseline.SelectMany(p => p.FilesScope).Distinct().ToList();
            var tiers = baseline.ToDictionary(p => p.Id, p => p.Tier, StringComparer.Ordinal);
            var result = new List<WorkPackage>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return (null, "schema");
                if (item.EnumerateObject().Any(p => !Allowed.Contains(p.Name)))
                    return (null, "unknown property");

                var id = Str(item, "id");
                var title = Str(item, "title");
                var body = Str(item, "body");
                if (id is null || title is null)
                    return (null, "id/title required");
                var deps = Strings(item, "depends_on");
                var scope = Strings(item, "files_scope");
                var read = Strings(item, "read_scope");
                if (deps is null || scope is null || read is null)
                    return (null, "list property");
                if (scope.Any(s => !Covered(s, allowedScopes)))
                    return (null, "scope outside the draft DAG");

                var previous = baseline.FirstOrDefault(b => b.Id == id);
                var tier = Str(item, "tier") ?? previous?.Tier;
                var timeout =
                    item.TryGetProperty("timeout_minutes", out var t) && t.TryGetInt32(out var m)
                        ? Math.Clamp(m, 5, WorkPackageParser.MaxTimeoutMinutes)
                        : previous?.TimeoutMinutes ?? 30;
                result.Add(
                    new WorkPackage(
                        id,
                        plan.PlanId,
                        title.Length > RuleBasedDecomposer.MaxTitleChars
                            ? title[..RuleBasedDecomposer.MaxTitleChars]
                            : title,
                        PackageRoles.Implementer,
                        tier,
                        null,
                        deps,
                        scope,
                        read,
                        $"ai/{plan.PlanId}/{id}",
                        timeout,
                        body ?? previous?.Body ?? $"# Mục tiêu\n{title}\n",
                        tier is null ? null : "rule"
                    )
                );
            }

            // Không cho hạ tier của package đã có: so với bản luật.
            foreach (var p in result)
                if (tiers.TryGetValue(p.Id, out var before) && Rank(p.Tier) < Rank(before))
                    return (null, "tier lowered");
            return (result, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (null, "json");
        }
    }

    private static int Rank(string? tier) =>
        tier is { Length: 2 } && tier[0] == 'T' && char.IsDigit(tier[1]) ? tier[1] - '0' : -1;

    private static string Strip(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var first = t.IndexOf('\n');
            var last = t.LastIndexOf("```", StringComparison.Ordinal);
            if (first > 0 && last > first)
                t = t[(first + 1)..last];
        }
        return t;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static List<string>? Strings(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
            return [];
        if (v.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<string>();
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.String || x.GetString() is not { Length: > 0 } s)
                return null;
            list.Add(s);
        }
        return list;
    }

    /// <summary>true nếu <paramref name="candidate"/> nằm trong một glob đã được phép (hoặc bằng nó).</summary>
    internal static bool Covered(string candidate, IEnumerable<string> allowed)
    {
        if (candidate is "**" or "*" || candidate.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (var a in allowed)
        {
            if (string.Equals(a, candidate, StringComparison.Ordinal))
                return true;
            if (
                a.EndsWith("/**", StringComparison.Ordinal)
                && candidate.StartsWith(a[..^2], StringComparison.Ordinal)
            )
                return true;
        }
        return false;
    }

    private static List<string> Diff(
        IReadOnlyList<WorkPackage> before,
        IReadOnlyList<WorkPackage> after
    )
    {
        var diff = new List<string>();
        var old = before.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var now = after.ToDictionary(p => p.Id, StringComparer.Ordinal);
        diff.AddRange(
            now.Keys.Except(old.Keys).Order(StringComparer.Ordinal).Select(id => "+" + id)
        );
        diff.AddRange(
            old.Keys.Except(now.Keys).Order(StringComparer.Ordinal).Select(id => "-" + id)
        );
        foreach (var id in now.Keys.Intersect(old.Keys).Order(StringComparer.Ordinal))
            if (PlanDagJson.Serialize([old[id]]) != PlanDagJson.Serialize([now[id]]))
                diff.Add("~" + id);
        return diff;
    }
}
