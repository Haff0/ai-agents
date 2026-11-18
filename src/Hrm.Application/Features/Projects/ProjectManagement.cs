using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Features.Projects;

public sealed record ProjectDto(
    Guid Id,
    Guid TenantId,
    string Name,
    string? RepoUrl,
    string DefaultBranch,
    bool IsDefault,
    ProjectRole? Role,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    ProjectSettings? Settings = null,
    EffectiveProjectSettings? EffectiveSettings = null
);

public sealed record ProjectMemberDto(string SubjectId, ProjectRole Role, DateTime AddedUtc);

public enum ProjectOutcome
{
    Ok,
    Created,
    NotFound,
    Forbidden,
    Conflict,
    Invalid,
}

public sealed record ProjectResult<T>(
    ProjectOutcome Outcome,
    T? Value = default,
    string? Error = null,
    IReadOnlyList<string>? Errors = null
)
{
    public static ProjectResult<T> Ok(T value) => new(ProjectOutcome.Ok, value);

    public static ProjectResult<T> Created(T value) => new(ProjectOutcome.Created, value);

    public static ProjectResult<T> NotFound() => new(ProjectOutcome.NotFound);

    public static ProjectResult<T> Forbidden(string error) =>
        new(ProjectOutcome.Forbidden, Error: error);

    public static ProjectResult<T> Conflict(string error) =>
        new(ProjectOutcome.Conflict, Error: error);

    public static ProjectResult<T> Invalid(params string[] errors) =>
        new(ProjectOutcome.Invalid, Error: errors.FirstOrDefault(), Errors: errors);

    public bool IsSuccess => Outcome is ProjectOutcome.Ok or ProjectOutcome.Created;
}

public sealed record ProjectInput(
    string? Name,
    string? RepoUrl,
    string? DefaultBranch,
    ProjectSettings? Settings = null
);

public static class ProjectValidation
{
    public static readonly Regex BranchRegex = new(
        @"^(?!-)(?!.*\.\.)[A-Za-z0-9._/-]{1,200}$",
        RegexOptions.Compiled
    );

    /// <summary>Kiểm tra đầu vào project; trả danh sách lỗi (rỗng = hợp lệ).</summary>
    public static List<string> Validate(ProjectInput input)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(input.Name))
            errors.Add("Name is required.");
        else if (input.Name.Trim().Length > Project.MaxNameLength)
            errors.Add($"Name must be at most {Project.MaxNameLength} characters.");

        if (!string.IsNullOrWhiteSpace(input.RepoUrl))
        {
            var url = input.RepoUrl.Trim();
            if (url.Length > 2000)
                errors.Add("RepoUrl must be at most 2000 characters.");
            else if (url.StartsWith('-') || !Uri.TryCreate(url, UriKind.Absolute, out _))
                errors.Add("RepoUrl must be an absolute URL.");
        }

        if (
            !string.IsNullOrWhiteSpace(input.DefaultBranch)
            && !BranchRegex.IsMatch(input.DefaultBranch.Trim())
        )
            errors.Add("DefaultBranch contains invalid characters.");

        return errors;
    }
}

/// <summary>Quản lý project và thành viên. Mọi thao tác kiểm tra vai trò của người gọi (ITenantContext) trên project đích.</summary>
public sealed class ProjectManagement
{
    private readonly IProjectRepository _projects;
    private readonly IProjectAccess _access;
    private readonly ITenantContext _tenant;
    private readonly ProjectSettingsService _settings;
    private readonly IAuditLog? _audit;

    /// <param name="audit">
    /// Nhật ký kiểm toán (plan 025). Repository dự án tự lưu (kể cả lười tạo tenant) nên dòng audit được ghi ngay SAU khi
    /// thao tác thành công, không stage trước: không bao giờ có dòng audit cho thao tác đã thất bại.
    /// </param>
    public ProjectManagement(
        IProjectRepository projects,
        IProjectAccess access,
        ITenantContext tenant,
        ProjectSettingsService settings,
        IAuditLog? audit = null
    )
    {
        _projects = projects;
        _access = access;
        _tenant = tenant;
        _settings = settings;
        _audit = audit;
    }

    private Task AuditAsync(
        string action,
        string targetType,
        string targetId,
        Guid? tenantId,
        Dictionary<string, object?> metadata,
        CancellationToken ct
    ) =>
        _audit is null
            ? Task.CompletedTask
            : _audit.RecordAsync(
                new AuditRecord(
                    action,
                    targetType,
                    targetId,
                    Metadata: metadata,
                    TenantId: tenantId
                ),
                ct
            );

