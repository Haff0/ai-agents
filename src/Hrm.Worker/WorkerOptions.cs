namespace Hrm.Worker;

/// <summary>Cấu hình mục <c>Worker</c> (vận hành nhiều Worker song song, tắt êm).</summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>
    /// Số run chạy đồng thời trong một Worker. Cũng là <c>prefetch</c> của consumer: Worker không giữ trước nhiều message
    /// hơn số run nó chạy được, nên các Worker khác không bị "bỏ đói". Mỗi run có workspace riêng nên chạy song song được.
    /// </summary>
    public int MaxConcurrentRuns { get; set; } = 1;

    /// <summary>Khi tắt: chờ run đang chạy tối đa bấy nhiêu giây, hết hạn thì huỷ run và trả message về hàng đợi.</summary>
    public int ShutdownGraceSeconds { get; set; } = 120;

    public int EffectiveMaxConcurrentRuns => Math.Clamp(MaxConcurrentRuns, 1, 64);

    public TimeSpan ShutdownGrace => TimeSpan.FromSeconds(Math.Max(0, ShutdownGraceSeconds));
}
