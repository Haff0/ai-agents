namespace Hrm.Application.Features.Dispatch;

public enum IssueSeverity
{
    /// <summary>Không chặn điều phối (khoá lạ, ghi chú).</summary>
    Warning,

    /// <summary>Chặn điều phối: package/DAG không hợp lệ.</summary>
    Error,
}

/// <summary>Một vấn đề phát hiện khi đọc package hoặc dựng DAG. <see cref="Code"/> ổn định để máy xử lý.</summary>
public sealed record PackageIssue(
    IssueSeverity Severity,
    string Code,
    string Message,
    string? PackageId = null,
    string? Source = null
)
{
    public bool IsError => Severity == IssueSeverity.Error;

    public override string ToString()
    {
        var where = Source ?? PackageId;
        return where is null ? $"[{Code}] {Message}" : $"[{Code}] {where}: {Message}";
    }
}

public static class PackageIssueCodes
{
    public const string FrontMatter = "FRONT_MATTER";
    public const string Yaml = "YAML";
    public const string MissingField = "MISSING_FIELD";
    public const string InvalidField = "INVALID_FIELD";
    public const string UnknownField = "UNKNOWN_FIELD";
    public const string DuplicateField = "DUPLICATE_FIELD";
    public const string BranchMismatch = "BRANCH_MISMATCH";
    public const string TierBelowRole = "TIER_BELOW_ROLE";
    public const string PlanMismatch = "PLAN_MISMATCH";
    public const string DuplicateId = "DUPLICATE_ID";
    public const string UnknownDependency = "UNKNOWN_DEPENDENCY";
    public const string SelfDependency = "SELF_DEPENDENCY";
    public const string Cycle = "CYCLE";
    public const string ScopeOverlap = "SCOPE_OVERLAP";
    public const string NoPackages = "NO_PACKAGES";
    public const string Io = "IO";
}