    public async Task<ProjectResult<IReadOnlyList<ProjectDto>>> ListAsync(CancellationToken ct)
    {
        var all = await _projects.ListAsync(ct);
        var roles = await _access.GetRolesAsync(all, ct);
        IReadOnlyList<ProjectDto> dtos = all.Where(p => roles.ContainsKey(p.Id))
            .Select(p => ToDto(p, roles[p.Id], includeSettings: false))
            .ToList();
        return ProjectResult<IReadOnlyList<ProjectDto>>.Ok(dtos);
    }

    public async Task<ProjectResult<ProjectDto>> GetAsync(Guid projectId, CancellationToken ct)
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.Read, ct);
        return access.IsAllowed
            ? ProjectResult<ProjectDto>.Ok(
                ToDto(access.Project!, access.Role, includeSettings: true)
            )
            : Denied<ProjectDto>(access);
    }

    public async Task<ProjectResult<ProjectDto>> CreateAsync(
        ProjectInput input,
        CancellationToken ct
    )
    {
        if (_tenant.TenantId is not { } tenantId || _tenant.IsSystem)
            return ProjectResult<ProjectDto>.Forbidden("No tenant is associated with the caller.");
        if (string.IsNullOrWhiteSpace(_tenant.SubjectId))
            return ProjectResult<ProjectDto>.Invalid(
                "The API key has no name, so it cannot own a project."
            );

        var errors = ProjectValidation.Validate(input);
        string? settingsJson = null;
        if (input.Settings is not null)
        {
            var settingsErrors = _settings.Validate(input.Settings);
            errors.AddRange(settingsErrors);
            if (settingsErrors.Count == 0)
                settingsJson = ProjectSettingsCodec.Serialize(input.Settings);
        }
        if (errors.Count > 0)
            return ProjectResult<ProjectDto>.Invalid(errors.ToArray());

        if (await _projects.NameExistsAsync(input.Name!, null, ct))
            return ProjectResult<ProjectDto>.Conflict(
                $"A project named '{input.Name!.Trim()}' already exists."
            );

        var project = Project.Create(
            Guid.NewGuid(),
            tenantId,
            input.Name!,
            input.RepoUrl,
            input.DefaultBranch,
            settingsJson
        );
        var owner = ProjectMember.Create(
            project.Id,
            tenantId,
            _tenant.SubjectId!,
            ProjectRole.Owner
        );
        try
        {
            await _projects.AddAsync(project, owner, ct);
        }
        catch (ProjectConflictException ex)
        {
            return ProjectResult<ProjectDto>.Conflict(ex.Message);
        }

        await AuditAsync(
            AuditActions.ProjectCreate,
            AuditTargetTypes.Project,
            project.Id.ToString("D"),
            tenantId,
            new Dictionary<string, object?>
            {
                ["hasSettings"] = settingsJson is not null,
                ["ownerId"] = owner.SubjectId,
            },
            ct
        );
        return ProjectResult<ProjectDto>.Created(
            ToDto(project, ProjectRole.Owner, includeSettings: true)
        );
    }

    public async Task<ProjectResult<ProjectDto>> UpdateAsync(
        Guid projectId,
        ProjectInput input,
        CancellationToken ct
    )
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.Configure, ct);
        if (!access.IsAllowed)
            return Denied<ProjectDto>(access);
        var project = access.Project!;

        var errors = ProjectValidation.Validate(input);
        string? settingsJson = project.SettingsJson;
        var replaceSettings = false;
        if (input.Settings is not null)
        {
            var settingsErrors = _settings.Validate(input.Settings);
            errors.AddRange(settingsErrors);
            if (settingsErrors.Count == 0)
            {
                settingsJson = ProjectSettingsCodec.Serialize(input.Settings);
                replaceSettings = true;
            }
        }
        if (errors.Count > 0)
            return ProjectResult<ProjectDto>.Invalid(errors.ToArray());

        if (await _projects.NameExistsAsync(input.Name!, project.Id, ct))
            return ProjectResult<ProjectDto>.Conflict(
                $"A project named '{input.Name!.Trim()}' already exists."
            );

        project.Update(input.Name!, input.RepoUrl, input.DefaultBranch);
        if (replaceSettings)
            project.ReplaceSettings(settingsJson);
        try
        {
            await _projects.UpdateAsync(project, ct);
        }
        catch (ProjectConflictException ex)
        {
            return ProjectResult<ProjectDto>.Conflict(ex.Message);
        }

        // Chỉ ghi cờ thay đổi, không ghi giá trị: RepoUrl/cấu hình có thể chứa thông tin nhạy cảm.
        await AuditAsync(
            AuditActions.ProjectUpdate,
            AuditTargetTypes.Project,
            project.Id.ToString("D"),
            project.TenantId,
            new Dictionary<string, object?> { ["settingsReplaced"] = replaceSettings },
            ct
        );
        return ProjectResult<ProjectDto>.Ok(ToDto(project, access.Role, includeSettings: true));
    }

    public async Task<ProjectResult<IReadOnlyList<ProjectMemberDto>>> ListMembersAsync(
        Guid projectId,
        CancellationToken ct
    )
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!access.IsAllowed)
            return Denied<IReadOnlyList<ProjectMemberDto>>(access);

        var members = await _projects.ListMembersAsync(projectId, ct);
        IReadOnlyList<ProjectMemberDto> dtos = members
            .Select(m => new ProjectMemberDto(m.SubjectId, m.Role, m.AddedUtc))
            .ToList();
        return ProjectResult<IReadOnlyList<ProjectMemberDto>>.Ok(dtos);
    }

    public async Task<ProjectResult<ProjectMemberDto>> UpsertMemberAsync(
        Guid projectId,
        string? subjectId,
        ProjectRole role,
        CancellationToken ct
    )
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.ManageMembers, ct);
        if (!access.IsAllowed)
            return Denied<ProjectMemberDto>(access);

        if (string.IsNullOrWhiteSpace(subjectId))
            return ProjectResult<ProjectMemberDto>.Invalid("SubjectId is required.");
        subjectId = subjectId.Trim();
        if (subjectId.Length > ProjectMember.MaxSubjectLength)
            return ProjectResult<ProjectMemberDto>.Invalid(
                $"SubjectId must be at most {ProjectMember.MaxSubjectLength} characters."
            );
        if (!Enum.IsDefined(role))
            return ProjectResult<ProjectMemberDto>.Invalid(
                "Role must be Viewer, Maintainer or Owner."
            );

        var existing = await _projects.GetMemberAsync(projectId, subjectId, ct);
        if (
            existing is { Role: ProjectRole.Owner }
            && role != ProjectRole.Owner
            && await _projects.CountOwnersAsync(projectId, ct) <= 1
        )
            return ProjectResult<ProjectMemberDto>.Conflict(
                "A project must keep at least one owner."
            );

        await _projects.UpsertMemberAsync(projectId, subjectId, role, ct);
        await AuditAsync(
            AuditActions.ProjectMemberUpsert,
            AuditTargetTypes.Project,
            projectId.ToString("D"),
            access.Project!.TenantId,
            new Dictionary<string, object?>
            {
                ["subjectId"] = subjectId,
                ["role"] = role,
                ["previousRole"] = existing?.Role,
            },
            ct
        );
        var saved = await _projects.GetMemberAsync(projectId, subjectId, ct);
        return ProjectResult<ProjectMemberDto>.Ok(
            new ProjectMemberDto(subjectId, role, saved?.AddedUtc ?? DateTime.UtcNow)
        );
    }

    public async Task<ProjectResult<bool>> RemoveMemberAsync(
        Guid projectId,
        string subjectId,
        CancellationToken ct
    )
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.ManageMembers, ct);
        if (!access.IsAllowed)
            return Denied<bool>(access);

        var existing = await _projects.GetMemberAsync(projectId, subjectId, ct);
        if (existing is null)
            return ProjectResult<bool>.NotFound();
        if (
            existing.Role == ProjectRole.Owner
            && await _projects.CountOwnersAsync(projectId, ct) <= 1
        )
            return ProjectResult<bool>.Conflict("A project must keep at least one owner.");

        await _projects.RemoveMemberAsync(projectId, subjectId, ct);
        await AuditAsync(
            AuditActions.ProjectMemberRemove,
            AuditTargetTypes.Project,
            projectId.ToString("D"),
            access.Project!.TenantId,
            new Dictionary<string, object?>
            {
                ["subjectId"] = subjectId,
                ["previousRole"] = existing.Role,
            },
            ct
        );
        return ProjectResult<bool>.Ok(true);
    }

    private static ProjectResult<T> Denied<T>(ProjectAccessResult access) =>
        access.Outcome == ProjectAccessOutcome.Forbidden
            ? ProjectResult<T>.Forbidden("Your role on this project does not allow this action.")
            : ProjectResult<T>.NotFound();

    private ProjectDto ToDto(Project p, ProjectRole? role, bool includeSettings)
    {
        ProjectSettings? settings = null;
        EffectiveProjectSettings? effective = null;
        if (includeSettings)
        {
            var resolved = _settings.TryResolve(p.SettingsJson);
            settings = resolved.Settings;
            effective = resolved.Effective;
        }
        return new ProjectDto(
            p.Id,
            p.TenantId,
            p.Name,
            p.RepoUrl,
            p.DefaultBranch,
            p.IsDefault,
            role,
            p.CreatedUtc,
            p.UpdatedUtc,
            settings,
            effective
        );
    }
}
