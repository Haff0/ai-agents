using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.GitHost;

/// <summary>Named adapters; unknown providers fail instead of falling back to another host.</summary>
public sealed record GitHostRegistration(string Name, IGitHost Host);

public interface IProjectGitHostResolver
{
    IGitHost Resolve(string? provider);
}

/// <summary>Publishes only the immutable validated/approved patch and saves PR metadata on the request.</summary>
public interface IReviewedDiffWorkspace
{
    Task<Hrm.Application.Abstractions.Workspace.Workspace> PrepareAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct,
        bool commit = true
    );
    Task CleanupAsync(
        Hrm.Application.Abstractions.Workspace.Workspace workspace,
        CancellationToken ct
    );
}

public interface IWorkRequestPublisher
{
    void ValidateConfiguration(WorkRequest request, EffectiveProjectSettings settings);
    Task PublishAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        EffectiveProjectSettings settings,
        CancellationToken ct
    );
}
