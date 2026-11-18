using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Dispatch;

public sealed class CandidateWorkspaceCleaner(IOptions<WorkspaceOptions> options)
    : ICandidateWorkspaceCleaner
{
    private const string HostBranchPrefixPattern =
        @"^ai/[A-Za-z0-9._-]+/[A-Za-z0-9._-]+-(c[1-3]|baseline)-[a-f0-9]{32}$";
    private const int MaxInventoryChars = 64000;

    public async Task DeleteBranchesAsync(
        string repoPath,
        string branchPrefix,
        CancellationToken ct,
        string? keepBranch = null
    )
    {
        if (!Regex.IsMatch(branchPrefix, HostBranchPrefixPattern))
            throw new ArgumentException("Only host-generated candidate branches may be deleted.");
        var root = Path.GetFullPath(options.Value.RootPath);
        WorkspaceFiles.Safe(root, repoPath);
        await using var gate = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(root, repoPath, "repo"),
            TimeSpan.FromSeconds(Math.Max(30, options.Value.GitTimeoutSeconds)),
            ct
        );
        var branches = await ListBranchesAsync(repoPath, branchPrefix, ct);
        foreach (var branch in OwnedBranches(branches, branchPrefix, keepBranch))
            await DeleteBranchAsync(repoPath, branch, ct);
    }

    private async Task<string> ListBranchesAsync(
        string repoPath,
        string branchPrefix,
        CancellationToken ct
    )
    {
        var branches = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            repoPath,
            new[]
            {
                "for-each-ref",
                "--format=%(refname:short)",
                "refs/heads/" + branchPrefix + "*",
            },
            ct,
            options.Value.GitTimeoutSeconds,
            maxOutputChars: MaxInventoryChars
        );
        if (!branches.Ok || branches.OutputTruncated)
            throw new WorkspaceException("Candidate branch inventory failed.");
        return branches.StdOut;
    }

    private static IEnumerable<string> OwnedBranches(
        string inventory,
        string branchPrefix,
        string? keepBranch
    ) =>
        inventory
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(b => b.Trim())
            .Where(b => b != keepBranch)
            .Where(b =>
                b == branchPrefix
                || Regex.IsMatch(b, "^" + Regex.Escape(branchPrefix) + @"-r[0-9]+$")
            );

    private async Task DeleteBranchAsync(string repoPath, string branch, CancellationToken ct)
    {
        var deleted = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            repoPath,
            new[] { "branch", "-D", "--", branch },
            ct,
            options.Value.GitTimeoutSeconds
        );
        if (!deleted.Ok)
            throw new WorkspaceException(
                "Candidate branch could not be deleted after workspace cleanup."
            );
    }
}
