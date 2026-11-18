using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Diagnostics;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Diagnostics;

public sealed class DiagnosticsRetentionTests
{
    private static async Task<int> Purge(DiagnosticsRig rig, bool dry = false, int days = 30)
    {
        using var scope = rig.Scope();
        var target = new RunArtifactRetentionTarget(scope.ServiceProvider.GetRequiredService<AppDbContext>(), rig.Store);
        return await target.PurgeAsync(new(rig.Time.GetUtcNow().UtcDateTime, new RetentionOptions { ArtifactDays = days, BatchSize = 1 }, dry), default);
    }
    [Fact]
    public async Task Dry_run_counts_expired_terminal_evidence_without_deleting_and_real_cleanup_is_idempotent()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await rig.Store.PutTextAsync(rig.Context, "result.json", "{}", default); await rig.Store.PutTextAsync(rig.Context, "changes.patch", "patch", default);
        await rig.FinishAsync(); rig.Time.Advance(TimeSpan.FromDays(40));
        Assert.Equal(2, await Purge(rig, true)); Assert.Equal(2, (await rig.Store.ListAsync(rig.Context, default)).Count);
        Assert.Equal(2, await Purge(rig)); Assert.Empty(await rig.Store.ListAsync(rig.Context, default)); Assert.Equal(0, await Purge(rig));
        Assert.Empty(Directory.EnumerateFiles(rig.Options.RootPath, "*", SearchOption.AllDirectories));
    }
    [Fact]
    public async Task Running_requests_and_recent_artifacts_are_protected_and_forever_policy_never_deletes()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync(); await rig.Store.PutTextAsync(rig.Context, "result.json", "{}", default);
        rig.Time.Advance(TimeSpan.FromDays(40)); Assert.Equal(0, await Purge(rig));
        await rig.FinishAsync(false); Assert.Equal(0, await Purge(rig)); // ended run still belongs to active request
        await rig.DbAsync(async db => { (await db.WorkRequests.SingleAsync()).MarkCompleted("done"); await db.SaveChangesAsync(); return 0; });
        Assert.Equal(0, await Purge(rig, days: 0));
        await rig.Store.PutTextAsync(rig.Context, "changes.patch", "new patch", default);
        Assert.Equal(1, await Purge(rig));
        Assert.Equal("changes.patch", Assert.Single(await rig.Store.ListAsync(rig.Context, default)).Name);
    }
    [Fact]
    public async Task Cleanup_index_survives_database_hard_delete_until_physical_files_are_removed()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync(); await rig.Store.PutTextAsync(rig.Context, "result.json", "{}", default); await rig.FinishAsync();
        await rig.DbAsync(async db => { db.AgentRuns.RemoveRange(db.AgentRuns); db.WorkRequests.RemoveRange(db.WorkRequests); await db.SaveChangesAsync(); return 0; });
        Assert.Single(await rig.Store.ListAsync(rig.Context, default)); rig.Time.Advance(TimeSpan.FromDays(40));
        Assert.Equal(1, await Purge(rig)); Assert.Empty(await rig.Store.ListAsync(rig.Context, default));
    }
    [Fact]
    public async Task Failed_physical_deletion_keeps_the_durable_index_for_retry()
    {
        if (OperatingSystem.IsWindows()) return;
        using var rig = new DiagnosticsRig(); await rig.SeedAsync(); await rig.Store.PutTextAsync(rig.Context, "result.json", "{}", default); await rig.FinishAsync();
        var file = Directory.GetFiles(rig.Options.RootPath, "result.json", SearchOption.AllDirectories).Single();
        var outside = Path.Combine(rig.DirectoryPath, "outside.json"); File.Move(file, outside); File.CreateSymbolicLink(file, outside);
        rig.Time.Advance(TimeSpan.FromDays(40)); await Assert.ThrowsAsync<IOException>(() => Purge(rig));
        Assert.Single(await rig.Store.ListAsync(rig.Context, default)); Assert.True(File.Exists(outside));
        File.Delete(file); File.Move(outside, file); Assert.Equal(1, await Purge(rig));
    }
}
