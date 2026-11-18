using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Routing;

/// <summary>Lưu quyết định chọn model và kết quả thực tế của từng AgentRun để hiệu chỉnh triage.</summary>
public interface IRoutingDecisionLog
{
    Task AddAsync(RoutingDecisionLog entry, CancellationToken ct);

    Task UpdateAsync(RoutingDecisionLog entry, CancellationToken ct);

    /// <summary>Các dòng log từ <paramref name="sinceUtc"/> (nếu có), mới nhất trước, tối đa <paramref name="take"/> dòng.</summary>
    Task<IReadOnlyList<RoutingDecisionLog>> ListAsync(
        DateTime? sinceUtc,
        int take,
        CancellationToken ct
    );
}
