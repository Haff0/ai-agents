using System.Text.Json;
using ConnectAI.VectorStores;
using Hrm.Application.Abstractions.Indexing;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.CodeSearch;

/// <summary>
/// Phía ghi cho trình lập chỉ mục (plan 010) trên <see cref="IVectorStore"/> của ConnectAI: chỉ còn ánh xạ chunk mã
/// (repo_url/branch/file_path) sang điểm generic. Phía tìm kiếm là <see cref="QdrantCodeSearch"/>.
/// </summary>
public sealed class QdrantCodeVectorStore : ICodeVectorStore
{
    private static readonly string[] ChunkPayloadFields =
    {
        "content_hash",
        "start_line",
        "end_line",
    };
    private static readonly string[] IndexedFields = { "repo_url", "branch", "file_path" };

    private readonly IVectorStore _store;

    public QdrantCodeVectorStore(HttpClient http, IOptions<QdrantOptions> options)
        : this(new QdrantClient(http, options)) { }

    public QdrantCodeVectorStore(IVectorStore store)
    {
        _store = store;
    }

    public Task EnsureCollectionAsync(string collection, int dimensions, CancellationToken ct) =>
        _store.EnsureCollectionAsync(collection, dimensions, IndexedFields, ct);

    public async Task<IReadOnlyList<StoredChunk>> GetFileChunksAsync(
        string collection,
        string repoId,
        string branch,
        string path,
        CancellationToken ct
    )
    {
        var points = await _store.ScanAsync(
            collection,
            FileFilter(repoId, branch, path),
            ChunkPayloadFields,
            ct
        );
        return points
            .Select(p => new StoredChunk(
                p.Id,
                ReadString(p.Payload, "content_hash") ?? string.Empty,
                ReadInt(p.Payload, "start_line"),
                ReadInt(p.Payload, "end_line")
            ))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> ListPathsAsync(
        string collection,
        string repoId,
        string branch,
        CancellationToken ct
    )
    {
        var filter = new Dictionary<string, string> { ["repo_url"] = repoId, ["branch"] = branch };
        var points = await _store.ScanAsync(collection, filter, new[] { "file_path" }, ct);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var point in points)
            if (ReadString(point.Payload, "file_path") is { } path)
                paths.Add(path);
        return paths.ToList();
    }

    public Task UpsertAsync(
        string collection,
        IReadOnlyList<IndexPoint> points,
        CancellationToken ct
    ) =>
        _store.UpsertAsync(
            collection,
            points.Select(p => new VectorPoint(p.Id, p.Vector, p.Payload)).ToList(),
            ct
        );

    public Task UpdatePayloadAsync(
        string collection,
        IReadOnlyList<PayloadUpdate> updates,
        CancellationToken ct
    ) =>
        _store.SetPayloadAsync(
            collection,
            updates.Select(u => new VectorPayloadUpdate(u.PointId, u.Payload)).ToList(),
            ct
        );

    public Task DeletePointsAsync(
        string collection,
        IReadOnlyCollection<string> pointIds,
        CancellationToken ct
    ) => _store.DeleteAsync(collection, pointIds, ct);

    public Task DeleteFileAsync(
        string collection,
        string repoId,
        string branch,
        string path,
        CancellationToken ct
    ) => _store.DeleteByFilterAsync(collection, FileFilter(repoId, branch, path), ct);

    private static Dictionary<string, string> FileFilter(
        string repoId,
        string branch,
        string path
    ) =>
        new()
        {
            ["repo_url"] = repoId,
            ["branch"] = branch,
            ["file_path"] = path,
        };

    private static int ReadInt(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt32(out var i)
            ? i
            : 0;

    private static string? ReadString(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
