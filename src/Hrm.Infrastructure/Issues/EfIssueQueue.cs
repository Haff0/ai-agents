using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hrm.Infrastructure.Issues;

public sealed class EfIssueInbox(IServiceScopeFactory scopes, INotificationSecretProtector protector, TimeProvider time) : IIssueInbox
{
    public async Task AcceptAsync(IncomingIssue issue, string deliveryId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(issue.TenantId, "issue-webhook");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hash = ExternalReference.Hash(issue.System, issue.Key);
        if (await db.ExternalIssueReceipts.AnyAsync(r => r.SourceHash == hash, ct)) return;
        if (await db.IssueQueueJobs.AnyAsync(j => j.Kind == IssueJobKind.Intake && j.System == issue.System && j.Connection == issue.Connection && j.DedupeKey == deliveryId, ct)) return;
        var payload = protector.Protect(JsonSerializer.Serialize(issue), "issue-intake");
        db.IssueQueueJobs.Add(IssueQueueJob.Create(issue.TenantId, issue.ProjectId, IssueJobKind.Intake,
            issue.System, issue.Connection, deliveryId, payload, time.GetUtcNow().UtcDateTime));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            // A concurrent request won the same delivery. No WorkRequest or broker event was created here.
        }
    }
}

public sealed class EfExternalIssueReceipts(AppDbContext db) : IExternalIssueReceipts
{
    public async Task<ExternalReceiptInfo?> FindAsync(string system, string key, CancellationToken ct)
    {
        var hash = ExternalReference.Hash(system, key);
        return await db.ExternalIssueReceipts.AsNoTracking().Where(r => r.SourceHash == hash)
            .Select(r => new ExternalReceiptInfo(r.WorkRequestId)).SingleOrDefaultAsync(ct);
    }
    public void Stage(WorkRequest request)
    {
        if (request.ExternalRef is not { } reference) throw new InvalidOperationException("External reference is required.");
        db.ExternalIssueReceipts.Add(ExternalIssueReceipt.Create(request.TenantId, request.ProjectId, request.Id, reference));
    }
}

/// <summary>Snapshots are staged in the same SaveChanges as status/PR changes, reusing plan 020's outbox principle.</summary>
public sealed class EfIssueReportOutbox(AppDbContext db, IssueRegistry registry, INotificationSecretProtector protector, TimeProvider time) : IIssueReportOutbox
{
    public void Stage(WorkRequest request)
    {
        if (!registry.Policy.Enabled || request.ExternalRef is not { } reference) return;
        var state = JsonSerializer.Serialize(new { status = request.Status.ToString(), pr = request.PullRequestUrl, prState = request.PullRequestState });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state))).ToLowerInvariant();
        if (!request.AdvanceIssueReport(hash)) return;
        var report = new IssueReportSnapshot(request.Id, request.IssueReportSequence, request.Status.ToString(), request.PullRequestUrl, request.PullRequestState);
        var payload = protector.Protect(JsonSerializer.Serialize(report), "issue-report");
        db.IssueQueueJobs.Add(IssueQueueJob.Create(request.TenantId, request.ProjectId, IssueJobKind.Report, reference.System,
            reference.Connection, request.Id.ToString("N") + ":" + request.IssueReportSequence, payload,
            time.GetUtcNow().UtcDateTime, request.Id, request.IssueReportSequence));
    }
}
