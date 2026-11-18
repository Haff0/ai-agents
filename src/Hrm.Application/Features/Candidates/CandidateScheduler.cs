using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Candidates;

/// <summary>Process-wide admission across concurrent package groups; provider gates still apply inside each run.</summary>
public sealed class CandidateCapacity(IOptions<CandidatePolicy> options) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(options.Value.MaxParallel);

    public Task EnterAsync(CancellationToken ct) => _slots.WaitAsync(ct);

    public void Exit() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}

public sealed class CandidateScheduler(
    CandidateCapacity capacity,
    ICandidateScorer scorer,
    ICandidateHistory history,
    IOptions<CandidatePolicy> options
)
{
    /// <summary>Trạng thái của một lượt chạy cả nhóm: token huỷ chung, kết quả đã gom, bộ chạy, ví ngân sách và các task con.</summary>
    private sealed class Round(
        CancellationTokenSource cancel,
        ICandidateRunner runner,
        ICandidateBudgetLease budget,
        CancellationToken ct
    )
    {
        public CancellationTokenSource Cancel { get; } = cancel;
        public ICandidateRunner Runner { get; } = runner;
        public ICandidateBudgetLease Budget { get; } = budget;
        public CancellationToken Ct { get; } = ct;
        public System.Collections.Concurrent.ConcurrentBag<CandidateResult> Results { get; } =
            new();
        public Task[] Tasks { get; set; } = [];
    }

    public async Task<CandidateSelection> RunAsync(
        IReadOnlyList<CandidateExecution> candidates,
        ICandidateRunner runner,
        ICandidateBudgetLease budget,
        CancellationToken ct
    )
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var round = new Round(cancel, runner, budget, ct);
        round.Tasks = candidates.Select(c => RunCandidateAsync(round, c)).ToArray();
        CandidateSelection? selection = null;
        try
        {
            await Task.WhenAll(round.Tasks);
            ct.ThrowIfCancellationRequested();
            selection = scorer.Select(round.Results.ToArray());
            return selection;
        }
        finally
        {
            await SettleAsync(round, candidates, selection);
        }
    }

    /// <summary>All children have observed cancellation and completed their workspace finally before disposal/refund.</summary>
    private async Task SettleAsync(
        Round round,
        IReadOnlyList<CandidateExecution> candidates,
        CandidateSelection? selection
    )
    {
        await round.Cancel.CancelAsync();
        await Task.WhenAll(round.Tasks);
        selection ??= scorer.Select(round.Results.ToArray()) with { Winner = null };
        foreach (var result in selection.Candidates)
            await history.CompleteAsync(
                candidates[0].Request.WorkRequestId,
                round.Ct.IsCancellationRequested
                    ? result with
                    {
                        Verdict = "Cancelled",
                        Reason = "Group cancelled.",
                    }
                    : result,
                CancellationToken.None
            );
    }

    private async Task RunCandidateAsync(Round round, CandidateExecution candidate)
    {
        var outcome = await ExecuteCandidateAsync(round, candidate);
        try
        {
            await RecordResultAsync(round, candidate, outcome);
        }
        catch
        {
            // A broken ledger/history must promptly stop siblings, even if they are still in a provider call.
            await round.Cancel.CancelAsync();
            throw;
        }
    }

    /// <summary>Chạy một candidate trong slot chung; huỷ và lỗi được đổi thành kết quả thay vì ném ra.</summary>
    private async Task<PackageOutcome> ExecuteCandidateAsync(
        Round round,
        CandidateExecution candidate
    )
    {
        var entered = false;
        try
        {
            await capacity.EnterAsync(round.Cancel.Token);
            entered = true;
            using var accounting = round.Budget.Enter(candidate.Id);
            return await round.Runner.RunAsync(candidate, round.Cancel.Token);
        }
        catch (OperationCanceledException) when (round.Cancel.IsCancellationRequested)
        {
            return new(
                candidate.Request.Package.Id,
                PackageOutcomeStatus.Cancelled,
                round.Ct.IsCancellationRequested
                    ? "Group cancelled."
                    : "Another candidate reached the acceptance threshold.",
                null,
                null,
                0,
                null
            );
        }
        catch (Exception)
        {
            // Provider/DB exception text may contain credentials. Per-invocation diagnostics retain safe detail.
            return new(
                candidate.Request.Package.Id,
                PackageOutcomeStatus.Failed,
                "Candidate execution failed; inspect the run diagnostics.",
                null,
                null,
                0,
                null
            );
        }
        finally
        {
            if (entered)
                capacity.Exit();
        }
    }

    /// <summary>Tính chi phí/điểm, ghi vào bộ gom và lịch sử; dừng sớm các candidate còn lại nếu đã có bản đạt ngưỡng.</summary>
    private async Task RecordResultAsync(
        Round round,
        CandidateExecution candidate,
        PackageOutcome outcome
    )
    {
        var cost = await history.CostAsync(
            candidate.Request.WorkRequestId,
            candidate.Id,
            CancellationToken.None
        );
        var score = outcome.CandidateScore is { } measured
            ? measured with
            {
                CostUsd = cost,
            }
            : null;
        var result = new CandidateResult(
            candidate.Id,
            candidate.Index,
            outcome with
            {
                CandidateScore = score,
            },
            score,
            score?.Eligible == true && outcome.IsAccepted ? "Qualified" : outcome.Status.ToString(),
            outcome.Reason ?? "Independent validation and review completed.",
            cost
        );
        round.Results.Add(result);
        await history.CompleteAsync(
            candidate.Request.WorkRequestId,
            result,
            CancellationToken.None
        );
        if (options.Value.StopEarly && outcome.IsAccepted && score?.Eligible == true)
            await round.Cancel.CancelAsync();
    }
}
