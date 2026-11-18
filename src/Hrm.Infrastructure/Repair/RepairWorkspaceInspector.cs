using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Repair;

/// <summary>Freeze tests and validation configuration by content, including untracked test files and deletions.</summary>
public sealed class RepairWorkspaceInspector(
    IWorkspaceChangeGuard guard,
    IOptions<WorkspaceOptions> options
) : IRepairWorkspaceInspector
{
    public async Task<RepairInspection> InspectAsync(RepairRequest request, CancellationToken ct)
    {
        var measured = await guard.EvaluateAsync(
            request.WorkspacePath,
            request.BaseCommit,
            request.FilesScope,
            request.ProjectPolicy,
            ct
        );
        if (measured.Verdict.Decision != PolicyDecision.Allowed)
            return new(measured.Patch, "", measured.Verdict);
        var paths = await ListInventoryAsync(request.WorkspacePath, ct);
        var testRoots = paths
            .Where(p =>
                p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                && IsTestProject(request.WorkspacePath, p)
            )
            .Select(p => Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "")
            .ToArray();
        var frozen = paths.Where(p =>
            Protected(p)
            || testRoots.Any(root =>
                root.Length == 0 || p.StartsWith(root + "/", StringComparison.Ordinal)
            )
        );
        var fingerprint = await FingerprintAsync(request.WorkspacePath, frozen, ct);
        return new(measured.Patch, fingerprint, measured.Verdict);
    }

    /// <summary>Danh sách file theo git (đã track + chưa track, không ignore), đã sắp xếp và giới hạn số lượng.</summary>
    private async Task<string[]> ListInventoryAsync(string workspacePath, CancellationToken ct)
    {
        var files = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            workspacePath,
            new[] { "ls-files", "--cached", "--others", "--exclude-standard", "-z" },
            ct,
            options.Value.GitTimeoutSeconds,
            maxOutputChars: 1024 * 1024
        );
        if (!files.Ok || files.OutputTruncated)
            throw new InvalidOperationException("Repair file inventory failed.");
        var paths = files
            .StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        if (paths.Length > 50000)
            throw new InvalidOperationException("Repair inventory exceeds limits.");
        return paths;
    }

    /// <summary>Băm nội dung các file cần đóng băng (test, cấu hình), bỏ qua artifact và thư mục build.</summary>
    private static async Task<string> FingerprintAsync(
        string workspacePath,
        IEnumerable<string> frozen,
        CancellationToken ct
    )
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in frozen)
        {
            if (
                path.StartsWith(".ai-run/", StringComparison.Ordinal)
                || path.Split('/').Any(p => p is "obj" or "bin")
            )
                continue;
            if (!Hrm.Infrastructure.Guardrails.ChangePolicyEvaluator.IsSafePath(path))
                throw new InvalidOperationException("Unsafe repair inventory path.");
            var file = RequireInspectable(workspacePath, path);
            hasher.AppendData(Encoding.UTF8.GetBytes(path + "\0"));
            if (file.Exists)
            {
                await using var stream = file.OpenRead();
                var digest = await SHA256.HashDataAsync(stream, ct);
                hasher.AppendData(digest);
            }
            else
                hasher.AppendData(Encoding.UTF8.GetBytes("missing"));
        }
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    /// <summary>Từ chối file nằm sau symlink hoặc quá lớn để băm.</summary>
    private static FileInfo RequireInspectable(string workspacePath, string path)
    {
        var file = new FileInfo(Path.Combine(workspacePath, path));
        for (
            var dir = file.Directory;
            dir is not null && dir.FullName != Path.GetFullPath(workspacePath);
            dir = dir.Parent
        )
            if (dir.LinkTarget is not null)
                throw new InvalidOperationException("Symlinked repair configuration.");
        if (file.LinkTarget is not null || file.Exists && file.Length > 16 * 1024 * 1024)
            throw new InvalidOperationException("Uninspectable repair configuration.");
        return file;
    }

    private static bool IsTestProject(string workspacePath, string path)
    {
        if (TestPath(path))
            return true;
        var file = new FileInfo(Path.Combine(workspacePath, path));
        if (!file.Exists || file.LinkTarget is not null || file.Length > 1024 * 1024)
            return true;
        var content = File.ReadAllText(file.FullName);
        return content.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
            || content.Contains("IsTestProject", StringComparison.OrdinalIgnoreCase)
            || content.Contains("xunit", StringComparison.OrdinalIgnoreCase)
            || content.Contains("NUnit", StringComparison.OrdinalIgnoreCase)
            || content.Contains("MSTest", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TestPath(string path) =>
        path.Split('/')
            .Any(part =>
                part.Contains("test", StringComparison.OrdinalIgnoreCase)
                || part.Contains("spec", StringComparison.OrdinalIgnoreCase)
            );

    private static bool Protected(string path) =>
        TestPath(path)
        || path.StartsWith(".github/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(".config/", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".runsettings", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".config", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".sh", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
}
