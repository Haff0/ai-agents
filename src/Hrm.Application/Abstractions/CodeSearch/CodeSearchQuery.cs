namespace Hrm.Application.Abstractions.CodeSearch;

public sealed class CodeSearchQuery
{
    public required string Query { get; init; }

    public string CollectionName { get; init; } = CodeSearchCollections.CSharpCode;

    public string? RepoUrl { get; init; }

    public string? Branch { get; init; }

    public string? ChunkType { get; init; }

    public string? FileType { get; init; }

    public int Top { get; init; } = 5;

    public double MinScore { get; init; } = 0.60;
}
