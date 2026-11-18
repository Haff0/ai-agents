using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Guardrails;
using Hrm.Infrastructure.Security;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Dispatch;

/// <summary>
/// Thao tác git của hệ thống trên worktree của một lượt chạy package (không chạy trong sandbox, không chạy hook của repo).
/// <c>.ai-run/</c> đã nằm trong <c>info/exclude</c> của repo cache nên không bao giờ tính là thay đổi.
/// </summary>
public sealed class GitWorkspaceGit : IWorkspaceGit
{
    private readonly WorkspaceOptions _workspace;
    private readonly DispatchOptions _dispatch;
    private readonly IWorkspaceSecretGuard _secretGuard;
    private readonly IWorkspaceChangeGuard _changeGuard;

    public GitWorkspaceGit(
        IOptions<WorkspaceOptions> workspace,
        IOptions<DispatchOptions> dispatch,
        IWorkspaceSecretGuard? secretGuard = null,
        IWorkspaceChangeGuard? changeGuard = null
    )
    {
        _workspace = workspace.Value;
        _dispatch = dispatch.Value;
        var security = Options.Create(new SecretScanOptions());
        _secretGuard =
            secretGuard
            ?? new WorkspaceSecretGuard(new RegexSecretScanner(security), workspace, security);
        _changeGuard =
            changeGuard
            ?? new WorkspaceChangeGuard(
                new ChangePolicyEvaluator(),
                Options.Create(new ChangePolicy()),
                workspace
            );
    }

    public async Task<WorkspaceSnapshot> SnapshotAsync(string workspacePath, CancellationToken ct)
    {
        var head = await GitAsync(workspacePath, ct, "rev-parse", "HEAD").ConfigureAwait(false);
        var branch = await TryAsync(workspacePath, ct, "rev-parse", "--abbrev-ref", "HEAD")
            .ConfigureAwait(false);
        var status = await GitAsync(
                workspacePath,
                ct,
                "status",
                "--porcelain=v1",
                "-z",
                "--untracked-files=all"
            )
            .ConfigureAwait(false);

        // Chỉ tên file + trạng thái không đủ để thấy một file bị sửa lần hai: băm cả diff đang chờ.
        var diff = await GitAsync(workspacePath, ct, "diff", "HEAD", "--no-ext-diff", "--binary")
            .ConfigureAwait(false);
        var digest = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(status.StdOut + "\0" + diff.StdOut))
        );
        return new WorkspaceSnapshot($"{branch.StdOut.Trim()}@{head.StdOut.Trim()}", digest);
    }

    public async Task RestoreAsync(
        string workspacePath,
        WorkspaceSnapshot snapshot,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var at = snapshot.Head.LastIndexOf('@');
        var commit = at >= 0 ? snapshot.Head[(at + 1)..] : snapshot.Head;
        var branch = at > 0 ? snapshot.Head[..at] : string.Empty;

        // Giữ nguyên nhánh đang checkout (reviewer có thể đã checkout nhánh khác).
        if (branch.Length > 0 && branch != "HEAD")
            await TryAsync(workspacePath, ct, "checkout", "--force", branch).ConfigureAwait(false);

        await GitAsync(workspacePath, ct, "reset", "--hard", commit).ConfigureAwait(false);
        await GitAsync(workspacePath, ct, "clean", "-fdq").ConfigureAwait(false);
    }

    public async Task<bool> CommitPendingAsync(
        string workspacePath,
        string message,
        CancellationToken ct
    )
    {
        var head = await GitAsync(workspacePath, ct, "rev-parse", "HEAD");
        await EnsurePendingChangesAllowedAsync(workspacePath, head.StdOut.Trim(), ct);
        await GitAsync(workspacePath, ct, "add", "-A").ConfigureAwait(false);
        var staged = await TryAsync(workspacePath, ct, "diff", "--cached", "--quiet")
            .ConfigureAwait(false);
        if (staged.Ok)
            return false; // exit 0 = không có gì để commit

        await GitAsync(
                workspacePath,
                ct,
                "-c",
                $"user.name={_dispatch.GitUserName}",
                "-c",
                $"user.email={_dispatch.GitUserEmail}",
                "-c",
                "commit.gpgsign=false",
                "commit",
                "--no-verify",
                "-m",
                message
            )
            .ConfigureAwait(false);
        return true;
    }

    private async Task EnsurePendingChangesAllowedAsync(
        string workspacePath,
        string head,
        CancellationToken ct
    )
    {
        var policy = await _changeGuard.EvaluateAsync(
            workspacePath,
            head,
            new[] { "**" },
            null,
            ct
        );
        if (policy.Verdict.Decision != PolicyDecision.Allowed)
            throw new ChangePolicyException(policy.Verdict);
        var findings = await _secretGuard.ScanAsync(workspacePath, head, ct);
        if (findings.Count > 0)
            throw new SecretDetectedException(findings);
    }

    private Task<GitResult> TryAsync(string cwd, CancellationToken ct, params string[] args) =>
        GitRunner.RunAsync(_workspace.GitExecutable, cwd, args, ct, _workspace.GitTimeoutSeconds);

    private async Task<GitResult> GitAsync(string cwd, CancellationToken ct, params string[] args)
    {
        var result = await TryAsync(cwd, ct, args).ConfigureAwait(false);
        if (!result.Ok)
        {
            var verb = args.First(a => !a.StartsWith('-') && !a.Contains('='));
            throw new WorkspaceException(
                $"git {verb} failed (exit {result.ExitCode}): {result.StdErr.Trim()}"
            );
        }

        return result;
    }
}
