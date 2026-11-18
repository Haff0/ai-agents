using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Tests.Tenancy;

public class TenancyDomainTests
{
    [Fact]
    public void LegacyWorkRequestConstructors_BelongToDefaultTenantAndProject()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        Assert.Equal(DefaultIds.TenantId, w.TenantId);
        Assert.Equal(DefaultIds.ProjectId, w.ProjectId);

        var w2 = new WorkRequest(Guid.NewGuid(), "t", "d", "https://r", "main", "implement", "key");
        Assert.Equal(DefaultIds.TenantId, w2.TenantId);
        Assert.Equal(DefaultIds.ProjectId, w2.ProjectId);
        Assert.Equal("key", w2.IdempotencyKey);
    }

    [Fact]
    public void WorkRequest_RequiresTenantAndProject()
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var w = new WorkRequest(Guid.NewGuid(), tenant, project, "t", "d", null, null, null);
        Assert.Equal(tenant, w.TenantId);
        Assert.Equal(project, w.ProjectId);

        Assert.Throws<ArgumentException>(() =>
            new WorkRequest(Guid.NewGuid(), Guid.Empty, project, "t", "d", null, null, null)
        );
        Assert.Throws<ArgumentException>(() =>
            new WorkRequest(Guid.NewGuid(), tenant, Guid.Empty, "t", "d", null, null, null)
        );
    }

    [Fact]
    public void AgentRun_CarriesTenant()
    {
        var tenant = Guid.NewGuid();
        Assert.Equal(
            tenant,
            AgentRun.Start(Guid.NewGuid(), "claude", "m", "T2", tenantId: tenant).TenantId
        );
        Assert.Equal(
            DefaultIds.TenantId,
            AgentRun.Start(Guid.NewGuid(), "claude", "m", "T2").TenantId
        );
    }

    [Fact]
    public void DefaultProjectId_IsDeterministicAndPerTenant()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.Equal(DefaultIds.ProjectIdFor(a), DefaultIds.ProjectIdFor(a));
        Assert.NotEqual(DefaultIds.ProjectIdFor(a), DefaultIds.ProjectIdFor(b));
        Assert.Equal(DefaultIds.ProjectId, DefaultIds.ProjectIdFor(DefaultIds.TenantId));
        Assert.NotEqual(Guid.Empty, DefaultIds.ProjectIdFor(a));
    }

    [Fact]
    public void Project_ValidatesAndNormalizes()
    {
        var p = Project.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "  Billing  ",
            "  https://r  ",
            "  ",
            "  "
        );
        Assert.Equal("Billing", p.Name);
        Assert.Equal("https://r", p.RepoUrl);
        Assert.Equal("main", p.DefaultBranch);
        Assert.Null(p.SettingsJson);
        Assert.False(p.IsDefault);

        Assert.Throws<ArgumentException>(() => Project.Create(Guid.NewGuid(), Guid.NewGuid(), " "));
        Assert.Throws<ArgumentException>(() =>
            Project.Create(Guid.NewGuid(), Guid.NewGuid(), new string('x', 201))
        );
        Assert.Throws<ArgumentException>(() => Project.Create(Guid.Empty, Guid.NewGuid(), "n"));
        Assert.Throws<ArgumentException>(() => Project.Create(Guid.NewGuid(), Guid.Empty, "n"));

        p.Update("Billing 2", null, "develop");
        Assert.Equal("Billing 2", p.Name);
        Assert.Null(p.RepoUrl);
        Assert.Equal("develop", p.DefaultBranch);

        p.ReplaceSettings("{\"schemaVersion\":1}");
        Assert.Equal("{\"schemaVersion\":1}", p.SettingsJson);
    }

    [Fact]
    public void ProjectMember_Validates()
    {
        var m = ProjectMember.Create(Guid.NewGuid(), Guid.NewGuid(), " alice ", ProjectRole.Viewer);
        Assert.Equal("alice", m.SubjectId);
        m.ChangeRole(ProjectRole.Owner);
        Assert.Equal(ProjectRole.Owner, m.Role);

        Assert.Throws<ArgumentException>(() =>
            ProjectMember.Create(Guid.NewGuid(), Guid.NewGuid(), " ", ProjectRole.Viewer)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProjectMember.Create(Guid.NewGuid(), Guid.NewGuid(), "a", (ProjectRole)99)
        );
    }

    [Theory]
    [InlineData(ProjectRole.Viewer, ProjectPermission.Read, true)]
    [InlineData(ProjectRole.Viewer, ProjectPermission.Run, false)]
    [InlineData(ProjectRole.Viewer, ProjectPermission.Configure, false)]
    [InlineData(ProjectRole.Viewer, ProjectPermission.ManageMembers, false)]
    [InlineData(ProjectRole.Maintainer, ProjectPermission.Read, true)]
    [InlineData(ProjectRole.Maintainer, ProjectPermission.Run, true)]
    [InlineData(ProjectRole.Maintainer, ProjectPermission.Configure, false)]
    [InlineData(ProjectRole.Maintainer, ProjectPermission.ManageMembers, false)]
    [InlineData(ProjectRole.Owner, ProjectPermission.Read, true)]
    [InlineData(ProjectRole.Owner, ProjectPermission.Run, true)]
    [InlineData(ProjectRole.Owner, ProjectPermission.Configure, true)]
    [InlineData(ProjectRole.Owner, ProjectPermission.ManageMembers, true)]
    public void RoleMatrix(ProjectRole role, ProjectPermission permission, bool expected) =>
        Assert.Equal(expected, role.Allows(permission));
}
