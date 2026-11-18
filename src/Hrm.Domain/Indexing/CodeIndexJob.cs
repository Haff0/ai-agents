using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Indexing;

public enum CodeIndexJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
}

/// <summary>
/// Một lần lập chỉ mục mã nguồn của repo+nhánh thuộc một project (plan 010). API tạo ở trạng thái Queued kèm sự kiện Outbox;
/// Worker nhận việc, ghi tiến độ vào chính bản ghi này rồi chốt Completed/Failed.
/// </summary>
public sealed class CodeIndexJob : Entity<Guid>, ITenantScoped
{
    public const int MaxErrorLength = 2000;

    public Guid TenantId { get; private set; } = DefaultIds.TenantId;
    public Guid ProjectId { get; private set; } = DefaultIds.ProjectId;

    /// <summary>URL repo đã chuẩn hoá (không có thông tin đăng nhập).</summary>
    public string RepoUrl { get; private set; } = string.Empty;

    /// <summary>Khoá ngắn tất định của repo (băm URL chuẩn hoá) dùng cho chỉ mục duy nhất/đặt tên collection.</summary>
    public string RepoKey { get; private set; } = string.Empty;

    public string Branch { get; private set; } = string.Empty;

    /// <summary>Tên collection Qdrant (đã có namespace tenant+project).</summary>
    public string Collection { get; private set; } = string.Empty;

    /// <summary>Người dùng yêu cầu lập lại toàn bộ (bỏ qua <c>lastIndexedCommit</c>).</summary>
    public bool FullRequested { get; private set; }

    public CodeIndexJobStatus Status { get; private set; } = CodeIndexJobStatus.Queued;

    /// <summary>Commit xuất phát của lần chạy (null = lập đầy đủ).</summary>
    public string? FromCommit { get; private set; }

    public string? ToCommit { get; private set; }

    /// <summary>true nếu lần chạy thật sự là lập đầy đủ (kể cả khi tăng dần phải lùi về đầy đủ).</summary>
    public bool RanFull { get; private set; }

    public int FilesScanned { get; private set; }
    public int FilesIndexed { get; private set; }
    public int FilesUnchanged { get; private set; }
    public int FilesSkipped { get; private set; }
    public int FilesDeleted { get; private set; }
    public int FilesTruncated { get; private set; }
    public int ChunksUpserted { get; private set; }
    public int ChunksUnchanged { get; private set; }
    public int ChunksRemoved { get; private set; }
    public int ChunksSkippedSecret { get; private set; }
    public int EmbeddingTexts { get; private set; }
    public long EmbeddingChars { get; private set; }
    public long EmbeddingTokensEstimated { get; private set; }

    public long? DurationMs { get; private set; }
    public string? Error { get; private set; }

    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public DateTime? StartedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    public bool IsActive => Status is CodeIndexJobStatus.Queued or CodeIndexJobStatus.Running;

    private CodeIndexJob() { }

    public static CodeIndexJob Create(
        Guid tenantId,
        Guid projectId,
        string repoUrl,
        string repoKey,
        string branch,
        string collection,
        bool full,
        Guid? id = null
    )
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(projectId));
        if (string.IsNullOrWhiteSpace(repoUrl))
            throw new ArgumentException("Repo url is required.", nameof(repoUrl));
        if (string.IsNullOrWhiteSpace(branch))
            throw new ArgumentException("Branch is required.", nameof(branch));

        var now = DateTime.UtcNow;
        return new CodeIndexJob
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenantId,
            ProjectId = projectId,
            RepoUrl = repoUrl,
            RepoKey = repoKey,
            Branch = branch,
            Collection = collection,
            FullRequested = full,
            Status = CodeIndexJobStatus.Queued,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public void MarkRunning()
    {
        if (Status is not (CodeIndexJobStatus.Queued or CodeIndexJobStatus.Running))
            throw new InvalidOperationException($"Cannot start an index job in state {Status}.");
        Status = CodeIndexJobStatus.Running;
        StartedUtc = DateTime.UtcNow;
        Touch();
    }

    /// <summary>Ghi tiến độ giữa chừng (chỉ khi đang chạy).</summary>
    public void ReportProgress(IndexStats stats)
    {
        if (Status != CodeIndexJobStatus.Running)
            return;
        Apply(stats);
        Touch();
    }

    public void Complete(
        IndexStats stats,
        string? fromCommit,
        string toCommit,
        bool ranFull,
        long durationMs
    )
    {
        Apply(stats);
        FromCommit = fromCommit;
        ToCommit = toCommit;
        RanFull = ranFull;
        DurationMs = Math.Max(0, durationMs);
        Status = CodeIndexJobStatus.Completed;
        Error = null;
        CompletedUtc = DateTime.UtcNow;
        Touch();
    }

    public void Fail(string error)
    {
        Status = CodeIndexJobStatus.Failed;
        Error = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
        CompletedUtc = DateTime.UtcNow;
        if (StartedUtc is { } started)
            DurationMs = (long)Math.Max(0, (CompletedUtc.Value - started).TotalMilliseconds);
        Touch();
    }

    /// <summary>Worker tắt giữa chừng: trả về hàng đợi để Worker khác nhận lại.</summary>
    public void Requeue()
    {
        if (Status != CodeIndexJobStatus.Running)
            return;
        Status = CodeIndexJobStatus.Queued;
        StartedUtc = null;
        Touch();
    }

    private void Apply(IndexStats s)
    {
        FilesScanned = s.FilesScanned;
        FilesIndexed = s.FilesIndexed;
        FilesUnchanged = s.FilesUnchanged;
        FilesSkipped = s.FilesSkipped;
        FilesDeleted = s.FilesDeleted;
        FilesTruncated = s.FilesTruncated;
        ChunksUpserted = s.ChunksUpserted;
        ChunksUnchanged = s.ChunksUnchanged;
        ChunksRemoved = s.ChunksRemoved;
        ChunksSkippedSecret = s.ChunksSkippedSecret;
        EmbeddingTexts = s.EmbeddingTexts;
        EmbeddingChars = s.EmbeddingChars;
        EmbeddingTokensEstimated = s.EmbeddingTokensEstimated;
    }

    private void Touch() => UpdatedUtc = DateTime.UtcNow;
}
