namespace Hrm.Domain.Indexing;

/// <summary>
/// Bộ đếm của một lần lập chỉ mục (plan 010). Có thể thay đổi trong lúc chạy; <see cref="Clone"/> cho bản chụp ghi vào DB/metrics.
/// Số liệu embedding (<see cref="EmbeddingTexts"/>, <see cref="EmbeddingChars"/>) là cơ sở đo chi phí embedding.
/// </summary>
public sealed class IndexStats
{
    /// <summary>File được xem xét (lập đầy đủ: mọi file của cây; tăng dần: file đổi).</summary>
    public int FilesScanned { get; set; }

    /// <summary>File có ít nhất một chunk được ghi mới hoặc xoá.</summary>
    public int FilesIndexed { get; set; }

    /// <summary>File mà mọi chunk giữ nguyên (không gọi embedding, không ghi).</summary>
    public int FilesUnchanged { get; set; }

    /// <summary>File bị bỏ qua: loại trừ, nhạy cảm, nhị phân, quá lớn, không đọc được.</summary>
    public int FilesSkipped { get; set; }

    /// <summary>File đã bị xoá khỏi chỉ mục (xoá/đổi tên trong git).</summary>
    public int FilesDeleted { get; set; }

    /// <summary>File lớn hơn giới hạn nên chỉ lập chỉ mục phần đầu.</summary>
    public int FilesTruncated { get; set; }

    public int ChunksUpserted { get; set; }

    /// <summary>Chunk có contentHash không đổi: bỏ qua embedding và ghi.</summary>
    public int ChunksUnchanged { get; set; }

    public int ChunksRemoved { get; set; }

    /// <summary>Chunk bị loại vì chứa chuỗi giống secret: không bao giờ gửi đi embedding hay lưu.</summary>
    public int ChunksSkippedSecret { get; set; }

    /// <summary>Số đoạn văn bản đã gửi tới dịch vụ embedding.</summary>
    public int EmbeddingTexts { get; set; }

    public long EmbeddingChars { get; set; }

    /// <summary>Ước lượng token đã gửi embedding (xấp xỉ theo ký tự).</summary>
    public long EmbeddingTokensEstimated { get; set; }

    public IndexStats Clone() => (IndexStats)MemberwiseClone();
}
