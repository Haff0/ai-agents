using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Guardrails;

/// <summary>Measures actual Git changes and builds the patch itself; agent artifacts are not policy evidence.</summary>
public sealed class WorkspaceChangeGuard(
    IChangePolicyEvaluator evaluator,
    IOptions<ChangePolicy> policy,
    IOptions<WorkspaceOptions> workspace
) : IWorkspaceChangeGuard
{
    /// <summary>Workspace đang đo và token huỷ, dùng chung cho mọi lệnh git/đọc file của một lần đánh giá.</summary>
    private sealed record Probe(string WorkspacePath, CancellationToken Ct);

    private static readonly string[] ArtifactFiles =
    {
        "result.json",
        "changes.patch",
        "report.md",
        "verify.log",
    };

    public async Task<WorkspacePolicyReport> EvaluateAsync(
        string workspacePath,
        string baseCommit,
        IReadOnlyList<string> filesScope,
        ProjectChangePolicy? project,
        CancellationToken ct
    )
    {
        if (!Regex.IsMatch(baseCommit, "^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$"))
            throw new InvalidOperationException("Guardrail base commit is invalid.");
        try
        {
            if (HasSymlinkedArtifacts(workspacePath))
                return InspectionFailure("Run artifacts must not be symlinks.");
            var probe = new Probe(workspacePath, ct);
            var files = await ReadTrackedChangesAsync(probe, baseCommit);
            var untracked = await ListUntrackedAsync(probe);
            foreach (var path in untracked)
                files[path] = Describe(probe, path, default);
            var preliminary = evaluator.Evaluate(
                new(files.Values.ToArray(), 0),
                policy.Value,
                filesScope,
                project
            );
            if (preliminary.Decision == PolicyDecision.Denied)
                return new(preliminary, "");
            var patch = new StringBuilder(await TrackedPatchAsync(probe, baseCommit));
            if (!await AppendUntrackedAsync(probe, patch, files, untracked))
                return InspectionFailure("Diff inspection limit exceeded.");
            var text = patch.ToString();
            return new(
                evaluator.Evaluate(
                    new(files.Values.ToArray(), Encoding.UTF8.GetByteCount(text)),
                    policy.Value,
                    filesScope,
                    project
                ),
                text
            );
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or FormatException
                        or OverflowException
            )
        {
            return InspectionFailure("Git/file inspection failed; policy cannot be verified.");
        }
    }

    private static bool HasSymlinkedArtifacts(string workspacePath) =>
        new DirectoryInfo(Path.Combine(workspacePath, ".ai-run")).LinkTarget is not null
        || ArtifactFiles.Any(name =>
            new FileInfo(Path.Combine(workspacePath, ".ai-run", name)).LinkTarget is not null
        );

    /// <summary>File đã track thay đổi so với commit gốc (số dòng thêm/xoá từ <c>git diff --numstat</c>).</summary>
    private async Task<Dictionary<string, ChangedFile>> ReadTrackedChangesAsync(
        Probe probe,
        string baseCommit
    )
    {
        var stats = await Git(
            probe,
            "diff",
            "--numstat",
            "--no-renames",
            "--no-ext-diff",
            "--no-textconv",
            "-z",
            baseCommit,
            "--"
        );
        var files = new Dictionary<string, ChangedFile>(StringComparer.Ordinal);
        foreach (var stat in stats.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = stat.Split('\t', 3);
            if (parts.Length != 3)
                throw new InvalidOperationException("Cannot parse guardrail Git statistics.");
            var binary = parts[0] == "-" || parts[1] == "-";
            var added = binary
                ? 0
                : long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            var removed = binary
                ? 0
                : long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            files[parts[2]] = Describe(probe, parts[2], new(added, removed, binary));
        }
        return files;
    }

    private async Task<string[]> ListUntrackedAsync(Probe probe) =>
        (await Git(probe, "ls-files", "--others", "--exclude-standard", "-z"))
            .StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Artifact(p))
            .ToArray();

    private async Task<string> TrackedPatchAsync(Probe probe, string baseCommit) =>
        (
            await Git(
                probe,
                "diff",
                "--binary",
                "--no-renames",
                "--no-ext-diff",
                "--no-textconv",
                baseCommit,
                "--",
                ".",
                ":(exclude).ai-run"
            )
        ).StdOut;

    /// <summary>Thêm patch của từng file chưa track (và cập nhật số dòng/binary của nó); false nếu patch vượt giới hạn kiểm tra.</summary>
    private async Task<bool> AppendUntrackedAsync(
        Probe probe,
        StringBuilder patch,
        Dictionary<string, ChangedFile> files,
        string[] untracked
    )
    {
        foreach (var path in untracked)
        {
            var diff = await Git(
                probe,
                "diff",
                "--no-index",
                "--binary",
                "--no-ext-diff",
                "--no-textconv",
                "--",
                "/dev/null",
                path
            );
            patch.Append(diff.StdOut);
            var added = Regex
                .Matches(diff.StdOut, @"(?m)^@@ -0,0 \+1(?:,(\d+))? @@")
                .Sum(m =>
                    m.Groups[1].Success
                        ? long.Parse(
                            m.Groups[1].Value,
                            System.Globalization.CultureInfo.InvariantCulture
                        )
                        : 1L
                );
            files[path] = files[path] with
            {
                AddedLines = added,
                Binary = diff.StdOut.Contains("GIT binary patch", StringComparison.Ordinal),
            };
            if (patch.Length > 8_000_000)
                return false;
        }
        return true;
    }

    /// <summary>Số dòng thêm/xoá và cờ nhị phân của một file theo <c>git diff --numstat</c> (file chưa track: mặc định).</summary>
    private readonly record struct Stat(long Added, long Removed, bool Binary);

    private static ChangedFile Describe(Probe probe, string relative, Stat stat)
    {
        var (added, removed, binary) = stat;
        if (!ChangePolicyEvaluator.IsSafePath(relative))
            return new(relative, added, removed, 0);
        var current = new FileInfo(Path.Combine(probe.WorkspacePath, relative));
        var symlink = current.LinkTarget is not null;
        var parent = current.Directory;
        var root = Path.GetFullPath(probe.WorkspacePath).TrimEnd(Path.DirectorySeparatorChar);
        while (parent is not null && parent.FullName != root)
        {
            symlink |= parent.LinkTarget is not null;
            parent = parent.Parent;
        }
        var size = !symlink && current.Exists ? current.Length : 0;
        return new(
            relative,
            added,
            removed,
            size,
            binary,
            symlink || Directory.Exists(current.FullName)
        );
    }

    private async Task<GitResult> Git(Probe probe, params string[] args)
    {
        var result = await GitRunner.RunAsync(
            workspace.Value.GitExecutable,
            probe.WorkspacePath,
            args,
            probe.Ct,
            workspace.Value.GitTimeoutSeconds,
            maxOutputChars: 8_000_000
        );
        if (
            result.OutputTruncated
            || (!result.Ok && !(args.Contains("--no-index") && result.ExitCode == 1))
        )
            throw new InvalidOperationException("Cannot inspect changes within guardrail limits.");
        return result;
    }

    public async Task RestoreAsync(string workspacePath, string baseCommit, CancellationToken ct)
    {
        foreach (
            var args in new[] { new[] { "reset", "--hard", baseCommit }, new[] { "clean", "-fdq" } }
        )
        {
            var result = await GitRunner.RunAsync(
                workspace.Value.GitExecutable,
                workspacePath,
                args,
                ct,
                workspace.Value.GitTimeoutSeconds
            );
            if (!result.Ok)
                throw new InvalidOperationException("Cannot restore a policy-rejected workspace.");
        }
    }

    private static bool Artifact(string path) =>
        path == ".ai-run" || path.StartsWith(".ai-run/", StringComparison.Ordinal);

    private static WorkspacePolicyReport InspectionFailure(string detail) =>
        new(
            new(
                PolicyDecision.Denied,
                new[] { new PolicyViolation("InspectionFailed", "", detail) }
            ),
            ""
        );
}
