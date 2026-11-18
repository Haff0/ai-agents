using System.Text.Json;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Repair;
using Hrm.Domain.Tasks;
using Hrm.Tests.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Memory;

public sealed class MemorySuggestionTests
{
    private static async Task SeedRecovery(
        DiagnosticsRig rig,
        bool passed = true,
        int attempts = 1,
        string? failure = null
    )
    {
        await rig.SeedAsync();
        await rig.DbAsync(async db =>
        {
            var run = await db.AgentRuns.SingleAsync();
            run.RecordRepairSummary(
                JsonSerializer.Serialize(new RepairSummary(passed, "Passed", attempts, 10, 0.1m))
            );
            run.Complete("{}");
            var a = RepairAttempt.Start(
                rig.Context.TenantId,
                rig.Context.WorkRequestId,
                rig.Context.RunId,
                1,
                "fake",
                "model",
                "T2",
                new string('a', 64),
                failure ?? "CS1002: semicolon expected in src/App.cs"
            );
            a.Complete(
                null,
                passed ? "Passed" : "Failed",
                10,
                0.1m,
                new string('a', 64),
                failure ?? "CS1002: semicolon expected in src/App.cs"
            );
            db.RepairAttempts.Add(a);
            await db.SaveChangesAsync();
            return 0;
        });
    }

    private static async Task Suggest(DiagnosticsRig rig, Guid? tenant = null)
    {
        using var scope = rig.Scope(tenant ?? rig.Context.TenantId);
        await scope
            .ServiceProvider.GetRequiredService<IMemorySuggestionService>()
            .SuggestRecoveredAsync(
                rig.Context.WorkRequestId,
                rig.Context.RunId,
                new string('a', 40),
                default
            );
    }

    [Fact]
    public async Task VerifiedRedThenGreenCreatesExactlyOnePendingObservationAcrossConcurrentRedelivery()
    {
        using var rig = new DiagnosticsRig();
        await SeedRecovery(rig);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Suggest(rig)));
        await rig.DbAsync(async db =>
        {
            var note = await db.ProjectMemoryNotes.SingleAsync();
            Assert.Equal("pending", note.Status);
            Assert.Equal("suggested", note.Source);
            Assert.Equal(rig.Context.RunId, note.SourceRunId);
            Assert.Contains("CS1002", note.Text);
            Assert.Null(note.ApprovedBy);
            Assert.Single(
                await db.AuditEntries.Where(x => x.Action == "memory.suggest").ToListAsync()
            );
            return 0;
        });
        using var scope = rig.Scope(rig.Context.TenantId);
        Assert.Empty(
            await scope
                .ServiceProvider.GetRequiredService<IProjectMemory>()
                .SelectAsync(rig.Context.ProjectId, "build", default)
        );
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task FailedRecoveryOrAlreadyGreenRunCannotCreateLesson(bool passed, int attempts)
    {
        using var rig = new DiagnosticsRig();
        await SeedRecovery(rig, passed, attempts);
        await Suggest(rig);
        await rig.DbAsync(async db =>
        {
            Assert.Empty(await db.ProjectMemoryNotes.ToListAsync());
            return 0;
        });
    }

    [Fact]
    public async Task DisabledFeatureWrongTenantAndSecretsCannotCreateLessons()
    {
        using var rig = new DiagnosticsRig();
        await SeedRecovery(rig, failure: "ghp_abcdefghijklmnopqrstuvwxyz0123456789");
        await Suggest(rig);
        await Suggest(rig, Guid.NewGuid());
        rig.Services.GetRequiredService<IOptions<ProjectMemoryOptions>>().Value.SuggestionsEnabled =
            false;
        await Suggest(rig);
        await rig.DbAsync(async db =>
        {
            Assert.Empty(await db.ProjectMemoryNotes.ToListAsync());
            return 0;
        });
    }

    [Fact]
    public async Task DailySuggestionLimitIsSharedAcrossScopesAndDistinctFailures()
    {
        using var rig = new DiagnosticsRig();
        await SeedRecovery(rig);
        rig
            .Services.GetRequiredService<IOptions<ProjectMemoryOptions>>()
            .Value.MaxSuggestionsPerDay = 1;
        await Suggest(rig);
        await rig.DbAsync(async db =>
        {
            var a = await db.RepairAttempts.SingleAsync();
            db.Entry(a).Property(x => x.FailureSignature).CurrentValue = new string('b', 64);
            await db.SaveChangesAsync();
            return 0;
        });
        await Suggest(rig);
        await rig.DbAsync(async db =>
        {
            Assert.Single(await db.ProjectMemoryNotes.ToListAsync());
            return 0;
        });
    }
}
