using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Infrastructure.Indexing;

// hrm-index: replaces scripts/index-code-qdrant.ps1 (plan 041, phase 5b).
// Preview mode (default) only writes the chunks that WOULD be embedded to a text file and a JSONL manifest.
// --enable-qdrant embeds them (ConnectAI IEmbeddingClient) and upserts into Qdrant (ConnectAI IVectorStore).
return await IndexerApp.RunAsync(args);

internal static class IndexerApp
{
    private static readonly string[] IndexedFields = { "repo_url", "branch", "file_path" };

    // Same collections as the old script, keyed by extension.
    private static readonly Dictionary<string, string> CollectionByExtension = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [".cs"] = "csharp_code",
        [".sql"] = "sql_scripts",
        [".json"] = "config_files",
        [".yaml"] = "config_files",
        [".yml"] = "config_files",
    };

    /// <summary>Repository đang index: đường dẫn tuyệt đối, URL đã chuẩn hoá và nhánh.</summary>
    private sealed record Repo(string Path, string Url, string Branch);

    /// <summary>Một file đã qua bộ lọc, đã đọc nội dung và biết collection đích.</summary>
    private sealed record FileJob(string Full, string Relative, string Collection, string Text);

    /// <summary>Chunk cần embed: id điểm, văn bản gửi embedding và payload lưu kèm vector.</summary>
    private sealed record WantedChunk(
        string Id,
        string Embed,
        ConnectAI.VectorStores.VectorPoint Point
    );

    /// <summary>Trạng thái một lần chạy: cấu hình, bộ chia chunk, đích ghi (preview/manifest/Qdrant) và bộ đếm.</summary>
    private sealed class Session
    {
        public required Repo Repo { get; init; }
        public required CliOptions Options { get; init; }
        public required IndexFileFilter Filter { get; init; }
        public required CompositeChunker Chunker { get; init; }
        public required StreamWriter Preview { get; init; }
        public required StreamWriter Manifest { get; init; }
        public ConnectAI.VectorStores.IVectorStore? Store { get; init; }
        public ConnectAI.Embeddings.IEmbeddingClient? Embedding { get; init; }
        public int Files { get; set; }
        public int Chunks { get; set; }
        public int SkippedSecret { get; set; }
        public int SkippedFiles { get; set; }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        CliOptions options;
        try
        {
            options = CliOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(CliOptions.Usage);
            return 2;
        }

        if (options.Help)
        {
            Console.WriteLine(CliOptions.Usage);
            return 0;
        }

        var embeddingOptions = options.BuildEmbeddingOptions();
        if (ValidateQdrant(options, embeddingOptions) is { } invalid)
            return Fail(invalid);

        var repoPath = Path.GetFullPath(options.RepoPath);
        if (!Directory.Exists(repoPath))
            return Fail($"Repo path not found: {repoPath}");
        var repo = new Repo(
            repoPath,
            IndexNaming.NormalizeRepoUrl(
                options.RepoUrl ?? GitOutput(repoPath, "config --get remote.origin.url") ?? repoPath
            ),
            options.Branch ?? GitOutput(repoPath, "branch --show-current") ?? "main"
        );

        var indexing = new IndexingOptions { Extensions = CollectionByExtension.Keys.ToList() };
        var filter = new IndexFileFilter(indexing);
        var lines = new LineChunker(indexing);
        var chunker = new CompositeChunker(new RoslynChunker(indexing, lines), lines);

        Console.WriteLine($"Indexing repo: {repo.Path}");
        Console.WriteLine($"Repo url: {repo.Url}");
        Console.WriteLine($"Branch: {repo.Branch}");
        Console.WriteLine($"Output preview: {options.OutputPath}");
        Console.WriteLine($"Chunk manifest (JSONL): {options.ManifestPath}");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var (store, embedding) = await ConnectQdrantAsync(http, options, embeddingOptions);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.OutputPath))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.ManifestPath))!);
        await using var preview = new StreamWriter(
            options.OutputPath,
            false,
            new UTF8Encoding(false)
        );
        await using var manifest = new StreamWriter(
            options.ManifestPath,
            false,
            new UTF8Encoding(false)
        );

        var session = new Session
        {
            Repo = repo,
            Options = options,
            Filter = filter,
            Chunker = chunker,
            Preview = preview,
            Manifest = manifest,
            Store = store,
            Embedding = embedding,
        };
        foreach (var full in EnumerateFiles(repo.Path))
        {
            if (await IndexFileAsync(session, full) is { } error)
                return Fail(error);
        }

        Console.WriteLine(
            $"Done. Files: {session.Files}, chunks: {session.Chunks}, skipped files: {session.SkippedFiles}, secret-skipped: {session.SkippedSecret}."
        );
        return 0;
    }

    /// <summary>Khi bật Qdrant phải có endpoint và cấu hình embedding dùng được; trả thông báo lỗi hoặc null.</summary>
    private static string? ValidateQdrant(
        CliOptions options,
        ConnectAI.Embeddings.EmbeddingOptions embeddingOptions
    )
    {
        if (!options.EnableQdrant)
            return null;
        if (string.IsNullOrWhiteSpace(options.QdrantEndpoint))
            return "Missing Qdrant endpoint. Set --qdrant-endpoint or QDRANT_ENDPOINT.";
        return embeddingOptions.UnavailableReason is { } reason
            ? reason + " Set --embedding-api-key, EMBEDDING_API_KEY or OPENAI_API_KEY."
            : null;
    }

    /// <summary>Kết nối Qdrant và embedding, đảm bảo các collection tồn tại; ở chế độ preview thì chỉ báo là đã tắt.</summary>
    private static async Task<(
        ConnectAI.VectorStores.IVectorStore? Store,
        ConnectAI.Embeddings.IEmbeddingClient? Embedding
    )> ConnectQdrantAsync(
        HttpClient http,
        CliOptions options,
        ConnectAI.Embeddings.EmbeddingOptions embeddingOptions
    )
    {
        if (!options.EnableQdrant)
        {
            Console.WriteLine(
                "Qdrant disabled. Preview mode does not call the Embedding API or write vectors."
            );
            return (null, null);
        }
        var qdrant = new ConnectAI.VectorStores.QdrantOptions
        {
            Endpoint = options.QdrantEndpoint!,
            ApiKey = options.QdrantApiKey ?? string.Empty,
        };
        var store = new ConnectAI.VectorStores.QdrantClient(
            http,
            Microsoft.Extensions.Options.Options.Create(qdrant)
        );
        ConnectAI.Embeddings.IEmbeddingClient embedding =
            embeddingOptions.Provider == ConnectAI.Embeddings.EmbeddingProvider.Ollama
                ? new ConnectAI.Embeddings.OllamaEmbeddingClient(
                    http,
                    Microsoft.Extensions.Options.Options.Create(embeddingOptions)
                )
                : new ConnectAI.Embeddings.OpenAiEmbeddingClient(
                    http,
                    Microsoft.Extensions.Options.Options.Create(embeddingOptions)
                );
        Console.WriteLine($"Qdrant endpoint: {options.QdrantEndpoint}");
        Console.WriteLine($"Embedding model: {embeddingOptions.Model}");
        foreach (var collection in CollectionByExtension.Values.Distinct())
            await store.EnsureCollectionAsync(
                collection,
                embeddingOptions.Dimensions,
                IndexedFields,
                CancellationToken.None
            );
        return (store, embedding);
    }

    /// <summary>Index một file; trả thông báo lỗi nếu phải dừng cả lần chạy, null nếu bình thường (kể cả khi bỏ qua file).</summary>
    private static async Task<string?> IndexFileAsync(Session s, string full)
    {
        var relative = Path.GetRelativePath(s.Repo.Path, full).Replace('\\', '/');
        var info = new FileInfo(full);
        if (
            s.Filter.Check(relative, info.Length) != FileSkipReason.None
            || !CollectionByExtension.TryGetValue(info.Extension, out var collection)
        )
        {
            s.SkippedFiles++;
            return null;
        }

        var text = await File.ReadAllTextAsync(full);
        if (SecretScanner.ContainsSecret(text))
        {
            s.SkippedSecret++;
            Console.WriteLine($"Skip (looks like a secret): {relative}");
            return null;
        }

        var job = new FileJob(full, relative, collection, text);
        var wanted = await BuildChunksAsync(s, job);
        if (s.Store is not null && s.Embedding is not null)
        {
            if (await UpsertAsync(s, job, wanted) is { } error)
                return error;
        }

        s.Files++;
        s.Chunks += wanted.Count;
        return null;
    }

    /// <summary>Chia chunk, bỏ chunk giống secret, ghi preview + manifest và trả danh sách chunk cần embed.</summary>
    private static async Task<List<WantedChunk>> BuildChunksAsync(Session s, FileJob job)
    {
        var wanted = new List<WantedChunk>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var blob = GitOutput(s.Repo.Path, $"hash-object -- \"{job.Full}\"") ?? string.Empty;
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var list = s.Chunker.Chunk(job.Relative, job.Text);
        for (var i = 0; i < list.Count; i++)
        {
            var chunk = list[i];
            var embed = IndexingService.EmbedText(chunk);
            if (SecretScanner.ContainsSecret(embed))
            {
                s.SkippedSecret++;
                continue;
            }

            var hash = IndexNaming.Sha256Hex(embed);
            var occurrence = occurrences.GetValueOrDefault(hash);
            occurrences[hash] = occurrence + 1;
            var id = IndexNaming.PointId(s.Repo.Url, s.Repo.Branch, job.Relative, hash, occurrence);
            var payload = ChunkPayload(s.Repo, chunk, (hash, blob, i, now));
            wanted.Add(
                new WantedChunk(
                    id,
                    embed,
                    new ConnectAI.VectorStores.VectorPoint(id, Array.Empty<float>(), payload)
                )
            );
            await WritePreviewAsync(s, job.Collection, chunk, embed);
            await WriteManifestAsync(s, job.Collection, chunk, (hash, id, embed));
        }
        return wanted;
    }

    private static Dictionary<string, object?> ChunkPayload(
        Repo repo,
        CodeChunk chunk,
        (string Hash, string Blob, int Index, string IndexedAt) meta
    ) =>
        new()
        {
            ["repo_url"] = repo.Url,
            ["repo_name"] = Path.GetFileName(repo.Path),
            ["branch"] = repo.Branch,
            ["file_path"] = chunk.Path,
            ["file_type"] = chunk.Language,
            ["language"] = chunk.Language,
            ["chunk_type"] = chunk.ChunkType,
            ["class_name"] = chunk.ClassName,
            ["method_name"] = chunk.MethodName,
            ["namespace"] = chunk.Namespace,
            ["content"] = chunk.Content,
            ["start_line"] = chunk.StartLine,
            ["end_line"] = chunk.EndLine,
            ["content_hash"] = meta.Hash,
            ["git_hash"] = meta.Blob,
            ["chunk_index"] = meta.Index,
            ["last_indexed"] = meta.IndexedAt,
        };

    private static async Task WritePreviewAsync(
        Session s,
        string collection,
        CodeChunk chunk,
        string embed
    )
    {
        await s.Preview.WriteLineAsync(new string('=', 80));
        await s.Preview.WriteLineAsync($"Collection : {collection}");
        await s.Preview.WriteLineAsync($"File       : {chunk.Path}");
        await s.Preview.WriteLineAsync($"Language   : {chunk.Language}");
        await s.Preview.WriteLineAsync($"ChunkType  : {chunk.ChunkType}");
        await s.Preview.WriteLineAsync($"Lines      : {chunk.StartLine}-{chunk.EndLine}");
        await s.Preview.WriteLineAsync(new string('-', 80));
        await s.Preview.WriteLineAsync("TEXT SENT TO EMBEDDING:");
        await s.Preview.WriteLineAsync(embed);
        await s.Preview.WriteLineAsync();
    }

    private static Task WriteManifestAsync(
        Session s,
        string collection,
        CodeChunk chunk,
        (string Hash, string Id, string Embed) meta
    ) =>
        s.Manifest.WriteLineAsync(
            JsonSerializer.Serialize(
                new
                {
                    repo_url = s.Repo.Url,
                    branch = s.Repo.Branch,
                    collection,
                    file_path = chunk.Path,
                    language = chunk.Language,
                    chunk_type = chunk.ChunkType,
                    class_name = chunk.ClassName,
                    method_name = chunk.MethodName,
                    start_line = chunk.StartLine,
                    end_line = chunk.EndLine,
                    content_hash = meta.Hash,
                    point_id = meta.Id,
                    embed_text = meta.Embed,
                }
            )
        );

    /// <summary>Xoá điểm cũ của file (trừ khi tắt) rồi embed theo lô và upsert; trả lỗi nếu số vector không khớp.</summary>
    private static async Task<string?> UpsertAsync(Session s, FileJob job, List<WantedChunk> wanted)
    {
        var store = s.Store!;
        var embedding = s.Embedding!;
        if (!s.Options.SkipDeleteExisting)
            await store.DeleteByFilterAsync(
                job.Collection,
                new Dictionary<string, string>
                {
                    ["repo_url"] = s.Repo.Url,
                    ["branch"] = s.Repo.Branch,
                    ["file_path"] = job.Relative,
                },
                CancellationToken.None
            );
        foreach (var batch in wanted.Chunk(Math.Max(1, s.Options.BatchSize)))
        {
            var vectors = await embedding.EmbedBatchAsync(batch.Select(w => w.Embed).ToArray());
            if (vectors.Count != batch.Length)
                return "Embedding service returned a different number of vectors than inputs.";
            var points = batch
                .Select(
                    (w, i) =>
                        new ConnectAI.VectorStores.VectorPoint(w.Id, vectors[i], w.Point.Payload)
                )
                .ToList();
            await store.UpsertAsync(job.Collection, points, CancellationToken.None);
        }
        return null;
    }

    private static IEnumerable<string> EnumerateFiles(string repoPath)
    {
        // Prefer git's view (respects .gitignore); fall back to a directory walk outside a git repo.
        var listed = GitOutput(repoPath, "ls-files -z", raw: true);
        if (listed is not null)
        {
            foreach (var rel in listed.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var full = Path.Combine(repoPath, rel);
                if (File.Exists(full))
                    yield return full;
            }

            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(repoPath, "*", SearchOption.AllDirectories))
            yield return file;
    }

    private static string? GitOutput(string repoPath, string arguments, bool raw = false)
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo("git", $"-C \"{repoPath}\" {arguments}")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                }
            );
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                return null;
            return raw ? output
                : output.Trim() is { Length: > 0 } t ? t
                : null;
        }
        catch (Exception ex)
            when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private sealed class CliOptions
    {
        public const string Usage =
            "Usage: hrm-index [--repo-path <dir>] [--repo-url <url>] [--branch <name>] [--output <file>] [--manifest <file>]\n"
            + "                 [--enable-qdrant] [--skip-delete-existing] [--batch-size <n>]\n"
            + "                 [--qdrant-endpoint <url>] [--qdrant-api-key <key>] [--embedding-endpoint <url>]\n"
            + "                 [--embedding-api-key <key>] [--embedding-model <name>] [--embedding-size <n>]\n"
            + "Environment: QDRANT_ENDPOINT, QDRANT_API_KEY, EMBEDDING_ENDPOINT, EMBEDDING_API_KEY, OPENAI_API_KEY,\n"
            + "             EMBEDDING_MODEL, EMBEDDING_SIZE, EMBEDDING_PROVIDER (OpenAi | OpenAiCompatible | Ollama).\n"
            + "Without --enable-qdrant only the chunk preview and manifest are written (no embedding calls).";

        public string RepoPath { get; private set; } = Directory.GetCurrentDirectory();
        public string? RepoUrl { get; private set; }
        public string? Branch { get; private set; } = "main";
        public string OutputPath { get; private set; } = "qdrant-index-preview.txt";
        public string ManifestPath { get; private set; } = "qdrant-index-manifest.jsonl";
        public bool EnableQdrant { get; private set; }
        public bool SkipDeleteExisting { get; private set; }
        public bool Help { get; private set; }
        public int BatchSize { get; private set; } = 16;
        public string? QdrantEndpoint { get; private set; } = Env("QDRANT_ENDPOINT");
        public string? QdrantApiKey { get; private set; } = Env("QDRANT_API_KEY");
        private string? _embeddingEndpoint = Env("EMBEDDING_ENDPOINT");
        private string? _embeddingApiKey = Env("EMBEDDING_API_KEY") ?? Env("OPENAI_API_KEY");
        private string? _embeddingModel = Env("EMBEDDING_MODEL");
        private int? _embeddingSize =
            int.TryParse(Env("EMBEDDING_SIZE"), out var s) && s > 0 ? s : null;
        private string? _provider = Env("EMBEDDING_PROVIDER");

        public static CliOptions Parse(string[] args)
        {
            var o = new CliOptions();
            for (var i = 0; i < args.Length; i++)
            {
                string Next() =>
                    i + 1 < args.Length
                        ? args[++i]
                        : throw new ArgumentException($"Missing value for {args[i]}");
                switch (args[i])
                {
                    case "--repo-path":
                        o.RepoPath = Next();
                        break;
                    case "--repo-url":
                        o.RepoUrl = Next();
                        break;
                    case "--branch":
                        o.Branch = Next();
                        break;
                    case "--output":
                        o.OutputPath = Next();
                        break;
                    case "--manifest":
                        o.ManifestPath = Next();
                        break;
                    case "--enable-qdrant":
                        o.EnableQdrant = true;
                        break;
                    case "--skip-delete-existing":
                        o.SkipDeleteExisting = true;
                        break;
                    case "--batch-size":
                        o.BatchSize = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;
                    case "--qdrant-endpoint":
                        o.QdrantEndpoint = Next();
                        break;
                    case "--qdrant-api-key":
                        o.QdrantApiKey = Next();
                        break;
                    case "--embedding-endpoint":
                        o._embeddingEndpoint = Next();
                        break;
                    case "--embedding-api-key":
                        o._embeddingApiKey = Next();
                        break;
                    case "--embedding-model":
                        o._embeddingModel = Next();
                        break;
                    case "--embedding-size":
                        o._embeddingSize = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;
                    case "-h":
                    case "--help":
                        o.Help = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument: {args[i]}");
                }
            }

            return o;
        }

        public ConnectAI.Embeddings.EmbeddingOptions BuildEmbeddingOptions()
        {
            var e = new ConnectAI.Embeddings.EmbeddingOptions
            {
                ApiKey = _embeddingApiKey ?? string.Empty,
            };
            if (
                !string.IsNullOrWhiteSpace(_provider)
                && Enum.TryParse<ConnectAI.Embeddings.EmbeddingProvider>(_provider, true, out var p)
            )
                e.Provider = p;
            if (!string.IsNullOrWhiteSpace(_embeddingEndpoint))
                e.Endpoint = _embeddingEndpoint;
            if (!string.IsNullOrWhiteSpace(_embeddingModel))
                e.Model = _embeddingModel;
            if (_embeddingSize is { } size)
                e.Dimensions = size;
            return e;
        }

        private static string? Env(string name) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
    }
}
