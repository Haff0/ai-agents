using Hrm.Application.Abstractions.Dispatch;

namespace Hrm.Application.Features.Dispatch;

/// <param name="Issues">Mọi vấn đề theo từng file cộng vấn đề của đồ thị (đã gộp, không trùng).</param>
public sealed record PlanLoadResult(
    IReadOnlyList<WorkPackage> Packages,
    PackageGraph Graph,
    IReadOnlyList<PackageIssue> Issues
)
{
    public bool Ok => Graph.IsValid && Issues.All(i => !i.IsError);
}

/// <summary>Đọc <c>director/work-packages/&lt;plan&gt;/*.md</c> thành đồ thị package đã kiểm tra.</summary>
public static class WorkPackageLoader
{
    private const long MaxFileBytes = 256 * 1024;

    public static PlanLoadResult LoadDirectory(
        string directory,
        string planId,
        bool rejectScopeOverlap = true
    )
    {
        var issues = new List<PackageIssue>();
        var packages = new List<WorkPackage>();

        if (!Directory.Exists(directory))
        {
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.Io,
                    $"Không có thư mục package '{directory}'."
                )
            );
            return new PlanLoadResult(
                packages,
                PackageGraph.Build(Array.Empty<WorkPackage>()),
                issues
            );
        }

        var files = Directory
            .EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly)
            .Where(f => !IsIgnored(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();

        foreach (var file in files)
            LoadFile(file, planId, issues, packages);

        // Chỉ dựng đồ thị khi mọi file đều đọc được: thiếu một package sẽ làm báo cáo "phụ thuộc không tồn tại" gây nhiễu.
        var graph = issues.Any(i => i.IsError)
            ? PackageGraph.Build(Array.Empty<WorkPackage>(), rejectScopeOverlap)
            : PackageGraph.Build(packages, rejectScopeOverlap);
        if (!issues.Any(i => i.IsError))
            issues.AddRange(graph.Issues);

        return new PlanLoadResult(packages, graph, issues);
    }

    private static void LoadFile(
        string file,
        string planId,
        List<PackageIssue> issues,
        List<WorkPackage> packages
    )
    {
        var name = Path.GetFileName(file);
        try
        {
            if (new FileInfo(file).Length > MaxFileBytes)
            {
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.Io,
                        $"File quá lớn (> {MaxFileBytes / 1024} KB).",
                        null,
                        name
                    )
                );
                return;
            }

            var parsed = WorkPackageParser.Parse(File.ReadAllText(file), name, planId);
            issues.AddRange(parsed.Issues);
            if (parsed.Package is not null)
                packages.Add(parsed.Package);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.Io,
                    $"Không đọc được file: {ex.Message}",
                    null,
                    name
                )
            );
        }
    }

    private static bool IsIgnored(string fileName) =>
        fileName.StartsWith('_')
        || fileName.Equals("README.md", StringComparison.OrdinalIgnoreCase);
}
