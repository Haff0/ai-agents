namespace Hrm.Application.Abstractions.Workspace;

public interface IWorkspaceProvisioner
{
    Task<Workspace> ProvisionAsync(WorkspaceRequest request, CancellationToken cancellationToken);

    Task CleanupAsync(Workspace workspace, CancellationToken cancellationToken);
}

/// <param name="Namespace">
/// Đoạn thư mục theo tenant+project (xem <c>TenantNamespaces.WorkspaceSegment</c>) để clone/worktree của các project không đụng nhau.
/// Null = không có namespace (project mặc định, đường dẫn cũ).
/// </param>
public sealed record WorkspaceRequest(
    Guid WorkRequestId,
    string? RepoUrl,
    string BaseBranch,
    string BranchName,
    string? Namespace = null,
    Guid? OwnerWorkRequestId = null
);

public sealed record Workspace(string Path, string BranchName, string BaseCommit, string RepoPath)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IAsyncDisposable? Lifetime { get; init; }
}

public sealed class WorkspaceException : Exception
{
    public WorkspaceException(string message)
        : base(message) { }

    public WorkspaceException(string message, Exception inner)
        : base(message, inner) { }
}
