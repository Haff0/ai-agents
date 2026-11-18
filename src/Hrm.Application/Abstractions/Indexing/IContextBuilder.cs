using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Indexing;

namespace Hrm.Application.Abstractions.Indexing;

/// <param name="Query">Văn bản mô tả việc cần làm (tiêu đề + mô tả + kế hoạch): dùng làm truy vấn ngữ nghĩa.</param>
/// <param name="Enabled">Bật/tắt theo request (<c>WorkRequest.UseCodeContext</c>); null = theo cấu hình mặc định.</param>
/// <param name="WorkTreePath">Worktree của run (đã checkout <paramref name="Commit"/>). Có thì cho phép làm mới chỉ mục cũ trước khi tìm.</param>
/// <param name="Commit">Commit HEAD của worktree.</param>
/// <param name="BudgetTokens">Ghi đè ngân sách token; null = theo tier.</param>
public sealed record ContextRequest(
    Guid TenantId,
    Guid ProjectId,
    string RepoUrl,
    string Branch,
    ModelTier Tier,
    string Query,
    bool? Enabled,
    string? WorkTreePath = null,
    string? Commit = null,
    int? BudgetTokens = null
);

/// <summary>Một đoạn mã được chọn đưa vào prompt.</summary>
public sealed record ContextSnippet(
    string Path,
    int StartLine,
    int EndLine,
    string? Language,
    double Score,
    string Content,
    int Tokens
);

public enum ContextStatus
{
    /// <summary>Có ít nhất một đoạn được chọn.</summary>
    Included,

    /// <summary>Tắt theo request hoặc cấu hình.</summary>
    Disabled,

    /// <summary>Tier không có ngân sách ngữ cảnh.</summary>
    NoBudget,

    /// <summary>Qdrant/embedding chưa cấu hình.</summary>
    NotConfigured,

    /// <summary>Repo+nhánh chưa từng được lập chỉ mục.</summary>
    NotIndexed,

    /// <summary>Tìm kiếm không có kết quả đạt ngưỡng.</summary>
    NoResults,

    /// <summary>Lỗi khi tìm kiếm (bỏ qua ngữ cảnh, run vẫn chạy).</summary>
    Error,
}

/// <param name="Text">Khối văn bản để chèn vào prompt; null khi không có ngữ cảnh.</param>
/// <param name="Hash">Băm ngắn của <paramref name="Text"/>: log kiểm chứng mà không lộ nội dung.</param>
/// <param name="Refresh">Kết quả làm mới chỉ mục trước khi tìm: <c>fresh</c>, <c>refreshed</c>, <c>queued</c>, <c>skipped</c>.</param>
public sealed record ContextResult(
    ContextStatus Status,
    string? Text,
    IReadOnlyList<ContextSnippet> Snippets,
    int EstimatedTokens,
    int Candidates,
    int BudgetTokens,
    string? Hash = null,
    string? Refresh = null,
    string? Detail = null
)
{
    public bool HasContext => !string.IsNullOrEmpty(Text);

    public static ContextResult Skipped(
        ContextStatus status,
        int budget = 0,
        string? detail = null,
        string? refresh = null
    ) => new(status, null, Array.Empty<ContextSnippet>(), 0, 0, budget, null, refresh, detail);
}

/// <summary>
/// Chọn các đoạn mã liên quan từ chỉ mục cho một run (plan 010 phase 4). Không bao giờ ném lỗi (trừ huỷ):
/// chỉ mục lỗi/chưa có thì run vẫn chạy như cũ, chỉ không có ngữ cảnh.
/// </summary>
public interface IContextBuilder
{
    Task<ContextResult> BuildAsync(ContextRequest request, CancellationToken ct);
}

/// <summary>Lưu job và trạng thái chỉ mục (persistence của plan 010). Mọi truy vấn đã lọc theo tenant hiện tại.</summary>
public interface IIndexJobRepository
{
    Task<IReadOnlyList<CodeIndexJob>> ListCursorAsync(
        Guid projectId,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException();
    Task AddAsync(CodeIndexJob job, CancellationToken ct);

    Task<CodeIndexJob?> GetAsync(Guid id, CancellationToken ct);

    Task UpdateAsync(CodeIndexJob job, CancellationToken ct);

    /// <summary>Job còn Queued/Running của repo+nhánh trong project (để không tạo trùng).</summary>
    Task<CodeIndexJob?> FindActiveAsync(
        Guid projectId,
        string repoKey,
        string branch,
        CancellationToken ct
    );

    Task<IReadOnlyList<CodeIndexJob>> ListAsync(Guid projectId, int take, CancellationToken ct);

    Task<CodeIndexState?> GetStateAsync(
        Guid projectId,
        string repoKey,
        string branch,
        CancellationToken ct
    );

    /// <summary>Thêm hoặc cập nhật trạng thái chỉ mục (duy nhất theo project+repo+nhánh).</summary>
    Task SaveStateAsync(CodeIndexState state, CancellationToken ct);
}
