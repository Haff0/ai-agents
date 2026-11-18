using System.Text.Json;
using ConnectAI.VectorStores;
using Hrm.Application.Abstractions.CodeSearch;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.CodeSearch;

/// <summary>Tìm kiếm mã: embedding câu hỏi rồi truy vấn <see cref="IVectorStore"/> của ConnectAI, ánh xạ payload chunk mã.</summary>
public sealed class QdrantCodeSearch : ICodeSearch
{
    private readonly IVectorStore _store;
    private readonly IEmbeddingService _embeddingService;
    private readonly QdrantOptions _options;

    public QdrantCodeSearch(
        HttpClient httpClient,
        IEmbeddingService embeddingService,
        IOptions<QdrantOptions> options
    )
        : this(new QdrantClient(httpClient, options), embeddingService, options) { }

    public QdrantCodeSearch(
        IVectorStore store,
        IEmbeddingService embeddingService,
        IOptions<QdrantOptions> options
    )
    {
        _store = store;
        _embeddingService = embeddingService;
        _options = options.Value;
    }

    public async Task<IReadOnlyList<CodeSearchResult>> SearchAsync(
        CodeSearchQuery query,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(query.Query))
        {
            throw new ArgumentException("Search query cannot be empty.", nameof(query));
        }

        if (string.IsNullOrWhiteSpace(_options.Endpoint))
        {
            throw new InvalidOperationException("Qdrant endpoint is not configured.");
        }

        var vector = await _embeddingService.EmbedAsync(query.Query, ct);
        var limit = Math.Clamp(query.Top, 1, 50);
        var minScore = query.MinScore > 0 ? query.MinScore : _options.DefaultScoreThreshold;

        var filter = new Dictionary<string, string>();
        AddMatch(filter, "repo_url", query.RepoUrl);
        AddMatch(filter, "branch", query.Branch);
        AddMatch(filter, "chunk_type", query.ChunkType);
        AddMatch(filter, "file_type", query.FileType);

        var hits = await _store.SearchAsync(
            query.CollectionName,
            vector,
            filter,
            limit,
            minScore,
            ct
        );
        return hits.Select(ToResult).ToList();
    }

    private static void AddMatch(Dictionary<string, string> filter, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            filter[key] = value;
    }

    private static CodeSearchResult ToResult(VectorSearchHit hit)
    {
        var payload = hit.Payload;
        return new CodeSearchResult
        {
            PointId = hit.Id,
            Score = hit.Score,
            RepoUrl = ReadString(payload, "repo_url"),
            Branch = ReadString(payload, "branch"),
            FilePath = ReadString(payload, "file_path"),
            FileType = ReadString(payload, "file_type"),
            ChunkType = ReadString(payload, "chunk_type"),
            ClassName = ReadString(payload, "class_name"),
            MethodName = ReadString(payload, "method_name"),
            Namespace = ReadString(payload, "namespace"),
            Summary = ReadString(payload, "summary"),
            Content = ReadString(payload, "content"),
            GitHash = ReadString(payload, "git_hash"),
            LastIndexed = ReadDateTimeOffset(payload, "last_indexed"),
            StartLine = ReadInt(payload, "start_line"),
            EndLine = ReadInt(payload, "end_line"),
            Language = ReadString(payload, "language"),
            ContentHash = ReadString(payload, "content_hash"),
            Commit = ReadString(payload, "commit"),
        };
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (
            element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(propertyName, out var value)
            || value.ValueKind == JsonValueKind.Null
        )
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
    }

    private static int? ReadInt(JsonElement element, string propertyName)
    {
        return
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? ReadDateTimeOffset(JsonElement element, string propertyName)
    {
        var value = ReadString(element, propertyName);

        return DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;
    }
}
