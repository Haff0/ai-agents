namespace Hrm.Application.Abstractions.Audit;

/// <summary>Cấu hình mục <c>Audit</c> (plan 025).</summary>
public sealed class AuditOptions
{
    public const string SectionName = "Audit";

    /// <summary>Sàn khi bật dọn: cấu hình thấp hơn bị nâng lên để một giá trị gõ nhầm không xoá sạch nhật ký.</summary>
    public const int MinRetentionDays = 30;

    /// <summary>
    /// Số ngày giữ audit (mặc định 365, dài hơn dữ liệu run 7 ngày của Outbox/Inbox và workspace 24 giờ).
    /// &lt;= 0 = giữ vô hạn (không dọn). Giá trị dương nhỏ hơn <see cref="MinRetentionDays"/> được nâng lên sàn.
    /// </summary>
    public int RetentionDays { get; set; } = 365;

    /// <summary>Chu kỳ chạy job dọn trong Worker.</summary>
    public int PurgeIntervalMinutes { get; set; } = 60;

    /// <summary>Thời hạn giữ hiệu lực; null = giữ vô hạn.</summary>
    public TimeSpan? Retention =>
        RetentionDays <= 0 ? null : TimeSpan.FromDays(Math.Max(MinRetentionDays, RetentionDays));

    public TimeSpan PurgeInterval => TimeSpan.FromMinutes(Math.Max(1, PurgeIntervalMinutes));
}
