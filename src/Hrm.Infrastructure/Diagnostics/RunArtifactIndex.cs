using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Diagnostics;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hrm.Infrastructure.Diagnostics;

public sealed class RunArtifactIndex(IServiceScopeFactory scopes, TimeProvider time)
{
    private IServiceScope Scope(RunCaptureContext context)
    {
        var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(context.TenantId, "run-diagnostics");
        return scope;
    }
    public async Task<bool> CreateAsync(RunCaptureContext context, string name, CancellationToken ct)
    {
        using var scope = Scope(context); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var valid = await (from run in db.AgentRuns
                           join work in db.WorkRequests on run.WorkRequestId equals work.Id
                           where run.Id == context.RunId && work.Id == context.WorkRequestId && work.ProjectId == context.ProjectId
                           select run.Id).AnyAsync(ct);
        if (!valid) return false;
        if (await Query(db, context).AnyAsync(a => a.Name == name, ct)) return false;
        db.RunArtifacts.Add(RunArtifact.Create(context.TenantId, context.ProjectId, context.WorkRequestId, context.RunId, name, time.GetUtcNow().UtcDateTime));
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" }) { return false; }
    }
    public async Task UpdateAsync(RunCaptureContext context, string name, long bytes, long sequence, bool truncated, bool complete, string? hash, CancellationToken ct)
    {
        using var scope = Scope(context); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await Query(db, context).SingleAsync(a => a.Name == name, ct);
        row.Progress(bytes, sequence, truncated, complete, hash, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
    }
    public async Task<IReadOnlyList<ArtifactInfo>> ListAsync(RunCaptureContext context, CancellationToken ct)
    {
        using var scope = Scope(context); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await Query(db, context).AsNoTracking().OrderBy(a => a.Name)
            .Select(a => new ArtifactInfo(a.Name, a.SizeBytes, a.Sha256, a.Truncated, a.LastSequence, a.Sealed, a.UpdatedUtc)).ToListAsync(ct);
    }
    public async Task RemoveAsync(RunCaptureContext context, string name, CancellationToken ct)
    {
        using var scope = Scope(context); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await Query(db, context).SingleOrDefaultAsync(a => a.Name == name, ct);
        if (row is not null) { db.RunArtifacts.Remove(row); await db.SaveChangesAsync(ct); }
    }
    private static IQueryable<RunArtifact> Query(AppDbContext db, RunCaptureContext c) => db.RunArtifacts
        .Where(a => a.TenantId == c.TenantId && a.ProjectId == c.ProjectId && a.WorkRequestId == c.WorkRequestId && a.RunId == c.RunId);
}
