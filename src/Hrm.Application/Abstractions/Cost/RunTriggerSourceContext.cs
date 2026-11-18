using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Cost;

public sealed record RunTriggerSourceIdentity(Guid WorkRequestId, Guid TenantId, string Origin);

/// <summary>Giữ provenance trong một lượt xử lý message, không lưu vào prompt hoặc cấu hình toàn cục.</summary>
public static class RunTriggerSourceContext
{
    private static readonly AsyncLocal<RunTriggerSourceIdentity?> Slot = new();

    public static RunTriggerSourceIdentity? Current => Slot.Value;

    public static string NormalizeOrigin(string? origin) =>
        RunTriggerSources.IsOrigin(origin) ? origin! : RunTriggerSources.Unknown;

    /// <summary>Context phải bao quanh awaited pipeline và được dispose cả khi lỗi hoặc huỷ.</summary>
    public static IDisposable Enter(Guid workRequestId, Guid tenantId, string? origin)
    {
        if (workRequestId == Guid.Empty || tenantId == Guid.Empty)
            throw new ArgumentException("Trigger source requires a request and tenant identity.");

        var previous = Slot.Value;
        Slot.Value = new(workRequestId, tenantId, NormalizeOrigin(origin));
        return new Restore(previous);
    }

    /// <summary>Stage từ callsite ưu tiên hơn lineage hợp lệ, rồi mới tới origin cùng request/tenant.</summary>
    public static string Resolve(
        Guid workRequestId,
        Guid tenantId,
        string? directSource = null,
        bool candidate = false,
        bool review = false
    )
    {
        if (directSource is not null)
        {
            if (
                directSource
                is not (
                    RunTriggerSources.Triage
                    or RunTriggerSources.Planner
                    or RunTriggerSources.Repair
                )
            )
                throw new ArgumentException(
                    "Direct trigger source must be triage, planner or repair.",
                    nameof(directSource)
                );
            return directSource;
        }

        if (candidate && review)
            throw new InvalidOperationException(
                "A candidate invocation cannot also belong to a review round."
            );
        if (candidate)
            return RunTriggerSources.Candidate;
        if (review)
            return RunTriggerSources.ReviewRound;

        var current = Slot.Value;
        return
            current is not null
            && current.WorkRequestId == workRequestId
            && current.TenantId == tenantId
            ? current.Origin
            : RunTriggerSources.Unknown;
    }

    private sealed class Restore(RunTriggerSourceIdentity? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            Slot.Value = previous;
            _disposed = true;
        }
    }
}
