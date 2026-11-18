using Hrm.Domain.Indexing;

namespace Hrm.Application.Abstractions.Indexing;

/// <summary>
/// Đặc tả một lần lập chỉ mục (plan 010 mục 3). <see cref="FromCommit"/> null = lập đầy đủ; có giá trị = tăng dần
/// theo <c>git diff FromCommit..ToCommit</c> (nếu commit không còn trong repo thì tự lùi về đầy đủ).
/// </summary>
/// <param name="RepoId">Định danh repo: URL đã chuẩn hoá (xem <see cref="IndexNaming.NormalizeRepoUrl"/>).</param>
public sealed record IndexJob(string RepoId, string Branch, string? FromCommit, string ToCommit)
{
    public bool IsFull => string.IsNullOrWhiteSpace(FromCommit);
}

/// <param name="WorkTreePath">Thư mục làm việc đã checkout đúng <see cref="IndexJob.ToCommit"/> (worktree của Workspace provisioner).</param>
public sealed record IndexTarget(Guid TenantId, Guid ProjectId, string WorkTreePath);

public sealed record IndexResult(
    IndexStats Stats,
    bool Full,
    string? FromCommit,
    string ToCommit,
    bool FellBackToFull,
    string Collection,
    long DurationMs
);

/// <summary>Nhận bản chụp tiến độ trong lúc lập chỉ mục (ghi vào DB để API xem được).</summary>
public interface IIndexProgress
{
    Task ReportAsync(IndexStats snapshot, CancellationToken ct);
}

/// <summary>Lập chỉ mục mã nguồn của một worktree vào kho vector (embedding + upsert), tăng dần hoặc đầy đủ.</summary>
public interface IIndexer
{
    Task<IndexResult> IndexAsync(
        IndexJob job,
        IndexTarget target,
        IIndexProgress? progress,
        CancellationToken ct
    );
}

/// <param name="Path">Đường dẫn tương đối, dấu <c>/</c>.</param>
/// <param name="ChunkType"><c>method</c> | <c>type</c> | <c>lines</c>.</param>
public sealed record CodeChunk(
    string Path,
    int StartLine,
    int EndLine,
    string Language,
    string ChunkType,
    string Content,
    string? ClassName = null,
    string? MethodName = null,
    string? Namespace = null
);

/// <summary>Chia nội dung một file thành các chunk (cú pháp với C#, cửa sổ dòng với ngôn ngữ khác).</summary>
public interface IChunker
{
    IReadOnlyList<CodeChunk> Chunk(string path, string text);
}

public enum FileChangeKind
{
    Added,
    Modified,
    Deleted,
    Renamed,
}

/// <param name="Path">Đường dẫn mới (Deleted: đường dẫn bị xoá).</param>
/// <param name="OldPath">Chỉ có với Renamed.</param>
public sealed record FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

/// <param name="Mode">Chế độ git: <c>100644</c>, <c>100755</c>, <c>120000</c> (symlink), <c>160000</c> (submodule).</param>
/// <param name="Sha">Id đối tượng blob của git (băm nội dung file).</param>
public sealed record TreeEntry(string Path, string Mode, long Size, string Sha = "")
{
    public bool IsRegularFile => Mode is "100644" or "100755";
}

/// <summary>Đọc thay đổi giữa hai commit qua git (plan 010 phase 3).</summary>
public interface IGitChangeDetector
{
    Task<bool> CommitExistsAsync(string workTreePath, string commit, CancellationToken ct);

    /// <summary>Thay đổi từ <paramref name="fromCommit"/> tới <paramref name="toCommit"/> (<c>git diff --name-status -M</c>).</summary>
    Task<IReadOnlyList<FileChange>> DiffAsync(
        string workTreePath,
        string fromCommit,
        string toCommit,
        CancellationToken ct
    );

    /// <summary>Mọi mục của cây tại <paramref name="commit"/> (<c>git ls-tree -r</c>), kèm chế độ và kích thước.</summary>
    Task<IReadOnlyList<TreeEntry>> ListTreeAsync(
        string workTreePath,
        string commit,
        CancellationToken ct
    );
}

public sealed record IndexPoint(
    string Id,
    IReadOnlyList<float> Vector,
    IReadOnlyDictionary<string, object?> Payload
);

public sealed record StoredChunk(string PointId, string ContentHash, int StartLine, int EndLine);

public sealed record PayloadUpdate(string PointId, IReadOnlyDictionary<string, object?> Payload);

/// <summary>Phía ghi của kho vector (Qdrant). Phía đọc/tìm kiếm là <c>ICodeSearch</c>.</summary>
public interface ICodeVectorStore
{
    /// <summary>Tạo collection (Cosine, <paramref name="dimensions"/> chiều) nếu chưa có. Idempotent.</summary>
    Task EnsureCollectionAsync(string collection, int dimensions, CancellationToken ct);

    /// <summary>Các chunk hiện có của một file (không kèm vector). Rỗng nếu collection chưa có.</summary>
    Task<IReadOnlyList<StoredChunk>> GetFileChunksAsync(
        string collection,
        string repoId,
        string branch,
        string path,
        CancellationToken ct
    );

    /// <summary>Các đường dẫn file khác nhau đang có trong chỉ mục của repo+nhánh.</summary>
    Task<IReadOnlyList<string>> ListPathsAsync(
        string collection,
        string repoId,
        string branch,
        CancellationToken ct
    );

    Task UpsertAsync(string collection, IReadOnlyList<IndexPoint> points, CancellationToken ct);

    /// <summary>Đổi payload (vd. số dòng đã dịch chuyển) mà không đụng vector, không cần embedding lại.</summary>
    Task UpdatePayloadAsync(
        string collection,
        IReadOnlyList<PayloadUpdate> updates,
        CancellationToken ct
    );

    Task DeletePointsAsync(
        string collection,
        IReadOnlyCollection<string> pointIds,
        CancellationToken ct
    );

    /// <summary>Xoá mọi điểm của một file (file đã bị xoá khỏi repo).</summary>
    Task DeleteFileAsync(
        string collection,
        string repoId,
        string branch,
        string path,
        CancellationToken ct
    );
}

/// <summary>Cho biết hạ tầng lập chỉ mục (Qdrant + embedding) đã cấu hình chưa, để bỏ qua sớm thay vì lỗi muộn.</summary>
public interface IIndexEnvironment
{
    /// <summary>null = sẵn sàng; ngược lại là lý do (không chứa secret).</summary>
    string? UnavailableReason { get; }

    /// <summary>Số chiều vector của mô hình embedding đã cấu hình.</summary>
    int EmbeddingDimensions { get; }
}
