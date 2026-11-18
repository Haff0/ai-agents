namespace Hrm.Application.Abstractions.Retention;

/// <summary>Kết cục của một lượt dọn.</summary>
public enum RetentionRunState
{
    /// <summary>Đã chạy hết các bước (kể cả khi không có gì để dọn).</summary>
    Completed,

    /// <summary><c>Retention:Enabled=false</c>: không làm gì.</summary>
    Disabled,

    /// <summary>Tiến trình khác (Worker khác) đang dọn: lượt này bỏ qua.</summary>
    LockHeld,

    /// <summary>Dừng giữa chừng vì lỗi lưu/xung đột kéo dài; phần đã làm vẫn có hiệu lực, lượt sau làm tiếp.</summary>
    Interrupted,
}

/// <summary>
/// Số liệu của một lượt dọn. Khi <see cref="DryRun"/> là true, các số đếm là những gì SẼ bị dọn (không có gì bị thay đổi).
/// </summary>
public sealed record RetentionReport(
    RetentionRunState State,
    bool DryRun,
    int RunContentsPurged = 0,
    int RequestContentsPurged = 0,
    int RequestsDeleted = 0,
    int RunsDeleted = 0,
    int RoutingLogsDeleted = 0,
    int ArtifactsPurged = 0
)
{
    public static RetentionReport Disabled(bool dryRun) => new(RetentionRunState.Disabled, dryRun);

    public static RetentionReport Skipped(bool dryRun) => new(RetentionRunState.LockHeld, dryRun);

    public int TotalAffected =>
        RunContentsPurged
        + RequestContentsPurged
        + RequestsDeleted
        + RunsDeleted
        + RoutingLogsDeleted
        + ArtifactsPurged;
}

/// <summary>
/// Dọn dữ liệu quá hạn theo <see cref="RetentionOptions"/>. Mỗi lần gọi là một lượt hoàn chỉnh; gọi lại ngay là idempotent
/// (không còn gì đủ điều kiện). Chỉ một tiến trình dọn tại một thời điểm.
/// </summary>
public interface IRetentionCleaner
{
    Task<RetentionReport> RunOnceAsync(CancellationToken ct);
}

/// <summary>
/// Điểm mở rộng cho dữ liệu ngoài hai bảng chính (ví dụ kho artifact của plan 030). Được gọi trong cùng lượt và cùng khoá
/// với bước dọn DB; phải tôn trọng <see cref="RetentionContext.DryRun"/> và không bao giờ đụng dữ liệu của request đang chạy.
/// </summary>
public interface IRetentionTarget
{
    string Name { get; }

    /// <returns>Số mục đã dọn (hoặc sẽ dọn khi dry-run).</returns>
    Task<int> PurgeAsync(RetentionContext context, CancellationToken ct);
}

/// <param name="NowUtc">Thời điểm tham chiếu của lượt dọn.</param>
/// <param name="Options">Chính sách hiện hành.</param>
/// <param name="DryRun">true = chỉ đếm.</param>
public sealed record RetentionContext(DateTime NowUtc, RetentionOptions Options, bool DryRun)
{
    /// <summary>Mốc cắt cho artifact (<c>null</c> = giữ vĩnh viễn). Mục cũ hơn mốc này đủ điều kiện dọn.</summary>
    public DateTime? ArtifactCutoffUtc => Options.Artifact is { } age ? NowUtc - age : null;
}
