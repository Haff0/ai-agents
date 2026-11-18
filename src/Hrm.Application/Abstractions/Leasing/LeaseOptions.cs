namespace Hrm.Application.Abstractions.Leasing;

/// <summary>
/// Lease/heartbeat cho WorkRequest đang chạy (mục <c>Worker</c> trong cấu hình). Worker giữ request bằng một lease
/// và gia hạn định kỳ; nếu Worker chết, lease hết hạn và request được thu hồi để Worker khác chạy lại.
/// </summary>
public sealed class LeaseOptions
{
    public const string SectionName = "Worker";

    private static readonly string DefaultOwner = BuildOwnerId();

    /// <summary>Thời hạn mỗi lần cấp/gia hạn lease. Phải lớn hơn khoảng gia hạn nhiều lần để chịu được vài nhịp lỡ.</summary>
    public double LeaseSeconds { get; set; } = 60;

    /// <summary>Chu kỳ gia hạn; 0 = LeaseSeconds / 3. Độc lập với thời gian chạy CLI nên run dài không bị thu hồi nhầm.</summary>
    public double RenewSeconds { get; set; }

    /// <summary>Số lần nhận chạy tối đa trước khi lease hết hạn thêm một lần nữa thì chuyển Failed.</summary>
    public int LeaseMaxAttempts { get; set; } = 3;

    public double ReaperIntervalSeconds { get; set; } = 15;

    public int ReaperBatchSize { get; set; } = 50;

    /// <summary>Định danh tiến trình Worker này (mặc định: máy:pid:ngẫu nhiên). Mỗi tiến trình phải khác nhau.</summary>
    public string OwnerId { get; set; } = DefaultOwner;

    public TimeSpan LeaseDuration => TimeSpan.FromSeconds(Math.Max(0.05, LeaseSeconds));

    public TimeSpan RenewInterval =>
        RenewSeconds > 0
            ? TimeSpan.FromSeconds(RenewSeconds)
            : TimeSpan.FromTicks(Math.Max(1, LeaseDuration.Ticks / 3));

    public TimeSpan ReaperInterval => TimeSpan.FromSeconds(Math.Max(0.05, ReaperIntervalSeconds));

    private static string BuildOwnerId()
    {
        var id = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return id.Length <= 120 ? id : id[^120..];
    }
}
