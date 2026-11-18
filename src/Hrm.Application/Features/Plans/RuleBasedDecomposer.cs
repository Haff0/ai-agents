using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Features.Plans;

public sealed record DecomposeResult(
    IReadOnlyList<WorkPackage> Packages,
    IReadOnlyList<PackageIssue> Issues
)
{
    public bool Ok => Packages.Count > 0 && Issues.All(i => !i.IsError);
}

/// <summary>
/// Chia plan thành work package bằng luật xác định (plan 055 phase 3): mỗi "Phase N" thành một package. Không đoán:
/// phase thiếu "Việc", "Kiểm chứng" hoặc phạm vi tệp được báo lỗi. Cùng đầu vào luôn cho cùng đầu ra.
/// </summary>
public sealed class RuleBasedDecomposer
{
    public const int MaxTitleChars = 120;
    private static readonly Regex DocsOnly = new(
        @"chỉ tài liệu|chỉ có tài liệu|không đổi code|docs only|chỉ viết tài liệu",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    );

    public DecomposeResult Decompose(PlanDocument plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parsed = PlanDocumentParser.Parse(plan.PlanId, plan.Content);
        var issues = new List<PackageIssue>(parsed.Issues);
        var prefix = IdPrefix(plan.PlanId);
        var numbers = parsed.Phases.Select(p => p.Number).ToHashSet();
        var packages = new List<WorkPackage>();
        var ordered = parsed.Phases.OrderBy(p => p.Number).ToList();

        for (var index = 0; index < ordered.Count; index++)
        {
            var phase = ordered[index];
            var id = $"{prefix}-{phase.Number:D2}";
            void Error(string code, string message) =>
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        code,
                        $"Phase {phase.Number}: {message}",
                        id
                    )
                );

            if (phase.Work.Length == 0)
                Error(PackageIssueCodes.MissingField, "thiếu mục 'Việc'.");
            if (string.IsNullOrWhiteSpace(phase.Verification))
                Error(PackageIssueCodes.MissingField, "thiếu mục 'Kiểm chứng'.");

