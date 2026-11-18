namespace Hrm.Domain.Tenancy;

/// <summary>Thực thể thuộc đúng một tenant. Tầng persistence tự lọc và chặn ghi chéo tenant dựa trên interface này.</summary>
public interface ITenantScoped
{
    Guid TenantId { get; }
}
