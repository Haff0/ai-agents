using Hrm.Application.Abstractions.Candidates;

namespace Hrm.Application.Features.Candidates;

public sealed class CandidateScorer : ICandidateScorer
{
    public CandidateSelection Select(IReadOnlyList<CandidateResult> candidates)
    {
        var winner = candidates
            .Where(c => c.Outcome.IsAccepted && c.Score?.Eligible == true)
            .OrderBy(c => c.Score!.SkippedTests)
            .ThenBy(c => c.Score!.LintErrors)
            .ThenBy(c => c.Score!.DiffLines)
            .ThenBy(c => c.Score!.CostUsd ?? decimal.MaxValue)
            .ThenBy(c => c.Index)
            .FirstOrDefault();
        var reason = winner is null
            ? "No candidate passed independent validation, unchanged test/config baseline, guardrails and review."
            : $"Candidate {winner.Index}: build/tests green, review Accept, no test loss; ordered by skipped tests, lint errors, diff lines, cost, then index.";
        return new(
            winner,
            candidates
                .OrderBy(c => c.Index)
                .Select(c =>
                    c with
                    {
                        Verdict =
                            winner?.Id == c.Id ? "Selected"
                            : c.Score?.Eligible == true ? "NotSelected"
                            : c.Verdict,
                        Reason = winner?.Id == c.Id ? reason : c.Reason,
                    }
                )
                .ToArray(),
            reason
        );
    }
}
