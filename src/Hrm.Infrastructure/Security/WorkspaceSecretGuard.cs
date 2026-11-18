using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Security;

/// <summary>Scans actual Git changes, AI commit history and untracked files, independently of agent artifacts.</summary>
public sealed class WorkspaceSecretGuard(
    ISecretScanner scanner,
    IOptions<WorkspaceOptions> workspace,
    IOptions<SecretScanOptions> options
) : IWorkspaceSecretGuard
{
    public async Task<IReadOnlyList<SecretFinding>> ScanAsync(
        string workspacePath,
        string baseCommit,
        CancellationToken ct
    )
    {
        if (!Regex.IsMatch(baseCommit, "^[a-fA-F0-9]{40}([a-fA-F0-9]{24})?$"))
            throw new InvalidOperationException("Invalid secret scan base commit.");
        var found = new List<SecretFinding>();
        var commits = (await Git("rev-list", "--max-count=201", baseCommit + "..HEAD")).Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries
        );
        if (commits.Length > 200)
            return new[] { new SecretFinding("scan-commit-limit", "git", 0, "") };
        foreach (var commit in commits)
            found.AddRange(
                scanner.ScanDiff(
                    await Git(
                        "diff-tree",
                        "-m",
                        "--root",
                        "--no-commit-id",
                        "--no-renames",
                        "--no-ext-diff",
                        "--no-textconv",
                        "-p",
                        commit.Trim()
                    )
                )
            );
        found.AddRange(
            scanner.ScanDiff(
                await Git("diff", "--no-ext-diff", "--no-textconv", "--no-renames", baseCommit)
            )
        );
        var untracked = (await Git("ls-files", "--others", "--exclude-standard", "-z")).Split(
            '\0',
            StringSplitOptions.RemoveEmptyEntries
        );
        foreach (var relative in untracked)
        {
            if (relative.StartsWith(".ai-run/", StringComparison.Ordinal))
                continue;
            found.AddRange(scanner.ScanText(relative, relative));
            var file = Path.Combine(workspacePath, relative);
            var info = new FileInfo(file);
            if (info.LinkTarget is not null || info.Length > options.Value.MaxScanChars)
            {
                found.Add(new("scan-file-limit", "untracked", 0, ""));
                continue;
            }
            var text = await File.ReadAllTextAsync(file, ct);
            if (text.Contains('\0'))
                found.Add(new("unscannable-binary", "untracked", 0, ""));
            else
                found.AddRange(scanner.ScanText(text, relative));
        }
        return RegexSecretScanner.Limit(found, "git");

        async Task<string> Git(params string[] args)
        {
            var result = await GitRunner.RunAsync(
                workspace.Value.GitExecutable,
                workspacePath,
                args,
                ct,
                workspace.Value.GitTimeoutSeconds
            );
            if (!result.Ok)
                throw new InvalidOperationException("Cannot scan Git changes for secrets.");
            return result.StdOut;
        }
    }
}
