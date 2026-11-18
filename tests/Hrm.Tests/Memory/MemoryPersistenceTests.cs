using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Memory;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Tests.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Memory;

public sealed class MemoryPersistenceTests
{
    [Fact]
    public async Task ConcurrentApprovalCannotApproveChangedText()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        var note = MemoryContextTests.Note(rig, "build old", false);
        await rig.DbAsync(async db =>
        {
            db.ProjectMemoryNotes.Add(note);
            await db.SaveChangesAsync();
            return 0;
        });
        using var a = rig.Scope(rig.Context.TenantId);
        using var b = rig.Scope(rig.Context.TenantId);
        var first = a.ServiceProvider.GetRequiredService<IProjectMemoryRepository>();
        var second = b.ServiceProvider.GetRequiredService<IProjectMemoryRepository>();
        var stale = (await first.GetAsync(note.ProjectId, note.Id, default))!;
        var current = (await second.GetAsync(note.ProjectId, note.Id, default))!;
        current.Edit("build new");
        await second.SaveAsync(default);
        stale.Approve("owner");
        await Assert.ThrowsAsync<MemoryConflictException>(() => first.SaveAsync(default));
        await rig.DbAsync(async db =>
        {
            Assert.Equal("pending", (await db.ProjectMemoryNotes.SingleAsync()).Status);
            return 0;
        });
    }

    [Fact]
    public async Task ReadFilterAndWriteGuardIsolateTenants()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        await rig.DbAsync(async db =>
        {
            db.ProjectMemoryNotes.Add(MemoryContextTests.Note(rig, "build"));
            await db.SaveChangesAsync();
            return 0;
        });
        using var wrong = rig.Scope(Guid.NewGuid());
        var db = wrong.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.ProjectMemoryNotes.ToListAsync());
        db.ProjectMemoryNotes.Add(MemoryContextTests.Note(rig, "cross tenant"));
        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task RepositoryEnforcesProjectCapacityAndDurableFingerprint()
    {
        using var rig = new DiagnosticsRig();
        await rig.SeedAsync();
        rig.Services.GetRequiredService<IOptions<ProjectMemoryOptions>>().Value.MaxNotesPerProject =
            1;
        using var scope = rig.Scope(rig.Context.TenantId);
        var repo = scope.ServiceProvider.GetRequiredService<IProjectMemoryRepository>();
        Assert.True(await repo.AddAsync(MemoryContextTests.Note(rig, "first"), default));
        Assert.False(await repo.AddAsync(MemoryContextTests.Note(rig, "second"), default));
    }

    [Fact]
    public void RelationalModelContainsIsolationConcurrencyAndNoRunCascade()
    {
        using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql("Host=unused;Database=unused")
                .Options
        );
        var entity = db.Model.FindEntityType(typeof(ProjectMemoryNote))!;
        Assert.True(entity.FindProperty("Revision")!.IsConcurrencyToken);
        Assert.NotNull(entity.GetQueryFilter());
        var fk = Assert.Single(entity.GetForeignKeys());
        Assert.Equal("Project", fk.PrincipalEntityType.ClrType.Name);
        Assert.Equal(new[] { "TenantId", "ProjectId" }, fk.Properties.Select(x => x.Name));
        Assert.Contains(
            entity.GetIndexes(),
            x =>
                x.IsUnique
                && x.Properties.Select(p => p.Name)
                    .SequenceEqual(new[] { "TenantId", "ProjectId", "Fingerprint" })
        );
        Assert.Contains(
            "ALTER TABLE \"ProjectMemoryNotes\" FORCE ROW LEVEL SECURITY",
            RowLevelSecuritySql.EnableScript()
        );
    }
}
