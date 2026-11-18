using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.MultiRepo;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Infrastructure.MultiRepo;

public sealed class MultiRepoWorkspace(
    IWorkspaceProvisioner provisioner,
    IOptions<WorkspaceOptions> options,
    IOptions<DispatchOptions> dispatch,
    IWorkspaceChangeGuard guard,
    ISecretScanner scanner,
    IOutputRedactor redactor,
    IProjectPolicyProvider policies,
    CrossRepoContext context
)
{
    public static readonly string[] DefaultCommands =
    [
        "dotnet build --nologo",
        "dotnet test --nologo",
    ];

    public Task<AppWorkspace> OpenAsync(
        WorkRequest parent,
        WorkRequestRepo repo,
        string @base,
        CancellationToken ct,
        bool publish = false
    ) =>
        provisioner.ProvisionAsync(
            new(
                Guid.NewGuid(),
                repo.RepoUrl,
                @base,
                publish
                    ? $"ai/{parent.Id:N}/{repo.Alias}"
                    : $"ai/{parent.Id:N}/{repo.Alias}-{Guid.NewGuid():N}",
                TenantNamespaces.WorkspaceSegment(parent.TenantId, parent.ProjectId),
                parent.Id
            ),
            ct
        );

    public Task CleanupAsync(AppWorkspace workspace) =>
        provisioner.CleanupAsync(workspace, CancellationToken.None);

    public async Task<IReadOnlyList<string>> CommandsAsync(
        AppWorkspace workspace,
        RepoBinding binding,
        CancellationToken ct
    )
    {
        IReadOnlyList<string> commands = binding.ValidationCommands;
        if (commands.Count == 0)
        {
            var file = await BlobAsync(workspace, ".ai/verify.json", ct, true);
            commands = file is null
                ? DefaultCommands
                : JsonSerializer
                    .Deserialize<VerificationDeclaration>(
                        file,
                        new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true,
                            UnmappedMemberHandling = System
                                .Text
                                .Json
                                .Serialization
                                .JsonUnmappedMemberHandling
                                .Disallow,
                            MaxDepth = 8,
                        }
                    )
                    ?.Commands
                    ?? throw new MultiRepoException("Invalid pinned .ai/verify.json declaration.");
        }
        RepoVerificationContext.ValidateCommands(commands);
        return commands;
    }

    private sealed record VerificationDeclaration(IReadOnlyList<string> Commands);

    public async Task<string> ReadOnlyContextAsync(
        AppWorkspace workspace,
        string alias,
        CancellationToken ct
    )
    {
        var files = (
            await GitAsync(
                workspace.Path,
                ct,
                "ls-tree",
                "-r",
                "--name-only",
                workspace.BaseCommit,
                "--"
            )
        )
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Take(2000)
            .Where(p => new[] { ".cs", ".ts", ".py", ".go", ".rs" }.Contains(Path.GetExtension(p)))
            .Take(10);
        var pseudo = new System.Text.StringBuilder();
        foreach (var file in files)
        {
            var blob = await BlobAsync(workspace, file, ct);
            if (blob is null)
                continue;
            pseudo.AppendLine("diff --git a/" + file + " b/" + file);
            foreach (var line in blob.Split('\n').Take(1000))
                pseudo.Append('+').AppendLine(line);
            if (pseudo.Length > 64000)
                break;
        }
        return context.FromPatch(alias, pseudo.ToString());
    }

    public async Task<DiffApprovalPayload> ExtractAsync(
        WorkRequest parent,
        WorkRequestRepo repo,
        PackageOutcome outcome,
        CancellationToken ct
    )
    {
        if (
            !outcome.IsAccepted
            || outcome.Branch is null
            || outcome.ReviewRounds < 1
            || repo.BaseCommit is null
        )
            throw new MultiRepoException("Repository lacks an independently accepted artifact.");
        var workspace = await OpenAsync(parent, repo, outcome.Branch, ct);
        try
        {
            await GitAsync(
                workspace.Path,
                ct,
                "merge-base",
                "--is-ancestor",
                repo.BaseCommit,
                "HEAD"
            );
            var measured = await MeasureAsync(parent, repo.BaseCommit, workspace, ct);
            return new(repo.BaseCommit, measured.Patch, "Verified repository " + repo.Alias)
            {
                IndependentReviewPassed = true,
                FilesScope = ["**"],
            };
        }
        finally
        {
            await CleanupAsync(workspace);
        }
    }

    public async Task<AppWorkspace> PrepareAsync(
        WorkRequest parent,
        WorkRequestRepo repo,
        CancellationToken ct,
        bool publish = true
    )
    {
        var diff =
            JsonSerializer.Deserialize<DiffApprovalPayload>(repo.Snapshot ?? "null")
            ?? throw new MultiRepoException("Missing retained repository snapshot.");
        if (diff.BaseCommit != repo.BaseCommit || !diff.IndependentReviewPassed)
            throw new MultiRepoException("Repository evidence mismatch.");
        var workspace = await OpenAsync(parent, repo, diff.BaseCommit, ct, publish);
        var directory = Path.Combine(
            Path.GetTempPath(),
            "hrm-multi-repo-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            Directory.CreateDirectory(directory);
            var patch = Path.Combine(directory, "reviewed.patch");
            await File.WriteAllTextAsync(patch, diff.Patch, ct);
            await GitAsync(
                workspace.Path,
                ct,
                "apply",
                "--index",
                "--whitespace=nowarn",
                "--",
                patch
            );
            var actual = await MeasureAsync(parent, diff.BaseCommit, workspace, ct);
            if (actual.Patch != diff.Patch)
                throw new MultiRepoException("Repository patch changed after review.");
            var hooks = Path.Combine(directory, "no-hooks");
            Directory.CreateDirectory(hooks);
            var commit = await GitRunner.RunAsync(
                options.Value.GitExecutable,
                workspace.Path,
                CommitArgs(parent, repo, hooks),
                ct,
                options.Value.GitTimeoutSeconds,
                CommitDates(parent),
                8192
            );
            if (!commit.Ok)
                throw new MultiRepoException("Repository host commit failed.");
            return workspace;
        }
        catch
        {
            await CleanupAsync(workspace);
            throw;
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    private string[] CommitArgs(WorkRequest parent, WorkRequestRepo repo, string hooks) =>
        new[]
        {
            "-c",
            "core.hooksPath=" + hooks,
            "-c",
            "commit.gpgsign=false",
            "-c",
            "user.name=" + dispatch.Value.GitUserName,
            "-c",
            "user.email=" + dispatch.Value.GitUserEmail,
            "commit",
            "-m",
            $"chore(multi-repo): {parent.Id:N}/{repo.Alias}",
        };

    private static Dictionary<string, string> CommitDates(WorkRequest parent)
    {
        var date = parent.CreatedUtc.ToString("O", CultureInfo.InvariantCulture);
        return new Dictionary<string, string>
        {
            ["GIT_AUTHOR_DATE"] = date,
            ["GIT_COMMITTER_DATE"] = date,
        };
    }

    public async Task<string> HeadAsync(AppWorkspace workspace, CancellationToken ct) =>
        (await GitAsync(workspace.Path, ct, "rev-parse", "HEAD")).Trim();

    public async Task<WorkspacePolicyReport> MeasureAsync(
        WorkRequest parent,
        string head,
        AppWorkspace workspace,
        CancellationToken ct
    )
    {
        var settings = await policies.GetEffectiveAsync(parent.ProjectId, ct);
        var actual = await guard.EvaluateAsync(
            workspace.Path,
            head,
            ["**"],
            settings.Guardrails,
            ct
        );
        if (
            actual.Verdict.Decision != PolicyDecision.Allowed
            || string.IsNullOrWhiteSpace(actual.Patch)
            || actual.Patch.Length > 1_000_000
            || scanner.ScanDiff(actual.Patch).Count > 0
            || redactor.Redact(actual.Patch) != actual.Patch
        )
            throw new MultiRepoException(
                "Repository artifact violates scope, size, approval or secret policy."
            );
        return actual;
    }

    private async Task<string?> BlobAsync(
        AppWorkspace workspace,
        string path,
        CancellationToken ct,
        bool strict = false
    )
    {
        if (path.Contains('\0') || path.Contains('\n'))
            return null;
        var tree = await GitAsync(workspace.Path, ct, "ls-tree", workspace.BaseCommit, "--", path);
        if (tree.Length == 0)
            return null;
        if (!tree.StartsWith("100644 blob ", StringComparison.Ordinal))
        {
            if (strict)
                throw new MultiRepoException(
                    "Pinned validation declaration must be a regular file."
                );
            return null;
        }
        var blob = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            workspace.Path,
            new[] { "show", workspace.BaseCommit + ":" + path },
            ct,
            options.Value.GitTimeoutSeconds,
            maxOutputChars: 64000
        );
        if (strict && (!blob.Ok || blob.OutputTruncated))
            throw new MultiRepoException(
                "Pinned validation declaration is unavailable or exceeds limits."
            );
        return blob.Ok && !blob.OutputTruncated ? blob.StdOut : null;
    }

    public async Task<string> GitAsync(string path, CancellationToken ct, params string[] args)
    {
        var result = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            path,
            args,
            ct,
            options.Value.GitTimeoutSeconds,
            maxOutputChars: 2_000_000
        );
        if (!result.Ok || result.OutputTruncated)
            throw new MultiRepoException("Repository Git operation failed or exceeded limits.");
        return result.StdOut;
    }
}
