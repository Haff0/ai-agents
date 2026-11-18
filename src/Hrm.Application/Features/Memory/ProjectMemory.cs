using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Security;
using Hrm.Domain.Memory;

namespace Hrm.Application.Features.Memory;

/// <summary>Deterministic keyword relevance; only approved notes, no vector service or model call.</summary>
public sealed class ProjectMemory(IProjectMemoryRepository repository, IOutputRedactor redactor)
    : IProjectMemory
{
    private static readonly Regex Words = new(
        @"[\p{L}\p{N}_-]{2,64}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
    );

    public async Task<IReadOnlyList<ProjectMemoryNote>> SelectAsync(
        Guid projectId,
        string query,
        CancellationToken ct
    )
    {
        var safe = redactor.Redact(query.Length > 4000 ? query[..4000] : query);
        var terms = Words
            .Matches(safe.ToLowerInvariant())
            .Select(x => x.Value)
            .ToHashSet(StringComparer.Ordinal);
        var notes = await repository.ApprovedAsync(projectId, ct);
        return notes
            .Where(x => x.Status == "approved")
            .Select(x =>
                (
                    Note: x,
                    Score: Words
                        .Matches(x.Text.ToLowerInvariant())
                        .Select(m => m.Value)
                        .Distinct()
                        .Count(terms.Contains)
                )
            )
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Note.ApprovedUtc)
            .ThenBy(x => x.Note.Id)
            .Select(x => x.Note)
            .ToArray();
    }
}
