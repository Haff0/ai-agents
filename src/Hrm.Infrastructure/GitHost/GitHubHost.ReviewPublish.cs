using System.Text.Json;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Infrastructure.Workspace;

namespace Hrm.Infrastructure.GitHost;

public sealed partial class GitHubHost
{
    public async Task UpdateReviewBranchAsync(ReviewBranchUpdate request, CancellationToken ct)
    {
        var repository = GitHostPolicy.ParseGitHubRepository(request.RepositoryUrl);
        GitHostPolicy.ValidateSource(request.HeadBranch);
        if (!request.HeadBranch.StartsWith("ai/", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Review publication requires an existing ai/* branch."
            );
        ValidateSha(request.ExpectedHeadSha);
        ValidateSha(request.CommitSha);
        var path = WorkspaceFiles.Safe(_workspace.RootPath, request.LocalRepositoryPath);
        await using var repoLock = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(_workspace.RootPath, path, "repo"),
            TimeSpan.FromSeconds(_workspace.GitTimeoutSeconds),
            ct
        );
        await EnsureReviewOriginMatchesAsync(path, repository, ct);
        await EnsureAppendsOneCommitAsync(path, request, ct);
        await EnsureReviewDiffAllowedAsync(path, request, ct);
        var actualHead = await ReadOwnedPullRequestHeadAsync(request, repository, ct);
        if (actualHead == request.CommitSha)
            return; // Reconcile an acknowledged-lost push without writing again.
        if (actualHead != request.ExpectedHeadSha)
            throw new InvalidOperationException("Review head advanced; manual review required.");
        // The destination is the validated existing PR branch. Normal fast-forward push rejects concurrent advancement.
        var hooks = WorkspaceFiles.Safe(
            _workspace.RootPath,
            Path.Combine(_workspace.RootPath, ".review-hooks")
        );
        Directory.CreateDirectory(hooks);
        await ReviewGit(
            path,
            ct,
            "-c",
            "core.hooksPath=" + hooks,
            "push",
            "--porcelain",
            "origin",
            request.CommitSha + ":refs/heads/" + request.HeadBranch
        );
    }

    private async Task EnsureReviewOriginMatchesAsync(
        string path,
        GitHubRepository repository,
        CancellationToken ct
    )
    {
        var remote = (await ReviewGit(path, ct, "remote", "get-url", "origin")).Trim();
        if (
            !GitHostPolicy
                .ParseGitHubRepository(remote)
                .Slug.Equals(repository.Slug, StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidOperationException("Review origin mismatch.");
    }

    /// <summary>Commit cần đẩy phải là con trực tiếp, duy nhất của head đã ghim.</summary>
    private async Task EnsureAppendsOneCommitAsync(
        string path,
        ReviewBranchUpdate request,
        CancellationToken ct
    )
    {
        var parents = (
            await ReviewGit(path, ct, "rev-list", "--parents", "-n", "1", request.CommitSha, "--")
        )
            .Trim()
            .Split(' ');
        if (
            parents.Length != 2
            || parents[0] != request.CommitSha
            || parents[1] != request.ExpectedHeadSha
        )
            throw new InvalidOperationException(
                "Review publication must append exactly one commit to the pinned head."
            );
    }

    private async Task EnsureReviewDiffAllowedAsync(
        string path,
        ReviewBranchUpdate request,
        CancellationToken ct
    )
    {
        var diff = await ReviewGit(
            path,
            ct,
            "diff",
            "--no-ext-diff",
            "--no-color",
            "--unified=0",
            request.ExpectedHeadSha,
            request.CommitSha,
            "--"
        );
        if (string.IsNullOrWhiteSpace(diff) || _scanner.ScanDiff(diff).Count > 0)
            throw new InvalidOperationException(
                "Review publication blocked by diff/secret policy."
            );
    }

    /// <summary>PR phải còn mở, do bot của HRM tạo từ đúng nhánh ai/* của repository này và có nhãn ai-generated; trả SHA head hiện tại.</summary>
    private async Task<string?> ReadOwnedPullRequestHeadAsync(
        ReviewBranchUpdate request,
        GitHubRepository repository,
        CancellationToken ct
    )
    {
        var prefix = ReviewPrefix(request.RepositoryUrl, request.Number);
        using var current = await ReviewSend(
            HttpMethod.Get,
            $"{prefix}/pulls/{request.Number}",
            null,
            ct
        );
        var pr = current!.RootElement;
        var head = pr.GetProperty("head");
        if (
            pr.GetProperty("state").GetString() != "open"
            || pr.TryGetProperty("merged_at", out var merged)
                && merged.ValueKind != JsonValueKind.Null
            || !string.Equals(
                head.GetProperty("repo").GetProperty("full_name").GetString(),
                repository.Slug,
                StringComparison.OrdinalIgnoreCase
            )
            || string.IsNullOrWhiteSpace(_reviewBotLogin)
            || !string.Equals(
                pr.GetProperty("user").GetProperty("login").GetString(),
                _reviewBotLogin,
                StringComparison.OrdinalIgnoreCase
            )
            || head.GetProperty("ref").GetString() != request.HeadBranch
            || !pr.GetProperty("labels")
                .EnumerateArray()
                .Any(l => l.GetProperty("name").GetString() == "ai-generated")
        )
            throw new InvalidOperationException("Review PR ownership/state/branch changed.");
        return head.GetProperty("sha").GetString();
    }

    private async Task<string> ReviewGit(string path, CancellationToken ct, params string[] args)
    {
        var result = await GitRunner.RunAsync(
            _workspace.GitExecutable,
            path,
            args,
            ct,
            _workspace.GitTimeoutSeconds,
            maxOutputChars: 2_000_000
        );
        if (!result.Ok || result.OutputTruncated)
            throw new InvalidOperationException("Review Git operation failed; details omitted.");
        return result.StdOut;
    }
}
