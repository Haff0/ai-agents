namespace Hrm.Application.Abstractions.Workspace;

public interface IWorkspaceActivity
{
    Task<bool> IsActiveAsync(Guid ownerId, CancellationToken ct);
}
