using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.Projects;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Chạy một DAG đã duyệt bằng đúng <see cref="PlanDispatcher"/> của đường file-based: package được ghi ra thư mục tạm theo
/// mẫu <c>director/work-package-template.md</c> rồi nạp lại, nên hai đường dùng chung một định dạng và một bộ kiểm.
/// </summary>
public sealed class DispatchPlanRunEngine(
    PlanDispatcher dispatcher,
    IProjectPolicyProvider policies
) : IPlanRunEngine
{
    public async Task<PlanRunEngineResult> RunAsync(PlanRunEngineInput input, CancellationToken ct)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "hrm-planrun-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var package in input.Packages)
                await File.WriteAllTextAsync(
                        Path.Combine(directory, WorkPackageWriter.FileName(package)),
                        WorkPackageWriter.Render(package),
                        ct
                    )
                    .ConfigureAwait(false);

            var settings = await policies
                .GetEffectiveAsync(input.ProjectId, ct)
                .ConfigureAwait(false);
            var result = await dispatcher
                .RunAsync(
                    new DispatchRequest(
                        input.PlanId,
                        input.RepoUrl,
                        input.BaseBranch,
                        directory,
                        Approved: true,
                        WorkspaceNamespace: TenantNamespaces.WorkspaceSegment(
                            input.TenantId,
                            input.ProjectId
                        ),
                        Policy: settings.ToRoutingPolicy(),
                        MaxRuns: input.MaxRuns,
                        Hooks: input.Hooks
                    ),
                    ct
                )
                .ConfigureAwait(false);
            return new PlanRunEngineResult(
                result.Status,
                result.PausedReason,
                result.Outcomes ?? [],
                result.IntegrationRepoPath,
                result.Issues
            );
        }
        finally
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
