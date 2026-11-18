using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Approvals;

/// <summary>Conservative approval rules; all thresholds are inclusive. Values must be validated at startup.</summary>
public sealed class ApprovalOptions
{
    public const string SectionName = "Approval";
    public bool Enabled { get; set; } = true;
    public bool RequireDifferentApprover { get; set; } = true;
    public int ExpiryHours { get; set; } = 24;
    public int MaxFilesWithoutApproval { get; set; } = 20;
    public int MaxChangedLinesWithoutApproval { get; set; } = 500;
    public int MaxDeletedFilesWithoutApproval { get; set; } = 0;
    public int MinimumComplexity { get; set; } = 4;
    public string[] SensitivePaths { get; set; } =
    [
        ".github/**",
        "**/migrations/**",
        "*.env*",
        "**/*.env*",
        "**/Dockerfile*",
        "docker-compose*.yml",
    ];

    public void Validate()
    {
        if (ExpiryHours is < 1 or > 720)
            throw new InvalidOperationException("Approval:ExpiryHours must be 1..720.");
        if (
            MaxFilesWithoutApproval < 0
            || MaxChangedLinesWithoutApproval < 0
            || MaxDeletedFilesWithoutApproval < 0
        )
            throw new InvalidOperationException("Approval thresholds cannot be negative.");
        if (MinimumComplexity is < 1 or > 10)
            throw new InvalidOperationException("Approval:MinimumComplexity must be 1..10.");
        if (SensitivePaths is null || SensitivePaths.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException(
                "Approval:SensitivePaths must contain valid globs."
            );
    }
}

public sealed record DiffSummary(
    IReadOnlyList<string> Paths,
    int AddedLines,
    int DeletedLines,
    int DeletedFiles = 0
)
{
    public int ChangedLines => checked(AddedLines + DeletedLines);
}

public sealed record ApprovalAssessment(bool Required, IReadOnlyList<string> Reasons);

public interface IApprovalPolicy
{
    bool Enabled { get; }
    ApprovalAssessment Evaluate(DiffSummary? diff, int complexity = 1);
}

/// <summary>Fail closed on malformed paths/counts; compare paths using repository-relative POSIX globs.</summary>
public sealed class ApprovalPolicy : IApprovalPolicy
{
    private readonly ApprovalOptions _options;
    public bool Enabled => _options.Enabled;

    public ApprovalPolicy(IOptions<ApprovalOptions> options)
    {
        _options = options.Value;
        _options.Validate();
    }

    public ApprovalAssessment Evaluate(DiffSummary? diff, int complexity = 1)
    {
        if (!_options.Enabled)
            return new(false, Array.Empty<string>());
        var reasons = new List<string>();
        if (complexity >= _options.MinimumComplexity)
            reasons.Add("complexity");
        if (diff is null)
            return new(reasons.Count > 0, reasons);

        if (diff.AddedLines < 0 || diff.DeletedLines < 0 || diff.DeletedFiles < 0)
            return new(true, new[] { "invalid_diff" });
        if (diff.Paths.Count > _options.MaxFilesWithoutApproval)
            reasons.Add("file_count");
        if ((long)diff.AddedLines + diff.DeletedLines > _options.MaxChangedLinesWithoutApproval)
            reasons.Add("changed_lines");
        if (diff.DeletedFiles > _options.MaxDeletedFilesWithoutApproval)
            reasons.Add("deleted_files");

        foreach (var input in diff.Paths)
        {
            var path = input?.Replace('\\', '/') ?? "";
            if (
                path.Length == 0
                || path.StartsWith('/')
                || path.Split('/').Any(s => s is ".." or ".")
            )
            {
                reasons.Add("invalid_path");
                break;
            }
            if (_options.SensitivePaths.Any(glob => Matches(glob, path)))
            {
                reasons.Add("sensitive_path");
                break;
            }
        }
        return new(reasons.Count > 0, reasons);
    }

    /// <summary>Xử lý <c>**</c> tại vị trí <paramref name="i"/> (dấu <c>*</c> thứ nhất): <c>**/</c> khớp cả thư mục con tuỳ chọn, <c>**</c> khớp mọi thứ; cập nhật chỉ số đã tiêu thụ.</summary>
    private static string DoubleStar(string glob, ref int i)
    {
        i++;
        if (i + 1 < glob.Length && glob[i + 1] == '/')
        {
            i++;
            return "(?:.*/)?";
        }
        return ".*";
    }

    private static bool Matches(string glob, string path)
    {
        var pattern = "^";
        glob = glob.Replace('\\', '/');
        for (var i = 0; i < glob.Length; i++)
        {
            if (glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
                pattern += DoubleStar(glob, ref i);
            else if (glob[i] == '*')
                pattern += "[^/]*";
            else if (glob[i] == '?')
                pattern += "[^/]";
            else
                pattern += Regex.Escape(glob[i].ToString());
        }
        return Regex.IsMatch(
            path,
            pattern + "$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(100)
        );
    }
}
