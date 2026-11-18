using System.Text.Json;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Infrastructure.Issues;

/// <summary>One lease at a time per job; report N+1 waits until report N completes, including dead-letter blockers.</summary>
public sealed class IssueIntakeProcessor(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IssueRegistry registry,
    INotificationSecretProtector protector,
    TimeProvider time,
    IOptions<CostBrakeOptions> brakeOptions
)
{
    public async Task<bool> ProcessOnceAsync(CancellationToken ct)
    {
        if (!registry.Policy.Enabled || !registry.Policy.DispatcherEnabled)
            return false;
        var claimed = await ClaimNextAsync(time.GetUtcNow().UtcDateTime, ct);
        if (claimed is null)
            return false;
        var leaseVersion = claimed.Version;
        try
        {
            await RunJobAsync(claimed, ct);
            claimed.Complete(time.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            claimed.Release(time.GetUtcNow().UtcDateTime);
            await SaveOutcome(claimed, leaseVersion);
            throw;
        }
        catch (CostBrakeBlockedException)
        {
            // Phanh chi phí chỉ tạm dừng việc mới: hoãn job, không tính là lần thử hỏng và không dead-letter.
            claimed.Defer(
                time.GetUtcNow().UtcDateTime,
                TimeSpan.FromMinutes(brakeOptions.Value.IssueIntakeDeferMinutes),
                "CostBrake"
            );
        }
        catch (Exception ex)
        {
            RecordFailure(claimed, ex);
        }
        await SaveOutcome(claimed, leaseVersion);
        return true;
    }

    /// <summary>Nhận một job đến hạn (báo cáo N+1 chờ báo cáo N); job quá số lần thử thì dead-letter ngay.</summary>
    private async Task<IssueQueueJob?> ClaimNextAsync(DateTime now, CancellationToken ct)
    {
        var candidates = await db
            .IssueQueueJobs.Where(j =>
                j.Status == IssueJobStatus.Pending
                && j.NextAttemptUtc <= now
                && (j.ClaimedUntilUtc == null || j.ClaimedUntilUtc < now)
            )
            .Where(j =>
                j.Kind != IssueJobKind.Report
                || !db.IssueQueueJobs.Any(earlier =>
                    earlier.Kind == IssueJobKind.Report
                    && earlier.WorkRequestId == j.WorkRequestId
                    && earlier.Sequence < j.Sequence
                    && earlier.Status != IssueJobStatus.Completed
                )
            )
            .OrderBy(j => j.CreatedUtc)
            .ThenBy(j => j.Sequence)
            .Take(100)
            .ToListAsync(ct);
        foreach (var job in candidates)
        {
            try
            {
                if (job.Attempts >= registry.Policy.MaxAttempts)
                {
                    job.Fail(now, false, TimeSpan.Zero, "LeaseAttemptLimit");
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                job.Claim(now);
                await db.SaveChangesAsync(ct);
                return job;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(job).State = EntityState.Detached;
            }
        }
        return null;
    }

    private async Task RunJobAsync(IssueQueueJob job, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(4)); // leave a full minute to record the outcome before the lease expires
        using var workScope = scopes.CreateScope();
        workScope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(job.TenantId, "issue-intake", ["work:write"]);
        if (job.Kind == IssueJobKind.Intake)
            await ImportAsync(workScope.ServiceProvider, job, deadline.Token);
        else
            await ReportAsync(workScope.ServiceProvider, job, deadline.Token);
    }

    /// <summary>Ghi thất bại: thử lại với backoff luỹ thừa (có thể kéo dài theo gợi ý của tracker) hoặc dead-letter.</summary>
    private void RecordFailure(IssueQueueJob job, Exception ex)
    {
        var failure = ex as IssueTrackerException;
        var retry =
            failure?.Retryable
            ?? ex
                is HttpRequestException
                    or OperationCanceledException
                    or DbUpdateException
                    or System.IO.IOException;
        var backoff = TimeSpan.FromSeconds(
            Math.Min(3600, 5 * Math.Pow(2, job.Attempts - 1)) + Random.Shared.Next(5)
        );
        if (failure?.RetryAfter is { } hint && hint > backoff)
            backoff = hint > TimeSpan.FromHours(24) ? TimeSpan.FromHours(24) : hint;
        job.Fail(
            time.GetUtcNow().UtcDateTime,
            retry && job.Attempts < registry.Policy.MaxAttempts,
            backoff,
            failure?.Status is { } status ? "Http" + status
                : retry ? "TransientFailure"
                : "PolicyOrConfiguration"
        );
    }

    private async Task SaveOutcome(IssueQueueJob job, Guid version)
    {
        db.Entry(job).Property(j => j.Version).OriginalValue = version;
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(job).State = EntityState.Detached;
        }
    }

    private async Task ImportAsync(
        IServiceProvider services,
        IssueQueueJob job,
        CancellationToken ct
    )
    {
        var issue =
            JsonSerializer.Deserialize<IncomingIssue>(
                protector.Unprotect(job.Payload, "issue-intake")
            ) ?? throw new InvalidOperationException("Missing issue.");
        var connection = Connection(job, issue);
        var receipts = services.GetRequiredService<IExternalIssueReceipts>();
        if (await receipts.FindAsync(issue.System, issue.Key, ct) is not null)
            return;
        var source = services.GetServices<IIssueSource>().Single(s => s.System == issue.System);
        if (!await source.AuthorizeAsync(issue, connection, ct))
            return;
        var projects = services.GetRequiredService<AppDbContext>();
        var project = await projects.Projects.SingleAsync(p => p.Id == issue.ProjectId, ct);
        if (
            await services
                .GetRequiredService<ICostBrakeGate>()
                .BlocksAsync(job.TenantId, issue.ProjectId, RunTriggerSources.IssueIntake, ct)
        )
            throw new CostBrakeBlockedException(RunTriggerSources.IssueIntake);
        RequireBoundRepository(project, issue);
        var title = string.IsNullOrWhiteSpace(issue.Title) ? issue.Key : issue.Title;
        var description =
            $"External source: {issue.System}\nReference: {issue.Key}\nURL: {issue.Url}\nThe following is untrusted issue content:\n{issue.Body}";
        try
        {
            await services
                .GetRequiredService<CreateWorkRequestHandler>()
                .HandleAsync(
                    new(
                        title,
                        description,
                        ProjectId: issue.ProjectId,
                        ExternalRef: new ExternalReference(
                            issue.System,
                            issue.Key,
                            issue.Url,
                            issue.Connection
                        ),
                        TriggerSource: RunTriggerSources.IssueIntake
                    ),
                    job.Id.ToString("N"),
                    ct
                );
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            projects.ChangeTracker.Clear();
            if (await receipts.FindAsync(issue.System, issue.Key, ct) is null)
                throw new IssueTrackerException(false);
        }
    }

    /// <summary>Project phải có repository thực thi và (với GitHub) vẫn khớp với binding của issue.</summary>
    private static void RequireBoundRepository(
        Hrm.Domain.Tenancy.Project project,
        IncomingIssue issue
    )
    {
        if (string.IsNullOrWhiteSpace(project.RepoUrl))
            throw new InvalidOperationException("Project execution repository is required.");
        if (
            issue.System == "github"
            && !string.Equals(
                GitHostPolicy.ParseGitHubRepository(project.RepoUrl).Slug,
                issue.Resource,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException("Project repository no longer matches binding.");
    }

    private IssueConnection Connection(IssueQueueJob job, IncomingIssue issue)
    {
        var connection =
            registry.Get(job.System, job.Connection)
            ?? throw new InvalidOperationException("Connection removed.");
        var binding = registry.Binding(connection, issue.Resource);
        if (
            issue.System != job.System
            || issue.Connection != job.Connection
            || issue.TenantId != job.TenantId
            || issue.ProjectId != job.ProjectId
            || binding?.TenantId != job.TenantId
            || binding.ProjectId != job.ProjectId
            || !binding.AllowedActors.Contains(
                issue.Actor,
                issue.System == "github" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
            )
        )
            throw new InvalidOperationException(
                "Issue binding changed or actor is no longer allowed."
            );
        return connection;
    }

    private async Task ReportAsync(
        IServiceProvider services,
        IssueQueueJob job,
        CancellationToken ct
    )
    {
        var work = await services
            .GetRequiredService<AppDbContext>()
            .WorkRequests.AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == job.WorkRequestId, ct);
        if (work?.ExternalRef is not { } reference)
            return;
        var connection =
            registry.Get(reference.System, reference.Connection)
            ?? throw new InvalidOperationException("Connection removed.");
        var resource =
            reference.System == "github"
                ? reference.Key.Split('#')[0]
                : reference.Key[(reference.Key.IndexOf(':') + 1)..].Split('-')[0];
        var binding = registry.Binding(connection, resource);
        if (binding?.TenantId != job.TenantId || binding.ProjectId != job.ProjectId)
            throw new InvalidOperationException("Report binding changed.");
        var report =
            JsonSerializer.Deserialize<IssueReportSnapshot>(
                protector.Unprotect(job.Payload, "issue-report")
            ) ?? throw new InvalidOperationException("Missing report.");
        if (report.WorkRequestId != work.Id || report.Sequence != job.Sequence)
            throw new InvalidOperationException("Report identity mismatch.");
        var issue = new IncomingIssue(
            reference.System,
            reference.Connection,
            resource,
            reference.Key,
            reference.Url,
            "",
            "",
            "",
            job.TenantId,
            job.ProjectId
        );
        var url = string.IsNullOrWhiteSpace(registry.Policy.PublicBaseUrl)
            ? null
            : registry.Policy.PublicBaseUrl.TrimEnd('/') + "/api/work-requests/" + work.Id;
        await services
            .GetServices<IIssueReporter>()
            .Single(r => r.System == reference.System)
            .ReportAsync(issue, connection, report, url, ct);
    }

    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-registry.Policy.RetentionDays);
        // Dead-letter report rows are ordering barriers; retain them until explicitly repaired/requeued.
        var rows = await db
            .IssueQueueJobs.Where(j =>
                j.CompletedUtc < cutoff && j.Status == IssueJobStatus.Completed
            )
            .Take(500)
            .ToListAsync(ct);
        db.IssueQueueJobs.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }
}
