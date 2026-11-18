using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Features.Plans;

public static class DagIssueCodes
{
    public const string SplitSuggested = "SPLIT_SUGGESTED";
    public const string SensitiveArea = "SENSITIVE_AREA";
    public const string BroadScope = "BROAD_SCOPE";
    public const string ReadScopeMissing = "READ_SCOPE_MISSING";
    public const string MissingDependency = "MISSING_DEPENDENCY";
    public const string UnknownPath = "UNKNOWN_PATH";
    public const string TierRaised = "TIER_RAISED";
    public const string UnknownRepoAlias = "UNKNOWN_REPO_ALIAS";
}

/// <param name="Packages">Package sau khi áp quy tắc ép buộc (tier tối thiểu); phạm vi không bao giờ bị nới.</param>
public sealed record DagValidation(
    IReadOnlyList<WorkPackage> Packages,
    IReadOnlyList<PackageIssue> Issues
)
{
    public bool HasErrors => Issues.Any(i => i.IsError);
}

/// <summary>Cho phép cắm chỉ mục mã (plan 010) và sàn tier của router (plan 002) mà không phụ thuộc cài đặt cụ thể.</summary>
public sealed record DagValidatorOptions(
    int MaxScopeEntries = 10,
    int MaxProjects = 2,
    Func<string, bool>? PathExists = null,
    Func<WorkPackage, ModelTier>? RouterFloor = null,
    IReadOnlySet<string>? KnownRepoAliases = null
);

