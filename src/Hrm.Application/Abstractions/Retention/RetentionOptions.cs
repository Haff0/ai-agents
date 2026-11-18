namespace Hrm.Application.Abstractions.Retention;

/// <summary>
/// Chính sách lưu giữ dữ liệu (mục <c>Retention</c>, plan 018). Với mọi khoá "Days": <c>0</c> = giữ vĩnh viễn, số âm bị từ chối
/// khi khởi động. Bảng "loại dữ liệu → thời hạn mặc định" nằm ở <c>documentation/operations/data-retention.md</c>.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    public const int MaxBatchSize = 5000;

    /// <summary>Trần số ngày (100 năm): chặn giá trị làm tràn <see cref="TimeSpan"/>/<see cref="DateTime"/>.</summary>
    public const int MaxDays = 36500;

    /// <summary>false = không dọn gì (job vẫn khởi động nhưng bỏ qua mọi lượt).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// true = chỉ đếm và log những gì SẼ bị dọn, không thay đổi dữ liệu. Nên bật một chu kỳ trước khi áp chính sách lần đầu
    /// lên DB đã có dữ liệu cũ.
    /// </summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Số ngày giữ nội dung (kết quả, lỗi) của <c>AgentRun</c> đã kết thúc, tính từ <c>EndedUtc</c>. Chỉ áp cho run thuộc
    /// request ở trạng thái cuối. 0 = giữ vĩnh viễn.
    /// </summary>
    public int RunLogDays { get; set; } = 30;

    /// <summary>
    /// Số ngày giữ nội dung (mô tả, tóm tắt) của <c>WorkRequest</c> ở trạng thái cuối, tính từ <c>UpdatedUtc</c>.
    /// Request Queued/Running/Cancelling không bao giờ bị dọn. 0 = giữ vĩnh viễn.
    /// </summary>
    public int CompletedRequestDays { get; set; } = 180;

    /// <summary>
    /// Số ngày giữ transcript/artifact (plan 030), áp qua IRetentionTarget; bảo vệ run chưa kết thúc và request chưa terminal.
    /// 0 = giữ vĩnh viễn.
    /// </summary>
    public int ArtifactDays { get; set; } = 30;

    /// <summary>
    /// Bước hai của xoá hai bước: số ngày SAU <c>PurgedAt</c> thì xoá cứng hàng (kèm AgentRun và RoutingDecisionLog của nó).
    /// 0 = không xoá cứng, giữ vĩnh viễn phần vỏ metadata (chi phí, thời gian, trạng thái).
    /// </summary>
    public int HardDeleteDays { get; set; } = 365;

    /// <summary>Số bản ghi tối đa mỗi lô (mỗi lô là một lần lưu).</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Nghỉ giữa hai lô để không chiếm DB.</summary>
    public int BatchPauseMilliseconds { get; set; } = 100;

    /// <summary>Chu kỳ chạy job (phút).</summary>
    public int IntervalMinutes { get; set; } = 60;

    public TimeSpan? RunLog => Days(RunLogDays);
    public TimeSpan? CompletedRequest => Days(CompletedRequestDays);
    public TimeSpan? Artifact => Days(ArtifactDays);
    public TimeSpan? HardDelete => Days(HardDeleteDays);
    public TimeSpan BatchPause => TimeSpan.FromMilliseconds(Math.Max(0, BatchPauseMilliseconds));
    public TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(1, IntervalMinutes));

    /// <summary>true khi ít nhất một khoá thật sự dọn thứ gì đó.</summary>
    public bool AnyPolicyActive =>
        Enabled
        && (
            RunLog is not null
            || CompletedRequest is not null
            || HardDelete is not null
            || Artifact is not null
        );

    /// <summary>Danh sách lỗi cấu hình (rỗng = hợp lệ). Dùng để từ chối khởi động thay vì lặng lẽ dọn sai.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        CheckDays(errors, nameof(RunLogDays), RunLogDays);
        CheckDays(errors, nameof(CompletedRequestDays), CompletedRequestDays);
        CheckDays(errors, nameof(ArtifactDays), ArtifactDays);
        CheckDays(errors, nameof(HardDeleteDays), HardDeleteDays);

        if (BatchSize is < 1 or > MaxBatchSize)
            errors.Add(
                $"{SectionName}:{nameof(BatchSize)} phải trong khoảng 1..{MaxBatchSize} (hiện tại {BatchSize})."
            );
        if (BatchPauseMilliseconds < 0)
            errors.Add(
                $"{SectionName}:{nameof(BatchPauseMilliseconds)} không được âm (hiện tại {BatchPauseMilliseconds})."
            );
        if (IntervalMinutes < 1)
            errors.Add(
                $"{SectionName}:{nameof(IntervalMinutes)} phải >= 1 (hiện tại {IntervalMinutes})."
            );
        return errors;
    }

    private static void CheckDays(List<string> errors, string name, int value)
    {
        if (value < 0)
            errors.Add(
                $"{SectionName}:{name} không được âm (hiện tại {value}); dùng 0 để giữ vĩnh viễn."
            );
        else if (value > MaxDays)
            errors.Add(
                $"{SectionName}:{name} tối đa {MaxDays} ngày (hiện tại {value}); dùng 0 để giữ vĩnh viễn."
            );
    }

    private static TimeSpan? Days(int days) =>
        days > 0 ? TimeSpan.FromDays(Math.Min(days, MaxDays)) : null;
}
