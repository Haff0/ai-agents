using Hrm.Application.Abstractions.GitHost;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.MultiRepo;

public sealed class MultiRepoPolicy
{
    public const string SectionName = "MultiRepo";
    public bool Enabled { get; set; }
    public int PollSeconds { get; set; } = 120;
    public List<RepoBinding> Repositories { get; set; } = [];

    public void Validate()
    {
        if (PollSeconds is < 30 or > 3600)
            throw new MultiRepoException("MultiRepo PollSeconds must be 30..3600.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var repo in Repositories)
        {
            var identity = GitHostPolicy.ParseGitHubRepository(repo.RepoUrl).Slug;
            if (
                tokens.TryGetValue(repo.TokenVariable, out var bound)
                && !bound.Equals(identity, StringComparison.OrdinalIgnoreCase)
            )
                throw new MultiRepoException("Each repository needs its own credential variable.");
            tokens[repo.TokenVariable] = identity;
            if (repo.ValidationCommands.Count > 0)
                RepoVerificationContext.ValidateCommands(repo.ValidationCommands);
            if (
                !repo.RepoUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                || repo.TenantId == Guid.Empty
                || repo.ProjectId == Guid.Empty
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    repo.TokenVariable,
                    "^[A-Z][A-Z0-9_]{2,100}$"
                )
                || !keys.Add($"{repo.TenantId}/{repo.ProjectId}/{identity}")
            )
                throw new MultiRepoException("Invalid repository allowlist/credential binding.");
        }
    }
}

public sealed class RepoBinding
{
    public Guid TenantId { get; set; }
    public Guid ProjectId { get; set; }
    public string RepoUrl { get; set; } = "";
    public string TokenVariable { get; set; } = "";
    public List<string> ValidationCommands { get; set; } = [];
}

public sealed class MultiRepoException(string message, int statusCode = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public interface IMultiRepoPipeline
{
    Task<string> ExecuteAsync(WorkRequest request, CancellationToken ct);
}

public interface IMultiRepoAccess
{
    IReadOnlyList<string> CredentialVariables => [];
    RepoBinding Resolve(Guid tenant, Guid project, string repoUrl);
    IDisposable Enter(Guid tenant, Guid project, string repoUrl, bool readOnly = false);
    IGitHost Host(Guid tenant, Guid project, string repoUrl);
}

public sealed record MultiRepoDiff(
    string Alias,
    string RepoUrl,
    string BaseBranch,
    string BaseCommit,
    string Patch,
    IReadOnlyList<string> FilesScope,
    IReadOnlyList<string>? ValidationCommands = null
);

public sealed record RepoInvocation(
    Guid WorkRequestId,
    string Alias,
    IReadOnlyList<string>? CredentialVariables = null
);

public static class RepoInvocationContext
{
    private static readonly AsyncLocal<RepoInvocation?> Slot = new();
    public static RepoInvocation? Current => Slot.Value;

    public static IDisposable Enter(RepoInvocation value)
    {
        var previous = Slot.Value;
        Slot.Value = value;
        return new Restore(previous);
    }

    private sealed class Restore(RepoInvocation? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