/// <summary>
/// Kiểm DAG nâng cao (plan 055 phase 4) áp cho MỌI package, viết tay hay do máy đề xuất. Kết quả xác định.
/// </summary>
public static class DagValidator
{
    private static readonly Regex[] Sensitive =
    [
        new(@"(^|/)Migrations(/|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(
            @"(^|/)(auth|authentication|authorization|security)(/|\.|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        ),
        new(@"secret|\.env|credential|token", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(
            @"^\.github/|^\.gitlab|azure-pipelines|(^|/)ci(/|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        ),
        new(
            @"(^|/)Dockerfile|docker-compose|(^|/)docker/",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        ),
    ];

    private static readonly Regex Project = new(@"^(src|tests)/([^/]+)", RegexOptions.Compiled);

    public static DagValidation Validate(
        IEnumerable<WorkPackage> packages,
        DagValidatorOptions? options = null
    )
    {
        options ??= new DagValidatorOptions();
        var list = packages.ToList();
        var graph = PackageGraph.Build(list);
        var issues = new List<PackageIssue>(graph.Issues);
        var result = new List<WorkPackage>(list.Count);

        foreach (var p in list)
        {
            var package = p;
            void Add(IssueSeverity s, string code, string msg) =>
                issues.Add(new PackageIssue(s, code, msg, package.Id));

            // Đa repo: alias phải được khai báo cho PlanRun (alias lạ bị từ chối, không đoán).
            if (package.RepoAlias is { } alias && options.KnownRepoAliases?.Contains(alias) != true)
                Add(
                    IssueSeverity.Error,
                    DagIssueCodes.UnknownRepoAlias,
                    $"repo_alias '{alias}' không được khai báo cho PlanRun này."
                );

            // Phạm vi
            foreach (var pattern in package.FilesScope)
            {
                if (pattern is "**" or "*" or "**/*")
                    Add(
                        IssueSeverity.Error,
                        DagIssueCodes.BroadScope,
                        $"files_scope '{pattern}' bao trùm toàn repo."
                    );
                else if (Regex.IsMatch(pattern, @"^[^/]+/\*\*$"))
                    Add(
                        IssueSeverity.Warning,
                        DagIssueCodes.BroadScope,
                        $"files_scope '{pattern}' rất rộng; nên thu hẹp."
                    );
            }

            var projects = package
                .FilesScope.Select(s => Project.Match(s))
                .Where(m => m.Success)
                .Select(m => m.Value)
                .Distinct(StringComparer.Ordinal)
                .Count();
            if (
                package.FilesScope.Count > options.MaxScopeEntries
                || projects > options.MaxProjects
            )
                Add(
                    IssueSeverity.Warning,
                    DagIssueCodes.SplitSuggested,
                    $"Package chạm {package.FilesScope.Count} mục scope và {projects} project; nên tách."
                );

            // Vùng nhạy cảm: tier tối thiểu T3 (director/roles.md); reviewer bắt buộc vì role ghi file luôn qua review gate.
            var min = (int)Floor(package, options);
            var sensitive =
                !PackageRoles.IsReadOnly(package.Role)
                && package.FilesScope.Any(s => Sensitive.Any(r => r.IsMatch(s)));
            if (sensitive)
            {
                Add(
                    IssueSeverity.Warning,
                    DagIssueCodes.SensitiveArea,
                    "Chạm vùng nhạy cảm: tier tối thiểu T3 và bắt buộc review."
                );
                min = Math.Max(min, (int)ModelTier.T3);
            }

            var current = TierNumber(package.Tier);
            if (min > 0 && (current is null || current < min))
            {
                package = package with { Tier = $"T{min}", RoutingSource = "rule" };
                Add(IssueSeverity.Warning, DagIssueCodes.TierRaised, $"Tier được nâng lên T{min}.");
            }

            // read_scope: đường dẫn nhắc trong thân nhưng không nằm trong scope nào của package.
            var referenced = ScopeTokens.Extract(package.Body);
            foreach (var path in referenced)
                if (
                    !package
                        .FilesScope.Concat(package.ReadScope)
                        .Any(s => PackageScopes.PatternsOverlap(s, path))
                )
                    Add(
                        IssueSeverity.Warning,
                        DagIssueCodes.ReadScopeMissing,
                        $"Thân package nhắc '{path}' nhưng không có trong files_scope/read_scope."
                    );

            if (options.PathExists is { } exists)
                foreach (var read in package.ReadScope.Where(r => !r.Contains('*')))
                    if (!exists(read))
                        Add(
                            IssueSeverity.Warning,
                            DagIssueCodes.UnknownPath,
                            $"read_scope '{read}' không có trong chỉ mục mã."
                        );

            result.Add(package);
        }

        // Phụ thuộc thiếu: package đọc vùng mà package khác ghi mà không có thứ tự.
        foreach (var reader in result)
        {
            var reads = reader
                .ReadScope.Concat(ScopeTokens.Extract(reader.Body))
                .Distinct()
                .ToList();
            foreach (var writer in result.Where(w => w.Id != reader.Id && w.FilesScope.Count > 0))
            {
                if (
                    RuleBasedDecomposer.Reaches(result, reader.Id, writer.Id)
                    || RuleBasedDecomposer.Reaches(result, writer.Id, reader.Id)
                )
                    continue;
                if (PackageScopes.Overlaps(reader.FilesScope, writer.FilesScope))
                    continue; // đã là lỗi SCOPE_OVERLAP
                if (reads.Any(r => PackageScopes.Overlaps([r], writer.FilesScope)))
                    issues.Add(
                        new PackageIssue(
                            IssueSeverity.Warning,
                            DagIssueCodes.MissingDependency,
                            $"{reader.Id} đọc vùng mà {writer.Id} ghi nhưng không có quan hệ thứ tự.",
                            reader.Id
                        )
                    );
            }
        }

        return new DagValidation(result, Dedupe(issues));
    }

    private static ModelTier Floor(WorkPackage p, DagValidatorOptions options)
    {
        var role = PackageRoles.MinTier(p.Role);
        var router = options.RouterFloor?.Invoke(p) ?? ModelTier.T0;
        return (ModelTier)Math.Max((int)role, (int)router);
    }

    private static int? TierNumber(string? tier) =>
        tier is { Length: 2 } && tier[0] == 'T' && char.IsDigit(tier[1]) ? tier[1] - '0' : null;

    private static List<PackageIssue> Dedupe(List<PackageIssue> issues) =>
        issues.Distinct().ToList();
}
