namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>Project không tồn tại trong tenant hiện tại (hoặc khác tenant: hai trường hợp không phân biệt được từ bên ngoài).</summary>
public sealed class ProjectNotFoundException : Exception
{
    public Guid? ProjectId { get; }

    public ProjectNotFoundException(Guid? projectId)
        : base(
            projectId is null
                ? "Default project not found for the tenant."
                : $"Project {projectId} not found."
        )
    {
        ProjectId = projectId;
    }
}

/// <summary>Tên project trùng trong cùng tenant (vi phạm chỉ mục duy nhất, thường do hai yêu cầu đồng thời).</summary>
public sealed class ProjectConflictException : Exception
{
    public ProjectConflictException(string message, Exception? inner = null)
        : base(message, inner) { }
}
