using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Dispatch;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Candidates;

public sealed class CandidateCoordinator(
    ICandidateGroupBudget budget,
    ICandidateHistory history,
    CandidateScheduler scheduler,
    IWorkspaceProvisioner provisioner,
    ICandidateWorkspaceCleaner cleaner,
    IOptions<CandidatePolicy> options,
    IOptions<RoutingOptions> routing,
    ICliAvailability? availability = null
)
{
    public int Count(WorkPackage package, RoutingDecision decision) =>
        options.Value.Count(package, decision);

    /// <summary>Nhóm candidate đang chạy: request gốc, id nhóm, các candidate và bộ chạy từng candidate.</summary>
    private sealed record GroupRun(
        PackageExecutionRequest Request,
        Guid Group,
        List<CandidateExecution> Candidates,
        ICandidateRunner Runner
    );

    public async Task<PackageOutcome> ExecuteAsync(
        PackageExecutionRequest request,
        RoutingDecision decision,
        int count,
        ICandidateRunner runner,
        CancellationToken ct
    )
    {
        if (
            count is < 2 or > 3
            || count > options.Value.MaxCandidates
            || !PackageRoles.RequiresReview(request.Package.Role)
        )
            throw new InvalidOperationException(
                "Best-of-N requires 2..3 writable, independently reviewed candidates."
            );
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(options.Value.GroupTimeoutMinutes));
        ct = deadline.Token;
        var group = Guid.NewGuid();
        // Resolve a moving base branch once. Every member sees the same immutable commit.
        var baseline = await provisioner.ProvisionAsync(
            new(
                Guid.NewGuid(),
                request.RepoUrl,
                request.BaseBranch,
                $"{request.Package.Branch}-baseline-{group:N}",
                request.WorkspaceNamespace,
                request.WorkRequestId
            ),
            ct
        );
        var candidates = new List<CandidateExecution>();
        CandidateSelection? selected = null;
        try
        {
            for (var index = 1; index <= count; index++)
                candidates.Add(
                    NewCandidate(request, decision, (group, baseline.BaseCommit), index)
                );
            selected = await RunGroupAsync(
                new GroupRun(request, group, candidates, runner),
                deadline,
                ct
            );
            return Summarize(request, decision, selected);
        }
        finally
        {
            await CleanupAsync(baseline, candidates, selected);
        }
    }

    /// <summary>Candidate thứ <paramref name="index"/>: nhánh riêng trên commit gốc đã chốt, mục tiêu CLI/model xoay vòng theo cấu hình.</summary>
    private CandidateExecution NewCandidate(
        PackageExecutionRequest request,
        RoutingDecision decision,
        (Guid Id, string BaseCommit) group,
        int index
    ) =>
        new(
            request with
            {
                BaseBranch = group.BaseCommit,
                Package = request.Package with
                {
                    Branch = $"{request.Package.Branch}-c{index}-{group.Id:N}",
                    Candidates = 1,
                },
            },
            TargetFor(request, decision, index),
            group.Id,
            Guid.NewGuid(),
            index
        );

    /// <summary>Quyết định routing của candidate: mặc định giữ nguyên, hoặc lấy từ danh sách target phải khớp cấu hình routing và chính sách project.</summary>
    private RoutingDecision TargetFor(
        PackageExecutionRequest request,
        RoutingDecision decision,
        int index
    )
    {
        if (options.Value.Targets.Count == 0)
            return decision;
        var target = options.Value.Targets[(index - 1) % options.Value.Targets.Count];
        if (
            target.Tier < decision.Tier
            || request.Policy?.MaxTier is { } cap && target.Tier > cap
            || !routing.Value.Tiers.TryGetValue(target.Tier, out var registered)
            || registered.Cli != target.Cli
            || registered.Model != target.Model
            || request.Policy?.AllowedClis is { } clis
                && !clis.Contains(target.Cli, StringComparer.OrdinalIgnoreCase)
            || request.Policy?.AllowedModels is { } models
                && !models.Contains(target.Model, StringComparer.OrdinalIgnoreCase)
            || availability is not null && !availability.IsAvailable(target.Cli)
        )
            throw new RoutingPolicyException(
                "Candidate target is unavailable or violates registered routing/project tier/model policy."
            );
        return decision with
        {
            Cli = target.Cli,
            Model = target.Model,
            Tier = target.Tier,
            TimeoutMinutes = registered.TimeoutMinutes,
        };
    }

    /// <summary>Đặt trước ngân sách, ghi lịch sử rồi chạy lịch; song song theo dõi yêu cầu huỷ để kết thúc nhóm sớm.</summary>
    private async Task<CandidateSelection> RunGroupAsync(
        GroupRun run,
        CancellationTokenSource deadline,
        CancellationToken ct
    )
    {
        await using var prepaid = await budget.ReserveAsync(run.Request, run.Candidates, ct);
        await history.StartAsync(run.Request, run.Group, run.Candidates, ct);
        using var stopPolling = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watcher = WatchCancellationAsync(
            run.Request.WorkRequestId,
            deadline,
            stopPolling.Token
        );
        try
        {
            return await scheduler.RunAsync(run.Candidates, run.Runner, prepaid, ct);
        }
        finally
        {
            await stopPolling.CancelAsync();
            try
            {
                await watcher;
            }
            catch (OperationCanceledException) when (stopPolling.IsCancellationRequested)
            { /* Joined watcher. */
            }
        }
    }

    /// <summary>Hỏi mỗi giây xem request có bị huỷ không; có thì huỷ cả nhóm qua <paramref name="deadline"/>.</summary>
    private async Task WatchCancellationAsync(
        Guid workRequestId,
        CancellationTokenSource deadline,
        CancellationToken stop
    )
    {
        try
        {
            while (true)
            {
                if (await history.CancellationRequestedAsync(workRequestId, stop))
                {
                    await deadline.CancelAsync();
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { /* Normal join. */
        }
        catch
        {
            await deadline.CancelAsync();
            throw;
        }
    }

    private static PackageOutcome Summarize(
        PackageExecutionRequest request,
        RoutingDecision decision,
        CandidateSelection selected
    )
    {
        var outcome =
            selected.Winner?.Outcome
            ?? new PackageOutcome(
                request.Package.Id,
                PackageOutcomeStatus.Failed,
                selected.Reason,
                null,
                decision.Tier.ToString(),
                0,
                null
            );
        return outcome with
        {
            Candidates = selected.Candidates,
            Runs = selected.Candidates.Sum(c => c.Outcome.Runs),
            ReviewRounds = selected.Candidates.Sum(c => c.Outcome.ReviewRounds),
            Escalations = selected.Candidates.Sum(c => c.Outcome.Escalations),
            Rejections = selected.Candidates.Sum(c => c.Outcome.Rejections),
        };
    }

    /// <summary>Scheduler đã join mọi candidate trước khi trả/ném, kể cả candidate bị huỷ hoặc lỗi; ở đây chỉ dọn workspace và nhánh (giữ nhánh thắng).</summary>
    private async Task CleanupAsync(
        Workspace baseline,
        List<CandidateExecution> candidates,
        CandidateSelection? selected
    )
    {
        await provisioner.CleanupAsync(baseline, CancellationToken.None);
        await cleaner.DeleteBranchesAsync(
            baseline.RepoPath,
            baseline.BranchName,
            CancellationToken.None
        );
        foreach (var candidate in candidates)
            await cleaner.DeleteBranchesAsync(
                baseline.RepoPath,
                candidate.Request.Package.Branch,
                CancellationToken.None,
                candidate.Id == selected?.Winner?.Id ? selected.Winner.Outcome.Branch : null
            );
    }
}
