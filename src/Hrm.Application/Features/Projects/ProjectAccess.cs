using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Projects;

public enum ProjectAccessOutcome
{
    Allowed,

    /// <summary>Project không tồn tại, khác tenant, hoặc người gọi hoàn toàn không có vai trò (không lộ sự tồn tại).</summary>
    NotFound,

    /// <summary>Có vai trò nhưng không đủ quyền cho hành động.</summary>
    Forbidden,
}

public sealed record ProjectAccessResult(
    ProjectAccessOutcome Outcome,
    Project? Project,
    ProjectRole? Role
)
{
    public bool IsAllowed => Outcome == ProjectAccessOutcome.Allowed;
}

/// <summary>Quyết định vai trò hiệu lực của người gọi trên project (thành viên tường minh, hoặc quyền ngầm trên project mặc định).</summary>
public interface IProjectAccess
{
    Task<ProjectAccessResult> CheckAsync(
        Guid projectId,
        ProjectPermission permission,
        CancellationToken ct
    );

    /// <summary>Vai trò hiệu lực của người gọi trên từng project (chỉ gồm project có vai trò).</summary>
    Task<IReadOnlyDictionary<Guid, ProjectRole>> GetRolesAsync(
        IReadOnlyCollection<Project> projects,
        CancellationToken ct
    );

    /// <summary>Các project mà người gọi có quyền <paramref name="permission"/>.</summary>
    Task<IReadOnlyList<Guid>> GetAccessibleProjectIdsAsync(
        ProjectPermission permission,
        CancellationToken ct
    );
}

public sealed class ProjectAccess : IProjectAccess
{
    private readonly IProjectRepository _projects;
    private readonly ITenantContext _tenant;
    private readonly TenancyOptions _options;

    public ProjectAccess(
        IProjectRepository projects,
        ITenantContext tenant,
        IOptions<TenancyOptions> options
    )
    {
        _projects = projects;
        _tenant = tenant;
        _options = options.Value;
    }

    public async Task<ProjectAccessResult> CheckAsync(
        Guid projectId,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var project = await _projects.GetAsync(projectId, ct);
        if (project is null)
            return new ProjectAccessResult(ProjectAccessOutcome.NotFound, null, null);

        var roles = await GetRolesAsync(new[] { project }, ct);
        if (!roles.TryGetValue(project.Id, out var role))
            return new ProjectAccessResult(ProjectAccessOutcome.NotFound, null, null);

        return role.Allows(permission)
            ? new ProjectAccessResult(ProjectAccessOutcome.Allowed, project, role)
            : new ProjectAccessResult(ProjectAccessOutcome.Forbidden, project, role);
    }

    public async Task<IReadOnlyDictionary<Guid, ProjectRole>> GetRolesAsync(
        IReadOnlyCollection<Project> projects,
        CancellationToken ct
    )
    {
        var result = new Dictionary<Guid, ProjectRole>();
        if (projects.Count == 0)
            return result;

        if (_tenant.IsSystem)
        {
            foreach (var p in projects)
                result[p.Id] = ProjectRole.Owner;
            return result;
        }
        if (_tenant.TenantId is not { } tenantId)
            return result;

        var members = new Dictionary<Guid, ProjectRole>();
        var subject = _tenant.SubjectId;
        if (!string.IsNullOrWhiteSpace(subject))
        {
            foreach (var m in await _projects.ListMembershipsAsync(subject, ct))
                members[m.ProjectId] = m.Role;
        }

        foreach (var p in projects)
        {
            if (p.TenantId != tenantId)
                continue; // phòng thủ lớp hai: filter đáng lẽ đã loại
            if (members.TryGetValue(p.Id, out var role))
                result[p.Id] = role;
            else if (ImplicitRole(p) is { } implicitRole)
                result[p.Id] = implicitRole;
        }
        return result;
    }

    public async Task<IReadOnlyList<Guid>> GetAccessibleProjectIdsAsync(
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var projects = await _projects.ListAsync(ct);
        var roles = await GetRolesAsync(projects, ct);
        return projects
            .Where(p => roles.TryGetValue(p.Id, out var r) && r.Allows(permission))
            .Select(p => p.Id)
            .ToList();
    }

    /// <summary>
    /// Giai đoạn chuyển tiếp: client chưa được thêm làm thành viên vẫn dùng được project mặc định theo scope API key
    /// (work:write → maintainer, work:read → viewer). Chỉ áp cho project mặc định; tắt bằng Tenancy:ImplicitDefaultProjectAccess.
    /// </summary>
    private ProjectRole? ImplicitRole(Project project)
    {
        if (!_options.ImplicitDefaultProjectAccess || !project.IsDefault)
            return null;
        if (_tenant.Scopes.Contains(ApiScopes.WorkWrite))
            return ProjectRole.Maintainer;
        if (_tenant.Scopes.Contains(ApiScopes.WorkRead))
            return ProjectRole.Viewer;
        return null;
    }
}
