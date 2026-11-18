using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Audit;

/// <summary>Cố sửa hoặc xoá một dòng audit đã ghi. Là lỗi lập trình: nhật ký audit chỉ-thêm (plan 025).</summary>
public sealed class AuditImmutableException : InvalidOperationException
{
    public AuditImmutableException(Guid entryId, EntityState state)
        : base(
            $"Audit entries are append-only: refusing to {(state == EntityState.Deleted ? "delete" : "modify")} entry {entryId}."
        )
    { }
}
