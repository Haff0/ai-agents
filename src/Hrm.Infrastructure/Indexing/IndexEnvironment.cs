using Hrm.Application.Abstractions.Indexing;
using Hrm.Infrastructure.CodeSearch;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Indexing;

/// <summary>Tổng hợp cấu hình Qdrant + embedding + công tắc <c>Indexing:Enabled</c> thành một câu trả lời "dùng được chưa".</summary>
public sealed class IndexEnvironment : IIndexEnvironment
{
    private readonly IOptions<QdrantOptions> _qdrant;
    private readonly IOptions<EmbeddingOptions> _embedding;
    private readonly IOptions<IndexingOptions> _indexing;

    public IndexEnvironment(
        IOptions<QdrantOptions> qdrant,
        IOptions<EmbeddingOptions> embedding,
        IOptions<IndexingOptions> indexing
    )
    {
        _qdrant = qdrant;
        _embedding = embedding;
        _indexing = indexing;
    }

    public string? UnavailableReason
    {
        get
        {
            if (!_indexing.Value.Enabled)
                return "Code indexing is disabled (Indexing:Enabled=false).";
            if (string.IsNullOrWhiteSpace(_qdrant.Value.Endpoint))
                return "Qdrant endpoint is not configured (Qdrant:Endpoint / QDRANT_ENDPOINT).";
            return _embedding.Value.UnavailableReason;
        }
    }

    public int EmbeddingDimensions => _embedding.Value.Dimensions;
}
