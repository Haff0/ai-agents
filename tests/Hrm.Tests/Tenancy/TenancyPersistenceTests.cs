using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Tenancy;

public class TenancyPersistenceTests
{
    internal static AppDbContext NewDb(string name, ITenantContext? tenant = null) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options, tenant);

    internal static AmbientTenantContext TenantCtx(
        Guid tenantId,
        string subject = "s",
        params string[] scopes
    )
    {
        var c = new AmbientTenantContext();
        c.SetTenant(tenantId, subject, scopes);
        return c;
    }

    [Fact]
    public async Task TenantProjectAndMembers_RoundTrip()
    {
        var name = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var ctx = TenantCtx(tenantId, "alice");

        using (var db = NewDb(name, ctx))
        {
            db.Tenants.Add(Tenant.Create(tenantId, "Acme"));
            db.Projects.Add(
                Project.Create(
                    projectId,
                    tenantId,
                    "Billing",
                    "https://r",
                    "develop",
                    "{\"schemaVersion\":1}"
                )
            );
            db.ProjectMembers.Add(
                ProjectMember.Create(projectId, tenantId, "alice", ProjectRole.Owner)
            );
            await db.SaveChangesAsync();
        }

        using (var db = NewDb(name, ctx))
        {
            var p = await db.Projects.SingleAsync();
            Assert.Equal("Billing", p.Name);
            Assert.Equal("develop", p.DefaultBranch);
            Assert.Equal("{\"schemaVersion\":1}", p.SettingsJson);
            var m = await db.ProjectMembers.SingleAsync();
            Assert.Equal(ProjectRole.Owner, m.Role);
            Assert.Equal("Acme", (await db.Tenants.SingleAsync()).Name);
        }
    }

    [Fact]
    public async Task WorkRequest_PersistsTenantAndProject()
    {
        var name = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var id = Guid.NewGuid();
        var ctx = TenantCtx(tenantId);

        using (var db = NewDb(name, ctx))
            await new WorkRepository(db).AddAsync(
                new WorkRequest(id, tenantId, projectId, "t", "d", null, null, null),
                default
            );

        using (var db = NewDb(name, ctx))
        {
            var w = await new WorkRepository(db).GetAsync(id, default);
            Assert.NotNull(w);
            Assert.Equal(tenantId, w!.TenantId);
            Assert.Equal(projectId, w.ProjectId);
        }
    }

    [Fact]
    public void Model_HasTenantFiltersAndIndexes()
    {
        using var db = NewDb(Guid.NewGuid().ToString());
        foreach (
            var t in new[]
            {
                typeof(WorkRequest),
                typeof(AgentRun),
                typeof(Project),
                typeof(ProjectMember),
                typeof(Tenant),
            }
        )
            Assert.NotNull(db.Model.FindEntityType(t)!.GetQueryFilter());

        var wr = db.Model.FindEntityType(typeof(WorkRequest))!;
        Assert.Contains(
            wr.GetIndexes(),
            i =>
                i.IsUnique
                && i.Properties.Select(p => p.Name)
                    .SequenceEqual(
                        new[] { nameof(WorkRequest.TenantId), nameof(WorkRequest.IdempotencyKey) }
                    )
        );
        Assert.DoesNotContain(
            wr.GetIndexes(),
            i =>
                i.IsUnique
                && i.Properties.Select(p => p.Name)
                    .SequenceEqual(new[] { nameof(WorkRequest.IdempotencyKey) })
        );
        Assert.Equal(
            DefaultIds.ProjectId,
            wr.FindProperty(nameof(WorkRequest.ProjectId))!.GetDefaultValue()
        );
        Assert.Equal(
            DefaultIds.TenantId,
            wr.FindProperty(nameof(WorkRequest.TenantId))!.GetDefaultValue()
        );
        Assert.Equal(
            DefaultIds.TenantId,
            db.Model.FindEntityType(typeof(AgentRun))!
                .FindProperty(nameof(AgentRun.TenantId))!
                .GetDefaultValue()
        );
    }

    [Fact]
    public async Task TenantProvisioner_CreatesTenantAndDefaultProject_Idempotently()
    {
        var name = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var ctx = TenantCtx(tenantId);
        var cache = new TenantProvisioningCache();

        using (var db = NewDb(name, ctx))
        {
            var sut = new TenantProvisioner(db, cache);
            await sut.EnsureAsync(tenantId, default);
            await sut.EnsureAsync(tenantId, default);
        }

        // Cache mới (tiến trình khác) vẫn không tạo trùng.
        using (var db = NewDb(name, ctx))
            await new TenantProvisioner(db, new TenantProvisioningCache()).EnsureAsync(
                tenantId,
                default
            );

        using (var db = NewDb(name, ctx))
        {
            Assert.Single(await db.Tenants.ToListAsync());
            var p = Assert.Single(await db.Projects.ToListAsync());
            Assert.True(p.IsDefault);
            Assert.Equal(DefaultIds.ProjectIdFor(tenantId), p.Id);
            Assert.Equal(tenantId, p.TenantId);
        }
    }

    [Fact]
    public async Task TenantProvisioner_DefaultTenantUsesWellKnownIds()
    {
        var name = Guid.NewGuid().ToString();
        var ctx = TenantCtx(DefaultIds.TenantId);
        using (var db = NewDb(name, ctx))
            await new TenantProvisioner(db, new TenantProvisioningCache()).EnsureAsync(
                DefaultIds.TenantId,
                default
            );

        using (var db = NewDb(name, ctx))
        {
            Assert.Equal(DefaultIds.TenantName, (await db.Tenants.SingleAsync()).Name);
            Assert.Equal(DefaultIds.ProjectId, (await db.Projects.SingleAsync()).Id);
        }
    }
}
