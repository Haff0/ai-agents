using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Candidates;

public sealed class CandidatePolicy
{
    public const string SectionName = "Candidates";
    public bool Enabled { get; set; }
    public int MaxCandidates { get; set; } = 3;
    public int MaxParallel { get; set; } = 3;
    public bool AutoOnComplexity { get; set; }
    public bool AfterRepairFailure { get; set; }
    public bool StopEarly { get; set; } = true;
    public int ValidationTimeoutMinutes { get; set; } = 30;
    public int GroupTimeoutMinutes { get; set; } = 120;
    public List<CandidateTarget> Targets { get; set; } = new();
    public List<string> LintCommands { get; set; } = new();
    public IReadOnlyList<string> EffectiveLintCommands =>
        LintCommands.Count > 0
            ? LintCommands
            : new[] { "dotnet format --verify-no-changes --no-restore" };

    public void Validate()
    {
        if (
            MaxCandidates is < 1 or > 3
            || MaxParallel is < 1 or > 16
            || ValidationTimeoutMinutes is < 1 or > 120
            || GroupTimeoutMinutes is < 1 or > 240
            || Targets.Count > 3
            || Targets.Any(t =>
                string.IsNullOrWhiteSpace(t.Cli)
                || string.IsNullOrWhiteSpace(t.Model)
                || !Enum.IsDefined(t.Tier)
            )
            || LintCommands.Count > 4
        )
            throw new ArgumentException("Invalid bounded candidate policy.");
    }

    public int Count(WorkPackage package, RoutingDecision decision)
    {
        if (package.Candidates is < 1 or > 3)
            throw new ArgumentException("candidates must be between 1 and 3.");
        if (!Enabled)
        {
            if (package.Candidates > 1)
                throw new InvalidOperationException("Best-of-N is disabled by host policy.");
            return 1;
        }
        return Math.Min(
            MaxCandidates,
            package.Candidates > 1 ? package.Candidates
                : AutoOnComplexity && decision.Triage?.Complexity >= 4 ? MaxCandidates
                : 1
        );
    }
}

public sealed record CandidateTarget(string Cli, string Model, ModelTier Tier);

/// <summary>Host measurements, never values supplied in result.json.</summary>
public sealed record CandidateScore(
    bool BuildAndTestsPassed,
    bool ReviewAccepted,
    bool GuardrailViolation,
    int BaselineTests,
    int TotalTests,
    int BaselineExecuted,
    int ExecutedTests,
    int LintErrors,
    int DiffLines,
    decimal? CostUsd
)
{
    public bool Eligible =>
        BuildAndTestsPassed
        && ReviewAccepted
        && !GuardrailViolation
        && BaselineTests > 0
        && BaselineExecuted > 0
        && TotalTests >= BaselineTests
        && ExecutedTests >= BaselineExecuted
        && LintErrors >= 0
        && DiffLines >= 0;
    public int SkippedTests => Math.Max(0, TotalTests - ExecutedTests);
}

public sealed record CandidateResult(
    Guid Id,
    int Index,
    PackageOutcome Outcome,
    CandidateScore? Score,
    string Verdict,
    string Reason,
    decimal? CostUsd = null
);

public sealed record CandidateSelection(
    CandidateResult? Winner,
    IReadOnlyList<CandidateResult> Candidates,
    string Reason
);

public interface ICandidateScorer
{
    CandidateSelection Select(IReadOnlyList<CandidateResult> candidates);
}

public sealed record CandidateExecution(
    PackageExecutionRequest Request,
    RoutingDecision Decision,
    Guid GroupId,
    Guid Id,
    int Index
);

public interface ICandidateRunner
{
    Task<PackageOutcome> RunAsync(CandidateExecution candidate, CancellationToken ct);
}

public interface ICandidateHistory
{
    Task<bool> CancellationRequestedAsync(Guid workRequestId, CancellationToken ct);
    Task StartAsync(
        PackageExecutionRequest request,
        Guid groupId,
        IReadOnlyList<CandidateExecution> candidates,
        CancellationToken ct
    );
    Task<decimal?> CostAsync(Guid workRequestId, Guid candidateId, CancellationToken ct);
    Task CompleteAsync(Guid workRequestId, CandidateResult result, CancellationToken ct);
}

public interface ICandidateWorkspaceCleaner
{
    Task DeleteBranchesAsync(
        string repoPath,
        string branchPrefix,
        CancellationToken ct,
        string? keepBranch = null
    );
}

public interface ICandidateGroupBudget
{
    Task<ICandidateBudgetLease> ReserveAsync(
        PackageExecutionRequest request,
        IReadOnlyList<CandidateExecution> candidates,
        CancellationToken ct
    );
}

public interface ICandidateBudgetLease : IAsyncDisposable
{
    IDisposable Enter(Guid candidateId);
}
