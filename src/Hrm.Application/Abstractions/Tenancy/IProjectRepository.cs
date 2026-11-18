using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>Truy cập project/thành viên của tenant hiện tại (mọi truy vấn đã bị lọc theo <see cref="ITenantContext"/>).</summary>
public interface IProjectRepository
{
    Task<Project?> GetAsync(Guid projectId, CancellationToken ct);

    /// <summary>Project mặc định của tenant hiện tại (nơi nhận request không chỉ định projectId).</summary>
    Task<Project?> GetDefaultAsync(CancellationToken ct);

    Task<IReadOnlyList<Project>> ListAsync(CancellationToken ct);

    Task<bool> NameExistsAsync(string name, Guid? excludeProjectId, CancellationToken ct);

    /// <summary>Thêm project cùng owner đầu tiên trong một lần lưu.</summary>
    Task AddAsync(Project project, ProjectMember? firstOwner, CancellationToken ct);

    Task UpdateAsync(Project project, CancellationToken ct);

    Task<ProjectMember?> GetMemberAsync(Guid projectId, string subjectId, CancellationToken ct);

    Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct);

    /// <summary>Mọi tư cách thành viên của chủ thể trong tenant hiện tại.</summary>
    Task<IReadOnlyList<ProjectMember>> ListMembershipsAsync(string subjectId, CancellationToken ct);

    Task UpsertMemberAsync(
        Guid projectId,
        string subjectId,
        ProjectRole role,
        CancellationToken ct
    );

    Task<bool> RemoveMemberAsync(Guid projectId, string subjectId, CancellationToken ct);

    Task<int> CountOwnersAsync(Guid projectId, CancellationToken ct);
}

/// <summary>Đảm bảo tenant (và project mặc định của nó) tồn tại. Idempotent, an toàn khi chạy song song.</summary>
public interface ITenantProvisioner
{
    Task EnsureAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>
/// Truy vấn work request theo phạm vi project/tenant (danh sách, đếm cho quota). Tách khỏi <see cref="IWorkRepository"/>
/// để không phá các implementation/fake sẵn có. Mọi truy vấn đều đã bị lọc theo tenant của <see cref="ITenantContext"/>.
/// </summary>
public interface IWorkRequestQueries
{
    Task<IReadOnlyList<WorkRequest>> ListCursorAsync(
        IReadOnlyCollection<Guid> projects,
        WorkRequestStatus? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException("Cursor queries unavailable.");

    /// <summary>Danh sách phân trang giới hạn trong các project cho trước (null = cả tenant).</summary>
    Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
        IReadOnlyCollection<Guid>? projectIds,
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    );

    /// <summary>ProjectId của một work request trong tenant hiện tại; null nếu không tồn tại/khác tenant.</summary>
    Task<Guid?> GetProjectIdAsync(Guid workRequestId, CancellationToken ct);

    /// <summary>Số run đang chạy (Running/Cancelling) có UpdatedUtc không cũ hơn mốc; <paramref name="projectId"/> null = cả tenant.</summary>
    Task<int> CountRunningAsync(Guid? projectId, DateTime notOlderThanUtc, CancellationToken ct);

    Task<int> CountQueuedAsync(Guid? projectId, CancellationToken ct);

    Task<int> CountCreatedSinceAsync(Guid projectId, DateTime sinceUtc, CancellationToken ct);
}
