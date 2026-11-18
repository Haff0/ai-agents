using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Repositories;

public sealed class ProjectRepository : IProjectRepository
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly ITenantProvisioner _provisioner;

    public ProjectRepository(AppDbContext db, ITenantContext tenant, ITenantProvisioner provisioner)
    {
        _db = db;
        _tenant = tenant;
        _provisioner = provisioner;
    }

    /// <summary>Tenant của API key được tạo lười (cùng project mặc định) ở lần đầu cần tới project, không phải ở mọi request.</summary>
    private async Task EnsureTenantAsync(CancellationToken ct)
    {
        if (!_tenant.IsSystem && _tenant.TenantId is { } tenantId)
            await _provisioner.EnsureAsync(tenantId, ct);
    }

    public Task<Project?> GetAsync(Guid projectId, CancellationToken ct) =>
        _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, ct);

    public async Task<Project?> GetDefaultAsync(CancellationToken ct)
    {
        await EnsureTenantAsync(ct);
        return await _db.Projects.FirstOrDefaultAsync(x => x.IsDefault, ct);
    }

    public async Task<IReadOnlyList<Project>> ListAsync(CancellationToken ct)
    {
        await EnsureTenantAsync(ct);
        return await _db
            .Projects.AsNoTracking()
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<bool> NameExistsAsync(string name, Guid? excludeProjectId, CancellationToken ct)
    {
        var normalized = name.Trim();
        return _db.Projects.AnyAsync(
            x => x.Name == normalized && (excludeProjectId == null || x.Id != excludeProjectId),
            ct
        );
    }

    public async Task AddAsync(Project project, ProjectMember? firstOwner, CancellationToken ct)
    {
        await EnsureTenantAsync(ct);
        _db.Projects.Add(project);
        if (firstOwner is not null)
            _db.ProjectMembers.Add(firstOwner);
        await SaveProjectChangesAsync(ct);
    }

    public async Task UpdateAsync(Project project, CancellationToken ct)
    {
        if (_db.Entry(project).State == EntityState.Detached)
            _db.Projects.Update(project);
        await SaveProjectChangesAsync(ct);
    }

    private async Task SaveProjectChangesAsync(CancellationToken ct)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Chỉ mục duy nhất (TenantId, Name): hai yêu cầu cùng tên đến đồng thời.
            throw new ProjectConflictException("A project with this name already exists.", ex);
        }
    }

    public Task<ProjectMember?> GetMemberAsync(
        Guid projectId,
        string subjectId,
        CancellationToken ct
    ) =>
        _db.ProjectMembers.FirstOrDefaultAsync(
            x => x.ProjectId == projectId && x.SubjectId == subjectId,
            ct
        );

    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(
        Guid projectId,
        CancellationToken ct
    ) =>
        await _db
            .ProjectMembers.AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderBy(x => x.SubjectId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProjectMember>> ListMembershipsAsync(
        string subjectId,
        CancellationToken ct
    ) =>
        await _db
            .ProjectMembers.AsNoTracking()
            .Where(x => x.SubjectId == subjectId)
            .ToListAsync(ct);

    public async Task UpsertMemberAsync(
        Guid projectId,
        string subjectId,
        ProjectRole role,
        CancellationToken ct
    )
    {
        var member = await GetMemberAsync(projectId, subjectId, ct);
        if (member is not null)
        {
            member.ChangeRole(role);
        }
        else
        {
            var tenantId =
                await _db
                    .Projects.Where(x => x.Id == projectId)
                    .Select(x => (Guid?)x.TenantId)
                    .FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException($"Project {projectId} not found.");
            _db.ProjectMembers.Add(ProjectMember.Create(projectId, tenantId, subjectId, role));
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> RemoveMemberAsync(
        Guid projectId,
        string subjectId,
        CancellationToken ct
    )
    {
        var member = await GetMemberAsync(projectId, subjectId, ct);
        if (member is null)
            return false;
        _db.ProjectMembers.Remove(member);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public Task<int> CountOwnersAsync(Guid projectId, CancellationToken ct) =>
        _db.ProjectMembers.CountAsync(
            x => x.ProjectId == projectId && x.Role == ProjectRole.Owner,
            ct
        );
}
