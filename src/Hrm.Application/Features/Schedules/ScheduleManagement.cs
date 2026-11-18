using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Schedules;
using Hrm.Domain.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Schedules;

public sealed class ScheduleManagement(
    IScheduleStore store,
    IScheduleEvaluator evaluator,
    IProjectAccess access,
    IProjectPolicyProvider policies,
    IOptions<CostOptions> cost,
    IAuditLog audit,
    TimeProvider time
)
{
    public async Task<IReadOnlyList<Schedule>> ListAsync(
        Guid? projectId,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        IReadOnlyList<Guid> ids;
        if (projectId is { } id)
        {
            await RequireAsync(id, ProjectPermission.Read, ct);
            ids = new[] { id };
        }
        else
            ids = await access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct);
        return await store.ListAsync(ids, Math.Max(0, skip), Math.Clamp(take, 1, 100), ct);
    }

    public async Task<IReadOnlyList<Schedule>> ListCursorAsync(
        Guid? projectId,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    )
    {
        IReadOnlyList<Guid> ids;
        if (projectId is { } id)
        {
            await RequireAsync(id, ProjectPermission.Read, ct);
            ids = [id];
        }
        else
            ids = await access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct);
        return await store.ListCursorAsync(ids, position, ct);
    }

    public async Task<IReadOnlyList<ScheduleRun>> RunsCursorAsync(
        Guid id,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    )
    {
        await GetAsync(id, ProjectPermission.Read, ct);
        return await store.RunsCursorAsync(id, position, ct);
    }

    public async Task<Schedule> GetAsync(
        Guid id,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var schedule =
            await store.GetAsync(id, ct) ?? throw new ScheduleException(404, "Schedule not found.");
        await RequireAsync(schedule.ProjectId, permission, ct);
        return schedule;
    }

    public async Task<Schedule> CreateAsync(ScheduleDefinition definition, CancellationToken ct)
    {
        var project = await RequireAsync(definition.ProjectId, ProjectPermission.Configure, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var schedule = new Schedule(Guid.NewGuid(), project.TenantId, project.Id, now);
        await ConfigureAsync(schedule, definition, project, now, ct);
        Audit(schedule, "create");
        await store.AddAsync(schedule, ct);
        return schedule;
    }

    public async Task<Schedule> PatchAsync(Guid id, SchedulePatch patch, CancellationToken ct)
    {
        var schedule = await GetAsync(id, ProjectPermission.Configure, ct);
        if (patch.Revision < 1)
            throw new ScheduleException(400, "Revision must be positive.");
        if (schedule.Revision != patch.Revision)
            throw new ScheduleException(409, "Schedule changed; reload its revision.");
        var project = await RequireAsync(schedule.ProjectId, ProjectPermission.Configure, ct);
        await ConfigureAsync(
            schedule,
            new(
                schedule.ProjectId,
                patch.Name ?? schedule.Name,
                patch.CronExpression ?? schedule.CronExpression,
                patch.TimeZone ?? schedule.TimeZone,
                patch.RequestTemplate ?? schedule.RequestTemplate,
                patch.RepoUrl ?? schedule.RepoUrl,
                patch.Branch ?? schedule.Branch,
                patch.Enabled ?? schedule.Enabled,
                patch.MaxBudgetPerRun ?? schedule.MaxBudgetPerRun,
                patch.MaxBudgetPerMonth ?? schedule.MaxBudgetPerMonth,
                patch.ConcurrencyLimit ?? schedule.ConcurrencyLimit
            ),
            project,
            time.GetUtcNow().UtcDateTime,
            ct
        );
        Audit(schedule, "update");
        await store.SaveAsync(ct);
        return schedule;
    }

    public async Task DeleteAsync(Guid id, long revision, CancellationToken ct)
    {
        var schedule = await GetAsync(id, ProjectPermission.Configure, ct);
        if (revision < 1)
            throw new ScheduleException(400, "Revision must be positive.");
        if (schedule.Revision != revision)
            throw new ScheduleException(409, "Schedule changed; reload its revision.");
        schedule.Delete(time.GetUtcNow().UtcDateTime);
        Audit(schedule, "delete");
        await store.SaveAsync(ct);
    }

    public async Task<ScheduleRun> RunNowAsync(
        Guid id,
        string key,
        string correlationId,
        CancellationToken ct
    )
    {
        await GetAsync(id, ProjectPermission.Run, ct);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(c => c < 33 || c > 126))
            throw new ScheduleException(
                400,
                "Idempotency-Key (1-128 printable non-space ASCII characters) is required."
            );
        return await store.FireAsync(id, key, correlationId, ct)
            ?? throw new ScheduleException(404, "Schedule not found.");
    }

    public async Task<IReadOnlyList<ScheduleRun>> RunsAsync(
        Guid id,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        await GetAsync(id, ProjectPermission.Read, ct);
        return await store.RunsAsync(id, Math.Max(0, skip), Math.Clamp(take, 1, 100), ct);
    }

    private async Task ConfigureAsync(
        Schedule schedule,
        ScheduleDefinition d,
        Project project,
        DateTime now,
        CancellationToken ct
    )
    {
        if (d.ConcurrencyLimit != 1)
            throw new ScheduleException(
                400,
                "ConcurrencyLimit must be 1; one active request/PR per schedule."
            );
        if (new[] { d.MaxBudgetPerRun, d.MaxBudgetPerMonth }.Any(v => decimal.Round(v, 6) != v))
            throw new ScheduleException(400, "Budgets support at most six decimal places.");
        var text = ResolveRequestTemplate(d);
        var repo = d.RepoUrl ?? project.RepoUrl;
        var branch = d.Branch ?? project.DefaultBranch ?? "main";
        if (
            d.Name == null
            || d.CronExpression == null
            || d.TimeZone == null
            || text == null
            || repo == null
        )
            throw new ScheduleException(
                400,
                "Name, cron, time zone, template and repository are required."
            );
        ValidateGitTarget(repo, branch);
        var next = evaluator.NextUtc(d.CronExpression, d.TimeZone, now);
        if (d.Enabled)
            await EnsureCanEnableAsync(project, ct);
        try
        {
            schedule.Configure(
                d.Name.Trim(),
                d.CronExpression,
                d.TimeZone,
                text,
                repo,
                branch,
                d.Enabled,
                d.MaxBudgetPerRun,
                d.MaxBudgetPerMonth,
                next,
                now
            );
        }
        catch (ArgumentException)
        {
            throw new ScheduleException(400, "Invalid schedule fields or budget limits.");
        }
    }

    /// <summary>Nội dung yêu cầu lấy từ <c>RequestTemplate</c> hoặc từ mẫu bảo trì theo <c>TemplateId</c> (không được đưa cả hai).</summary>
    private static string? ResolveRequestTemplate(ScheduleDefinition d)
    {
        if (d.TemplateId == null)
            return d.RequestTemplate;
        if (d.RequestTemplate != null)
            throw new ScheduleException(400, "Choose TemplateId or RequestTemplate.");
        return ScheduleTemplates.All.SingleOrDefault(t => t.Id == d.TemplateId)?.RequestTemplate
            ?? throw new ScheduleException(400, "Unknown maintenance template.");
    }

    private static void ValidateGitTarget(string repo, string branch)
    {
        try
        {
            GitHostPolicy.ParseGitHubRepository(repo);
            GitHostPolicy.ValidateTarget(branch);
        }
        catch (ArgumentException)
        {
            throw new ScheduleException(
                400,
                "Use a credential-free GitHub remote and a valid base branch."
            );
        }
    }

    private async Task EnsureCanEnableAsync(Project project, CancellationToken ct)
    {
        if (!cost.Value.Enabled)
            throw new ScheduleException(409, "Enable cost tracking before enabling a schedule.");
        var settings = await policies.GetEffectiveAsync(project.Id, ct);
        if (!settings.OpenPullRequest || string.IsNullOrWhiteSpace(settings.GitProvider))
            throw new ScheduleException(
                409,
                "Configure project draft PR publishing before enabling a schedule."
            );
    }

    private async Task<Project> RequireAsync(
        Guid projectId,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var result = await access.CheckAsync(projectId, permission, ct);
        if (!result.IsAllowed)
            throw new ScheduleException(
                result.Outcome == ProjectAccessOutcome.Forbidden ? 403 : 404,
                result.Outcome == ProjectAccessOutcome.Forbidden
                    ? "Insufficient project permission."
                    : "Project not found."
            );
        return result.Project!;
    }

    private void Audit(Schedule schedule, string action) =>
        audit.Append(
            new(
                "schedule." + action,
                "Schedule",
                schedule.Id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = schedule.ProjectId,
                    ["revision"] = schedule.Revision,
                    ["enabled"] = schedule.Enabled,
                },
                TenantId: schedule.TenantId
            )
        );
}
