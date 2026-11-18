using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Indexing;

/// <summary>
/// Trạng thái chỉ mục của một repo+nhánh trong project: commit đã lập chỉ mục gần nhất (plan 010).
/// Duy nhất theo (ProjectId, RepoKey, Branch). Có bản ghi = đã từng lập chỉ mục thành công.
/// </summary>
public sealed class CodeIndexState : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; } = DefaultIds.TenantId;
    public Guid ProjectId { get; private set; } = DefaultIds.ProjectId;
    public string RepoUrl { get; private set; } = string.Empty;
    public string RepoKey { get; private set; } = string.Empty;
    public string Branch { get; private set; } = string.Empty;
    public string Collection { get; private set; } = string.Empty;
    public string LastIndexedCommit { get; private set; } = string.Empty;
    public DateTime LastIndexedUtc { get; private set; }

    /// <summary>Số chunk ghi mới ở lần cập nhật gần nhất (thông tin tham khảo).</summary>
    public int LastChunksUpserted { get; private set; }

    private CodeIndexState() { }

    public static CodeIndexState Create(
        Guid tenantId,
        Guid projectId,
        string repoUrl,
        string repoKey,
        string branch,
        string collection,
        string commit
    )
    {
        var state = new CodeIndexState
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProjectId = projectId,
            RepoUrl = repoUrl,
            RepoKey = repoKey,
            Branch = branch,
            Collection = collection,
        };
        state.MarkIndexed(commit, 0);
        return state;
    }

    public void MarkIndexed(string commit, int chunksUpserted)
    {
        if (string.IsNullOrWhiteSpace(commit))
            throw new ArgumentException("Commit is required.", nameof(commit));
        LastIndexedCommit = commit;
        LastChunksUpserted = chunksUpserted;
        LastIndexedUtc = DateTime.UtcNow;
    }
}
