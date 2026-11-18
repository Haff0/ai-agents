using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;

namespace Hrm.Infrastructure.GitHost;

/// <summary>Rebuild a separate branch from the exact reviewed base+patch; never publish a mutable agent worktree.</summary>
public sealed class ReviewedWorkRequestPublisher(
    IProjectGitHostResolver hosts,
    IReviewedDiffWorkspace patches,
    IWorkRepository repository,
    IApprovalService? approvals = null,
    IApprovalPolicy? approvalPolicy = null
) : IWorkRequestPublisher
{
    public void ValidateConfiguration(WorkRequest request, EffectiveProjectSettings settings)
    {
        settings = Hrm.Application.Features.Schedules.ScheduleExecutionPolicy.Apply(
            request,
            settings
        )!;
        if (!settings.OpenPullRequest)
            return;
        hosts.Resolve(settings.GitProvider);
        if (string.IsNullOrWhiteSpace(request.RepoUrl))
            throw new ProjectConfigurationException("Opening a PR requires a repository URL.");
        GitHostPolicy.ValidateTarget(
            string.IsNullOrWhiteSpace(request.Branch) ? "main" : request.Branch
        );
    }

    public async Task PublishAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        settings = Hrm.Application.Features.Schedules.ScheduleExecutionPolicy.Apply(
            request,
            settings
        )!;
        if (!settings.OpenPullRequest)
            return;
        ValidateConfiguration(request, settings);
        if (settings.RequireIndependentReview && !diff.IndependentReviewPassed)
            throw new InvalidOperationException(
                "Project requires a successfully reviewed diff before publishing."
            );
        if (settings.RequireHumanApproval || approvalPolicy?.Enabled == true)
        {
            var approved = approvals is null
                ? null
                : await approvals.GetApprovedDiffAsync(request.Id, ct);
            if (approved is null || !diff.SameArtifact(approved))
                throw new InvalidOperationException(
                    "Publishing requires approval of this exact diff snapshot."
                );
        }
        var workspace = await patches.PrepareAsync(request, diff, ct);
        try
        {
            var body =
                $"WorkRequest: {request.Id:D}\nProject: {request.ProjectId:D}\n\n{SecretRedactor.Redact(diff.Summary)}\n\n"
                + "Validated output contract. Published patch matches the reviewed snapshot. Human maintainer merges the draft PR.";
            var pull = await hosts
                .Resolve(settings.GitProvider)
                .PublishAsync(
                    new(
                        request.RepoUrl!,
                        workspace.RepoPath,
                        workspace.BranchName,
                        string.IsNullOrWhiteSpace(request.Branch) ? "main" : request.Branch,
                        "AI: " + SecretRedactor.Truncate(SecretRedactor.Redact(request.Title), 150),
                        body,
                        Scheduled: request.ScheduleId != null
                    ),
                    ct
                );
            request.SetPullRequest(pull.Url, pull.Number, pull.State);
            await repository.UpdateAsync(request, ct);
        }
        finally
        {
            await patches.CleanupAsync(workspace, CancellationToken.None);
        }
    }
}
