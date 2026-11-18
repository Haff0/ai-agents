using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Leasing;

public sealed record LeaseReclaim(Guid WorkRequestId, LeaseExpiryOutcome Outcome, int Attempts);

/// <summary>
/// Thao tác lease độc lập với DbContext của run đang chạy (mỗi lời gọi dùng phạm vi/DB context riêng) nên heartbeat
/// chạy song song với run mà không đụng nhau.
/// </summary>
public interface IWorkLeaseStore
{
    /// <summary>Gia hạn lease nếu <paramref name="owner"/> vẫn giữ request (Running/Cancelling). false = đã mất lease.</summary>
    Task<bool> RenewAsync(Guid id, string owner, TimeSpan leaseDuration, CancellationToken ct);

    /// <summary>
    /// Thu hồi request có lease hết hạn: Queued (kèm sự kiện Created qua Outbox, cùng transaction), Failed khi quá số lần,
    /// hoặc Cancelled nếu đang Cancelling. Các run AgentRun mồ côi được đánh dấu Failed.
    /// </summary>
    Task<IReadOnlyList<LeaseReclaim>> ReclaimExpiredAsync(
        int maxAttempts,
        int batchSize,
        CancellationToken ct
    );
}