            var scope = Scope(phase, Error);
            var deps = Dependencies(parsed, phase, ordered, index, prefix, numbers, Error);
            var tier = phase.Complexity switch
            {
                null => null,
                <= 2 => "T1",
                3 => "T2",
                4 => "T3",
                _ => "T4",
            };
            if (phase.Complexity is null)
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Warning,
                        PackageIssueCodes.MissingField,
                        $"Phase {phase.Number}: thiếu 'Độ phức tạp ước tính', tier để router quyết định.",
                        id
                    )
                );

            packages.Add(
                new WorkPackage(
                    id,
                    plan.PlanId,
                    Title(phase),
                    PackageRoles.Implementer,
                    tier,
                    null,
                    deps,
                    scope,
                    [],
                    $"ai/{plan.PlanId}/{id}",
                    Math.Clamp(
                        10 + 10 * (phase.Complexity ?? 2),
                        15,
                        WorkPackageParser.MaxTimeoutMinutes
                    ),
                    Body(parsed, phase),
                    tier is null ? null : "rule"
                )
            );
        }

        if (issues.Any(i => i.IsError))
            return new DecomposeResult(packages, issues);

        packages = SerializeOverlaps(packages, issues);
        var graph = PackageGraph.Build(packages);
        issues.AddRange(graph.Issues.Where(i => !issues.Contains(i)));
        return new DecomposeResult(packages, issues);
    }

    private static string IdPrefix(string planId)
    {
        var digits = new string(planId.TakeWhile(char.IsDigit).ToArray());
        return digits.Length > 0 ? digits : "P";
    }

    private static string Title(ParsedPhase phase)
    {
        var name = phase.Name.Length > 0 ? phase.Name : $"Phase {phase.Number}";
        return name.Length <= MaxTitleChars ? name : name[..MaxTitleChars];
    }

    private static List<string> Scope(ParsedPhase phase, Action<string, string> error)
    {
        if (phase.FilesText is null)
        {
            error(
                PackageIssueCodes.MissingField,
                "thiếu mục 'File/Project đụng tới' nên không suy ra được files_scope."
            );
            return [];
        }

        var globs = ScopeTokens.Extract(phase.FilesText).ToList();
        if (globs.Count > 0)
            return globs;
        if (DocsOnly.IsMatch(phase.FilesText))
            return ["documentation/**"];
        error(
            PackageIssueCodes.InvalidField,
            "mục 'File/Project đụng tới' không có đường dẫn nhận diện được (dùng `đường/dẫn`)."
        );
        return [];
    }

    private static List<string> Dependencies(
        ParsedPlan parsed,
        ParsedPhase phase,
        List<ParsedPhase> ordered,
        int index,
        string prefix,
        HashSet<int> numbers,
        Action<string, string> error
    )
    {
        if (parsed.Dependencies.TryGetValue(phase.Number, out var explicitDeps))
        {
            foreach (var d in explicitDeps.Where(d => !numbers.Contains(d)))
                error(
                    PackageIssueCodes.UnknownDependency,
                    $"phụ thuộc vào Phase {d} không tồn tại."
                );
            return explicitDeps.Where(numbers.Contains).Select(d => $"{prefix}-{d:D2}").ToList();
        }

        // Plan không khai báo phụ thuộc: chạy tuần tự theo thứ tự phase (an toàn, không song song).
        return index == 0 ? [] : [$"{prefix}-{ordered[index - 1].Number:D2}"];
    }

    private static string Body(ParsedPlan plan, ParsedPhase phase)
    {
        var sb = new StringBuilder();
        sb.Append("# Mục tiêu\n").Append(phase.Name).Append("\n\n");
        sb.Append("# Bối cảnh\nPlan ")
            .Append(plan.PlanId)
            .Append(" — ")
            .Append(plan.Title)
            .Append(", Phase ")
            .Append(phase.Number)
            .Append(".\n");
        if (plan.Goal.Length > 0)
            sb.Append('\n').Append(plan.Goal).Append('\n');
        sb.Append("\n# Việc phải làm\n").Append(phase.Work).Append("\n\n");
        sb.Append(
            "# Ràng buộc\n- Không sửa file ngoài `files_scope`.\n- Dừng sau phase này, không làm phase khác.\n\n"
        );
        sb.Append("# Kiểm chứng bắt buộc\n").Append(phase.Verification).Append('\n');
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Hai package không có quan hệ thứ tự mà scope chồng nhau: thêm cạnh từ package sau (theo thứ tự id) tới package trước.
    /// Chỉ làm giảm song song, không bao giờ nới phạm vi; mỗi cạnh thêm được báo thành cảnh báo.
    /// </summary>
    private static List<WorkPackage> SerializeOverlaps(
        List<WorkPackage> packages,
        List<PackageIssue> issues
    )
    {
        var result = packages.ToList();
        for (var j = 1; j < result.Count; j++)
        for (var i = 0; i < j; i++)
        {
            if (!PackageScopes.Overlaps(result[i].FilesScope, result[j].FilesScope))
                continue;
            if (
                Reaches(result, result[j].Id, result[i].Id)
                || Reaches(result, result[i].Id, result[j].Id)
            )
                continue;
            result[j] = result[j] with { DependsOn = [.. result[j].DependsOn, result[i].Id] };
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Warning,
                    "DEPENDENCY_ADDED",
                    $"Scope của {result[i].Id} và {result[j].Id} chồng nhau: đã thêm phụ thuộc {result[j].Id} -> {result[i].Id}.",
                    result[j].Id
                )
            );
        }
        return result;
    }

    /// <summary>true nếu <paramref name="from"/> phụ thuộc (trực tiếp hoặc gián tiếp) vào <paramref name="to"/>.</summary>
    internal static bool Reaches(IReadOnlyList<WorkPackage> packages, string from, string to)
    {
        var byId = packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!byId.TryGetValue(current, out var p))
                continue;
            foreach (var d in p.DependsOn)
            {
                if (d == to)
                    return true;
                if (seen.Add(d))
                    stack.Push(d);
            }
        }
        return false;
    }
}
