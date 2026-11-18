namespace Hrm.Infrastructure.Laya;

public sealed class LayaOptions
{
    public const string SectionName = "Laya";

    /// <summary>Bật/tắt toàn bộ tích hợp Laya (shadow mode + future primary mode).</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>URL của laya-mcp server, mặc định localhost:8787.</summary>
    public string BaseUrl { get; set; } = "http://localhost:8787";

    /// <summary>Bearer token nếu laya-mcp yêu cầu xác thực (để trống = không gửi header).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Timeout HTTP mỗi lần gọi Laya (ms). Shadow call dùng timeout riêng để không block routing.</summary>
    public int TimeoutMs { get; set; } = 2000;

    /// <summary>
    /// Thư mục chứa model weights đã fine-tune, dùng khi khởi động laya-mcp.
    /// Để trống = laya-mcp dùng base model mặc định (zero-shot, chưa fine-tune).
    /// Sau mỗi lần fine-tune nên cập nhật config trỏ vào checkpoint mới nhất.
    /// Ví dụ: "models/laya/v1" hoặc "/mnt/models/laya-routing-v3".
    /// </summary>
    public string ModelCheckpointPath { get; set; } = string.Empty;

    /// <summary>
    /// Version string của checkpoint đang chạy (tự ghi tay sau mỗi fine-tune).
    /// Ghi vào shadow log để biết mỗi prediction dùng model version nào.
    /// </summary>
    public string ModelVersion { get; set; } = "base";
}
