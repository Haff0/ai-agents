using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Preview;
using Hrm.Domain.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Preview;

public sealed class PlanPreviewService(
    IProjectRepository projects,
    IProjectAccess access,
    ITenantContext tenant,
    IProjectPolicyProvider policies,
    IPlanPreviewStore store,
    IPreviewPlanner planner,
    CostEstimator estimator,
    IPreviewBudgetReader budget,
    IProjectQuota quota,
    ICostCalculator costs,
    IOptions<PreviewOptions> options,
    TimeProvider time,
    IAuditLog audit,
    ICliAvailability? availability = null
) : IPlanPreviewService
{
    private static readonly Regex Branch = new(
        @"^(?!-)(?!.*\.\.)[A-Za-z0-9._/-]{1,200}$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100)
    );

    public async Task<PlanPreviewResult> PreviewAsync(
        CreateWorkRequestCommand request,
        CancellationToken ct
    )
    {
        var (command, project) = await Resolve(request, ct);
        var actor = Actor();
        var hash = Hash(command);
        var settings = await policies.GetEffectiveAsync(project.Id, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var warnings = new List<string>
        {
            "Routing is a rule/policy preview with fallback T2; no model triage or repository inspection was performed.",
            "Cost range is +/-40% around tier estimates; retries, repairs, queue time and exact token usage are not guaranteed.",
        };
        var package = EstimatePackage(command, settings);
        var runs = settings.RequireIndependentReview ? 2 : 1;
        AddPackageWarnings(warnings, package, runs);
        var max = package.EstimatedCostMax * runs;
        var min = package.EstimatedCostMin * runs;
        warnings.AddRange(await budget.WarningsAsync(project.Id, max, runs, ct));
        await AddQuotaWarningAsync(warnings, project, ct);
        var (entry, created) = await store.BeginAsync(
            PlanPreview.Create(
                project.TenantId,
                project.Id,
                actor,
                hash,
                now,
                options.Value.TtlMinutes
            ),
            now,
            ct
        );
        if (!created)
            return Read(entry, true);
        var plan = await planner.PlanAsync(command, settings, ct);
        warnings.AddRange(plan.Warnings);
        var result = new PlanPreviewResult(
            entry.Id,
            project.Id,
            hash,
            plan.Text,
            new[] { package },
            min,
            max,
            package.EstimatedMinutesMin * runs,
            package.EstimatedMinutesMax * runs,
            warnings,
            entry.ExpiresUtc,
            plan.Source,
            plan.CostUsd
        );
        entry.Complete(JsonSerializer.Serialize(result), min, max, plan.CostUsd);
        audit.Append(
            new(
                "preview.create",
                "plan-preview",
                entry.Id.ToString(),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = project.Id,
                    ["planningSource"] = plan.Source,
                },
                TenantId: project.TenantId
            )
        );
        await store.CompleteAsync(entry, ct);
        return result;
    }

    /// <summary>Ước tính gói duy nhất của preview; không có model/CLI nào được phép thì 409.</summary>
    private PreviewPackage EstimatePackage(
        CreateWorkRequestCommand command,
        EffectiveProjectSettings settings
    )
    {
        var scope =
            command.Mode == WorkRequestModes.Analyze ? Array.Empty<string>() : new[] { "**" };
        try
        {
            return estimator.Estimate(
                "WR-1",
                command.Title,
                command.Description,
                scope,
                Array.Empty<string>(),
                settings.ToRoutingPolicy()
            );
        }
        catch (Exception ex)
            when (ex
                    is Hrm.Application.Abstractions.Routing.RoutingPolicyException
                        or Hrm.Application.Abstractions.Routing.NoAvailableCliException
            )
        {
            throw new PreviewException(409, "No allowed model/CLI can route this preview.");
        }
    }

    /// <summary>Cảnh báo về CLI dự đoán, giá model, tính phí thuê bao và review độc lập.</summary>
    private void AddPackageWarnings(List<string> warnings, PreviewPackage package, int runs)
    {
        if (availability == null || !availability.HasProbed)
            warnings.Add(
                "CLI availability has not been probed by this API process; actual Worker availability may differ."
            );
        else if (!availability.IsAvailable(package.Routing!.Cli))
            warnings.Add(
                "The predicted CLI is unavailable on the observed host; execution may reroute or be blocked."
            );
        if (!costs.IsPriced(package.Routing!.Model))
            warnings.Add("Model price is unknown; configured fallback estimate is used.");
        if (costs.BillingOf(package.Routing.Cli) == CliBilling.Subscription)
            warnings.Add(
                "Subscription billing: execution USD estimate is zero; run limits and subscription charges still apply."
            );
        if (runs == 2)
            warnings.Add(
                "Independent review is estimated as one additional same-tier run; actual reviewer routing may cost more."
            );
    }

    private async Task AddQuotaWarningAsync(
        List<string> warnings,
        Project project,
        CancellationToken ct
    )
    {
        try
        {
            await quota.EnsureCanCreateAsync(project, ct);
        }
        catch (QuotaExceededException)
        {
            warnings.Add(
                "Current project request/queue quota would block submission; execution rechecks it."
            );
        }
    }

    public async Task<PlanPreviewResult> GetAsync(Guid projectId, Guid id, CancellationToken ct)
    {
        await Require(projectId, ct);
        var entry = await store.GetAsync(id, ct);
        if (entry == null || entry.ProjectId != projectId || entry.CreatedBy != Actor())
            throw new PreviewException(404, "Preview not found.");
        return Read(entry, false);
    }

    public async Task<string> ConfirmAsync(
        CreateWorkRequestCommand request,
        Guid previewId,
        CancellationToken ct
    )
    {
        var (command, project) = await Resolve(request, ct);
        var entry = await store.GetAsync(previewId, ct);
        if (entry == null || entry.ProjectId != project.Id || entry.CreatedBy != Actor())
            throw new PreviewException(404, "Preview not found.");
        var payload = Read(entry, false);
        if (entry.RequestHash != Hash(command))
            throw new PreviewException(409, "Request changed since preview; create a new preview.");
        return payload.Plan;
    }

    private PlanPreviewResult Read(PlanPreview entry, bool cacheHit)
    {
        if (entry.ExpiresUtc <= time.GetUtcNow().UtcDateTime)
            throw new PreviewException(410, "Preview expired; create a new preview.");
        if (entry.PayloadJson == null)
            throw new PreviewException(409, "Preview is being prepared; retry shortly.");
        return JsonSerializer.Deserialize<PlanPreviewResult>(entry.PayloadJson)! with
        {
            CacheHit = cacheHit,
        };
    }

    private async Task<(CreateWorkRequestCommand Command, Project Project)> Resolve(
        CreateWorkRequestCommand r,
        CancellationToken ct
    )
    {
        if (
            string.IsNullOrWhiteSpace(r.Title)
            || r.Title.Length > 200
            || string.IsNullOrWhiteSpace(r.Description)
            || r.Description.Length > 20000
            || !WorkRequestModes.IsValid(r.Mode)
        )
            throw new PreviewException(400, "Invalid preview title, description or mode.");
        var project =
            (
                r.ProjectId is { } id
                    ? await projects.GetAsync(id, ct)
                    : await projects.GetDefaultAsync(ct)
            ) ?? throw new PreviewException(404, "Project not found.");
        await Require(project.Id, ct);
        var repo = r.RepoUrl ?? project.RepoUrl;
        var branch = r.Branch ?? project.DefaultBranch;
        if (
            repo != null && (repo.StartsWith('-') || !Uri.TryCreate(repo, UriKind.Absolute, out _))
            || branch != null && !Branch.IsMatch(branch)
        )
            throw new PreviewException(400, "Invalid repository URL or branch.");
        return (
            r with
            {
                Title = r.Title.Trim(),
                Description = r.Description.Trim(),
                RepoUrl = repo,
                Branch = branch,
                Mode = WorkRequestModes.Normalize(r.Mode),
                ProjectId = project.Id,
            },
            project
        );
    }

    private async Task Require(Guid project, CancellationToken ct)
    {
        var result = await access.CheckAsync(project, ProjectPermission.Run, ct);
        if (!result.IsAllowed)
            throw new PreviewException(
                result.Outcome == ProjectAccessOutcome.Forbidden ? 403 : 404,
                "Project access denied."
            );
    }

    private string Actor() =>
        !string.IsNullOrWhiteSpace(tenant.SubjectId) && tenant.SubjectId.Length <= 200
            ? tenant.SubjectId
            : throw new PreviewException(400, "A creator identity is required.");

    public static string Hash(CreateWorkRequestCommand c) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(
                        new
                        {
                            Schema = 1,
                            c.Title,
                            c.Description,
                            c.ProjectId,
                            c.RepoUrl,
                            c.Branch,
                            c.Mode,
                            c.UseContext,
                        }
                    )
                )
            )
        );
}
