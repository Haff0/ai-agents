namespace Hrm.Domain.Tenancy;

/// <summary>Thành viên của project. Khoá chính (ProjectId, SubjectId); SubjectId là tên chủ thể xác thực (vd. tên API key).</summary>
public sealed class ProjectMember : ITenantScoped
{
    public const int MaxSubjectLength = 200;

    public Guid ProjectId { get; private set; }
    public Guid TenantId { get; private set; }
    public string SubjectId { get; private set; } = string.Empty;
    public ProjectRole Role { get; private set; }
    public DateTime AddedUtc { get; private set; } = DateTime.UtcNow;

    private ProjectMember() { }

    public static ProjectMember Create(
        Guid projectId,
        Guid tenantId,
        string subjectId,
        ProjectRole role
    )
    {
        if (projectId == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(projectId));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (string.IsNullOrWhiteSpace(subjectId))
            throw new ArgumentException("SubjectId is required.", nameof(subjectId));
        subjectId = subjectId.Trim();
        if (subjectId.Length > MaxSubjectLength)
            throw new ArgumentException(
                $"SubjectId must be at most {MaxSubjectLength} characters.",
                nameof(subjectId)
            );
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role));
        return new ProjectMember
        {
            ProjectId = projectId,
            TenantId = tenantId,
            SubjectId = subjectId,
            Role = role,
            AddedUtc = DateTime.UtcNow,
        };
    }

    public void ChangeRole(ProjectRole role)
    {
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role));
        Role = role;
    }
}
