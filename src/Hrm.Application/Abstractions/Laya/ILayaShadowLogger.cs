using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Laya;

namespace Hrm.Application.Abstractions.Laya;

public interface ILayaShadowLogger
{
    /// <summary>Ghi một bản ghi shadow: input triage + dự đoán Laya + dự đoán LLM (ground truth sau).</summary>
    Task LogAsync(LayaShadowLog entry, CancellationToken ct);

    /// <summary>Xuất dataset để fine-tune: join với RoutingDecisionLogs qua InputHash.</summary>
    Task<IReadOnlyList<LayaShadowLog>> ExportAsync(DateTime? sinceUtc, int take, CancellationToken ct);
}
