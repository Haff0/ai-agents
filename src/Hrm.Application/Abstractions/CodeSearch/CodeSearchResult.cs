namespace Hrm.Application.Abstractions.CodeSearch;

public sealed class CodeSearchResult
{
    public required string PointId { get; init; }

    public required double Score { get; init; }

    public string? RepoUrl { get; init; }

    public string? Branch { get; init; }

    public string? FilePath { get; init; }

    public string? FileType { get; init; }

    public string? ChunkType { get; init; }

    public string? ClassName { get; init; }

    public string? MethodName { get; init; }

    public string? Namespace { get; init; }

    public string? Summary { get; init; }

    public string? Content { get; init; }

    public string? GitHash { get; init; }

    public DateTimeOffset? LastIndexed { get; init; }

    // Do trình lập chỉ mục của plan 010 ghi; null với điểm do script cũ nạp.
    public int? StartLine { get; init; }

    public int? EndLine { get; init; }

    public string? Language { get; init; }

    /// <summary>Băm nội dung đã gửi embedding: chunk không đổi thì hash không đổi.</summary>
    public string? ContentHash { get; init; }

    /// <summary>Commit mà chunk này được ghi lần gần nhất.</summary>
    public string? Commit { get; init; }
}
