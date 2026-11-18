using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Review gate của một package: chạy reviewer (thử lại khi không khả dụng hoặc reviewer sửa working tree)
/// và đổi quyết định thành <see cref="PackageAttempt"/>.
/// </summary>
internal sealed class PackageReviewGate(
    IPackageReviewer reviewer,
    IWorkspaceGit git,
    DispatchOptions options,
    ILogger logger
)
{
    private const int MaxFeedbackChars = 4000;

    public async Task<PackageAttempt> ReviewAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        ReviewTarget target,
        CancellationToken ct
    )
    {
        var reviewed = new ReviewedAttempt(target.Result, target.Branch, target.Workspace.RepoPath);
        var outcome = await ObtainDecisionAsync(request, state, target, ct).ConfigureAwait(false);
        if (outcome.Early is { } early)
            return reviewed.Blocked(early.Reason, early.FailureKind);
        if (outcome.Decision is not { } review)
            return reviewed.Blocked(
                PackageText.Safe(
                    $"Review gate không đưa ra quyết định hợp lệ: {outcome.Error ?? "không rõ lý do"}"
                ),
                RunFailureKind.Other
            );
        return ToAttempt(review, target);
    }

    private async Task<RoundOutcome> ObtainDecisionAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        ReviewTarget target,
        CancellationToken ct
    )
    {
        string? lastError = null;
        for (var i = 1; i <= options.EffectiveReviewerAttempts; i++)
        {
            if (request.Budget is { } budget && !budget.TryConsume())
                return RoundOutcome.Stop(
                    $"Hết ngân sách {budget.Limit} lượt chạy của plan trước khi review xong; cần người quyết định.",
                    RunFailureKind.Other
                );

            state.ReviewRounds++;
            var round = await RunRoundAsync(request, state, target, ct).ConfigureAwait(false);
            if (round.Early is not null)
                return round;
            lastError = round.Error ?? lastError;
            if (round.Decision is not null)
                return RoundOutcome.Decided(round.Decision, lastError);
        }
        return RoundOutcome.Decided(null, lastError);
    }

    private static PackageAttempt ToAttempt(ReviewDecision review, ReviewTarget target) =>
        review.Decision == ReviewDecisionKind.Accept
            ? new PackageAttempt(
                PackageAttemptKind.Accepted,
                Result: target.Result,
                Branch: target.Branch,
                RepoPath: target.Workspace.RepoPath,
                Findings: review.Findings
            )
            : new PackageAttempt(
                PackageAttemptKind.Rejected,
                $"Reviewer từ chối ({review.Findings.Count} finding)",
                RunFailureKind.Other,
                target.Result,
                target.Branch,
                target.Workspace.RepoPath,
                review.Findings
            );

    public static string? FormatFindings(IReadOnlyList<ReviewFinding>? findings)
    {
        if (findings is null || findings.Count == 0)
            return "Reviewer rejected the change without listing findings; re-check every acceptance criterion against the diff.";
        var sb = new StringBuilder();
        foreach (var f in findings)
            sb.AppendLine($"- [{f.Severity}] {f.File}:{f.Line} - {f.Issue}");
        return SecretRedactor.Truncate(SecretRedactor.Redact(sb.ToString()), MaxFeedbackChars);
    }

    private async Task<RoundOutcome> RunRoundAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        ReviewTarget target,
        CancellationToken ct
    )
    {
        var path = target.Workspace.Path;
        var before = await git.SnapshotAsync(path, ct).ConfigureAwait(false);
        ReviewDecision? candidate = null;
        string? error = null;
        try
        {
            candidate = await reviewer
                .ReviewAsync(ReviewRequest(request, state, target), ct)
                .ConfigureAwait(false);
        }
        catch (BudgetExceededException ex)
        {
            return RoundOutcome.Stop(PackageText.Safe(ex.Message), RunFailureKind.BudgetExceeded);
        }
        catch (ProviderExecutionException ex)
        {
            return RoundOutcome.Stop(ex.Message, RunFailureKind.ProviderFailure);
        }
        catch (ReviewUnavailableException ex)
        {
            error = ex.Message;
        }

        // Reviewer chỉ được đọc: mọi thay đổi vào worktree sẽ đi vào nhánh mà chưa ai review.
        var after = await git.SnapshotAsync(path, ct).ConfigureAwait(false);
        if (after == before)
            return RoundOutcome.Decided(candidate, error);

        await git.RestoreAsync(path, before, ct).ConfigureAwait(false);
        error = "Reviewer đã sửa working tree/commit (không được phép); đã hoàn tác.";
        logger.LogWarning("Package {Package}: {Error}", request.Package.Id, error);
        return RoundOutcome.Decided(null, error);
    }

    private static PackageReviewRequest ReviewRequest(
        PackageExecutionRequest request,
        PackageRunState state,
        ReviewTarget target
    ) =>
        new(
            request.Package,
            target.Workspace,
            target.Result,
            state.Decision,
            target.BaseCommit,
            state.ReviewRounds,
            request.WorkRequestId,
            request.ProjectId,
            request.AllowNetwork,
            RetryBudget: request.Budget
        );

    private sealed record RoundOutcome(
        ReviewDecision? Decision,
        string? Error,
        (string Reason, RunFailureKind FailureKind)? Early
    )
    {
        public static RoundOutcome Decided(ReviewDecision? decision, string? error) =>
            new(decision, error, null);

        public static RoundOutcome Stop(string reason, RunFailureKind kind) =>
            new(null, null, (reason, kind));
    }

    private readonly record struct ReviewedAttempt(
        RunResult Result,
        string Branch,
        string? RepoPath
    )
    {
        public PackageAttempt Blocked(string reason, RunFailureKind kind) =>
            new(PackageAttemptKind.Blocked, reason, kind, Result, Branch, RepoPath);
    }
}

/// <summary>Kết quả cần review: workspace, kết quả AI đã validate, commit gốc và nhánh.</summary>
internal sealed record ReviewTarget(
    AppWorkspace Workspace,
    RunResult Result,
    string BaseCommit,
    string Branch
);
