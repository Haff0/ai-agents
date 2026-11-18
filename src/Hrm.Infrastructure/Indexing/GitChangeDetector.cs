using System.Globalization;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Đọc thay đổi giữa hai commit bằng git (plan 010 phase 3): <c>git diff --name-status -z -M</c> cho Added/Modified/Deleted/Renamed
/// và <c>git ls-tree -r -z --long</c> cho danh sách file kèm chế độ/kích thước (để bỏ symlink, submodule, file quá lớn trước khi đọc).
/// Đầu ra luôn dùng <c>-z</c> nên tên file có ký tự lạ không bị git bọc nháy/escape.
/// </summary>
public sealed class GitChangeDetector : IGitChangeDetector
{
    private static readonly Regex CommitRegex = new("^[0-9a-fA-F]{7,64}$", RegexOptions.Compiled);

    private readonly WorkspaceOptions _options;

    public GitChangeDetector(IOptions<WorkspaceOptions> options) => _options = options.Value;

    public async Task<bool> CommitExistsAsync(
        string workTreePath,
        string commit,
        CancellationToken ct
    )
    {
        if (!CommitRegex.IsMatch(commit))
            return false;
        var result = await RunAsync(workTreePath, ct, "cat-file", "-e", $"{commit}^{{commit}}");
        return result.Ok;
    }

    public async Task<IReadOnlyList<FileChange>> DiffAsync(
        string workTreePath,
        string fromCommit,
        string toCommit,
        CancellationToken ct
    )
    {
        RequireCommit(fromCommit);
        RequireCommit(toCommit);
        var result = await RunAsync(
            workTreePath,
            ct,
            "-c",
            "core.quotepath=off",
            "diff",
            "--name-status",
            "-z",
            "-M",
            "--no-color",
            fromCommit,
            toCommit,
            "--"
        );
        if (!result.Ok)
            throw new InvalidOperationException(
                $"git diff failed (exit {result.ExitCode}): {result.StdErr.Trim()}"
            );
        return ParseNameStatus(result.StdOut);
    }

    public async Task<IReadOnlyList<TreeEntry>> ListTreeAsync(
        string workTreePath,
        string commit,
        CancellationToken ct
    )
    {
        RequireCommit(commit);
        var result = await RunAsync(
            workTreePath,
            ct,
            "ls-tree",
            "-r",
            "-z",
            "--long",
            commit,
            "--"
        );
        if (!result.Ok)
            throw new InvalidOperationException(
                $"git ls-tree failed (exit {result.ExitCode}): {result.StdErr.Trim()}"
            );
        return ParseLsTree(result.StdOut);
    }

    /// <summary>Phân tích đầu ra <c>--name-status -z</c>: <c>A\0path\0</c>, <c>R100\0old\0new\0</c>...</summary>
    internal static IReadOnlyList<FileChange> ParseNameStatus(string output)
    {
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new List<FileChange>();

        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            switch (status[0])
            {
                case 'A':
                    if (i + 1 < parts.Length)
                        changes.Add(new FileChange(FileChangeKind.Added, parts[++i]));
                    break;
                case 'M':
                case 'T':
                    if (i + 1 < parts.Length)
                        changes.Add(new FileChange(FileChangeKind.Modified, parts[++i]));
                    break;
                case 'D':
                    if (i + 1 < parts.Length)
                        changes.Add(new FileChange(FileChangeKind.Deleted, parts[++i]));
                    break;
                case 'R':
                    if (i + 2 < parts.Length)
                    {
                        changes.Add(
                            new FileChange(FileChangeKind.Renamed, parts[i + 2], parts[i + 1])
                        );
                        i += 2;
                    }
                    break;
                case 'C':
                    // Bản sao: file đích là file mới.
                    if (i + 2 < parts.Length)
                    {
                        changes.Add(new FileChange(FileChangeKind.Added, parts[i + 2]));
                        i += 2;
                    }
                    break;
                default:
                    // Trạng thái lạ (U: chưa hợp nhất, X...): bỏ qua cả đường dẫn đi kèm.
                    if (i + 1 < parts.Length)
                        i++;
                    break;
            }
        }

        return changes;
    }

    /// <summary>Phân tích <c>ls-tree -r -z --long</c>: <c>&lt;mode&gt; &lt;type&gt; &lt;sha&gt; &lt;size&gt;\t&lt;path&gt;\0</c>.</summary>
    internal static IReadOnlyList<TreeEntry> ParseLsTree(string output)
    {
        var entries = new List<TreeEntry>();
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab <= 0)
                continue;

            var meta = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length < 4)
                continue;

            var size = long.TryParse(
                meta[3],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed
            )
                ? parsed
                : 0;
            entries.Add(new TreeEntry(record[(tab + 1)..], meta[0], size, meta[2]));
        }

        return entries;
    }

    private static void RequireCommit(string commit)
    {
        if (!CommitRegex.IsMatch(commit))
            throw new ArgumentException("Invalid commit id.", nameof(commit));
    }

    private Task<GitResult> RunAsync(
        string workTreePath,
        CancellationToken ct,
        params string[] args
    ) =>
        GitRunner.RunAsync(
            _options.GitExecutable,
            workTreePath,
            args,
            ct,
            _options.GitTimeoutSeconds
        );
}
