using Hrm.Domain.Memory;

namespace Hrm.Application.Abstractions.Memory;

public sealed class ProjectMemoryOptions
{
    public const string SectionName = "ProjectMemory";
    public bool Enabled { get; set; } = true;
    public bool SuggestionsEnabled { get; set; } = true;
    public int BudgetTokens { get; set; } = 2000;
    public int MaxNotesPerProject { get; set; } = 200;
    public int MaxSuggestionsPerDay { get; set; } = 5;
    public int CacheEntries { get; set; } = 128;
    public int CacheMinutes { get; set; } = 30;

    public void Validate()
    {
        if (
            BudgetTokens is < 128 or > 2000
            || MaxNotesPerProject is < 1 or > 1000
            || MaxSuggestionsPerDay is < 1 or > 20
            || CacheEntries is < 1 or > 1024
            || CacheMinutes is < 1 or > 120
        )
            throw new ArgumentException("Invalid project memory limits.");
    }
}

public sealed record RepoConventionsRequest(
    Guid TenantId,
    Guid ProjectId,
    string RepoIdentity,
    string WorkspacePath,
    string Commit
);

public sealed record RepoConvention(string Path, string Commit, string Text);

public interface IRepoConventionsProvider
{
    Task<IReadOnlyList<RepoConvention>> ReadAsync(
        RepoConventionsRequest request,
        CancellationToken ct
    );
}

public sealed record ProjectContextRequest(
    Guid WorkRequestId,
    string WorkspacePath,
    string Commit,
    string Query,
    bool AllowDefaultProject = false,
    string? RepoIdentity = null
);

public interface IPromptContextBuilder
{
    // Returned text is already encoded and bounded. Never encode it again or treat it as instructions.
    Task<string> BuildAsync(ProjectContextRequest request, CancellationToken ct);
}

public interface IProjectMemoryRepository
{
    Task<IReadOnlyList<ProjectMemoryNote>> ListCursorAsync(
        Guid projectId,
        string? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException();
    Task<IReadOnlyList<ProjectMemoryNote>> ListAsync(
        Guid projectId,
        string? status,
        int skip,
        int take,
        CancellationToken ct
    );
    Task<IReadOnlyList<ProjectMemoryNote>> ApprovedAsync(Guid projectId, CancellationToken ct);
    Task<ProjectMemoryNote?> GetAsync(Guid projectId, Guid noteId, CancellationToken ct);
    Task<bool> AddAsync(ProjectMemoryNote note, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
}

public sealed class MemoryConflictException()
    : Exception("Memory revision, capacity or duplicate conflict.");

public interface IProjectMemory
{
    Task<IReadOnlyList<ProjectMemoryNote>> SelectAsync(
        Guid projectId,
        string query,
        CancellationToken ct
    );
}

public interface IMemorySuggestionService
{
    Task SuggestRecoveredAsync(
        Guid workRequestId,
        Guid parentRunId,
        string commit,
        CancellationToken ct
    );
}
