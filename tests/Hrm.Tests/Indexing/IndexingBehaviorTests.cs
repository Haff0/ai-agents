using System.Text;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Indexing;
using Hrm.Domain.Indexing;
using Hrm.Infrastructure.Indexing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Indexing;

public class IndexingBehaviorTests
{
    [Fact]
    public async Task FullIndex_IndexesAllAllowedFiles_AndRemovesStaleRecords()
    {
        using var worktree = new TemporaryWorktree();
        var appPath = Path.Combine(worktree.Root, "src", "App.cs");
        var servicePath = Path.Combine(worktree.Root, "src", "Service.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(appPath)!);
        File.WriteAllText(appPath, "public class App { public void Run() { } }");
        File.WriteAllText(servicePath, "public class Service { public void Execute() { } }");
        File.WriteAllText(Path.Combine(worktree.Root, ".env"), "SECRET=topsecret");

        var fakeGit = new FakeGitDetector
        {
            CommitExists = true,
            Tree = new[]
            {
                new TreeEntry(".env", "100644", 20),
                new TreeEntry("src/App.cs", "100644", 35),
                new TreeEntry("src/Service.cs", "100644", 45),
            },
        };

        var store = new RecordingVectorStore
        {
            ExistingPaths = new[] { "src/Old.cs", "src/App.cs", "src/Service.cs" },
            ExistingChunksByPath = new Dictionary<string, IReadOnlyList<StoredChunk>>
            {
                ["src/Old.cs"] = new[] { new StoredChunk("old-point", "old-hash", 1, 1) },
            },
        };

        var service = CreateService(fakeGit, store);
        var repoId = IndexNaming.NormalizeRepoUrl("https://example.com/repo");
        var job = new IndexJob(repoId, "main", null, "abc123");
        var target = new IndexTarget(Guid.NewGuid(), Guid.NewGuid(), worktree.Root);

        var result = await service.IndexAsync(job, target, null, CancellationToken.None);

        Assert.True(result.Full);
        Assert.Equal(2, result.Stats.FilesIndexed);
        Assert.Equal(2, store.Upserts.Count);
        Assert.Contains("src/Old.cs", store.DeletedPaths);
        Assert.Contains(
            "src/App.cs",
            store.Upserts.Select(p => Assert.IsType<string>(p.Payload["file_path"]))
        );
        Assert.Contains(
            "src/Service.cs",
            store.Upserts.Select(p => Assert.IsType<string>(p.Payload["file_path"]))
        );
    }

    [Fact]
    public async Task IncrementalIndex_OnlyUpdatesChangedFiles_AndSkipsUnchangedChunk()
    {
        using var worktree = new TemporaryWorktree();
        var appPath = Path.Combine(worktree.Root, "src", "App.cs");
        var newFeaturePath = Path.Combine(worktree.Root, "src", "NewFeature.cs");
        var legacyPath = Path.Combine(worktree.Root, "src", "Legacy.cs");
        var modernPath = Path.Combine(worktree.Root, "src", "Modern.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(appPath)!);
        File.WriteAllText(appPath, "public class App { public void Run() { } }");
        File.WriteAllText(newFeaturePath, "public class NewFeature { public void Run() { } }");
        File.WriteAllText(legacyPath, "public class Legacy { }");
        File.WriteAllText(modernPath, "public class Modern { public void Run() { } }");

        var repoId = IndexNaming.NormalizeRepoUrl("https://example.com/repo");
        var branch = "main";
        var sameContent = "public class App { public void Run() { } }";
        var sameChunk = new CodeChunk(
            "src/App.cs",
            1,
            3,
            "cs",
            "method",
            sameContent,
            "Demo",
            "Run",
            "Demo"
        );
        var sameEmbedText = BuildEmbedText(sameChunk);
        var sameHash = IndexNaming.Sha256Hex(sameEmbedText);
        var samePointId = IndexNaming.PointId(repoId, branch, "src/App.cs", sameHash, 0);

        var fakeGit = new FakeGitDetector
        {
            CommitExists = true,
            Diff = new[]
            {
                new FileChange(FileChangeKind.Modified, "src/App.cs"),
                new FileChange(FileChangeKind.Added, "src/NewFeature.cs"),
                new FileChange(FileChangeKind.Renamed, "src/Modern.cs", "src/Legacy.cs"),
                new FileChange(FileChangeKind.Deleted, "src/Removed.cs"),
            },
            Tree = new[]
            {
                new TreeEntry("src/App.cs", "100644", 40),
                new TreeEntry("src/NewFeature.cs", "100644", 40),
                new TreeEntry("src/Modern.cs", "100644", 50),
            },
        };

        var store = new RecordingVectorStore
        {
            ExistingPaths = new[] { "src/App.cs", "src/Legacy.cs", "src/Removed.cs" },
            ExistingChunksByPath = new Dictionary<string, IReadOnlyList<StoredChunk>>
            {
                ["src/App.cs"] = new[] { new StoredChunk(samePointId, sameHash, 1, 3) },
                ["src/Legacy.cs"] = new[] { new StoredChunk("legacy-point", "legacy-hash", 1, 2) },
                ["src/Removed.cs"] = new[]
                {
                    new StoredChunk("removed-point", "removed-hash", 1, 2),
                },
            },
        };

        var service = CreateService(fakeGit, store);
        var result = await service.IndexAsync(
            new IndexJob(repoId, branch, "old-commit", "new-commit"),
            new IndexTarget(Guid.NewGuid(), Guid.NewGuid(), worktree.Root),
            null,
            CancellationToken.None
        );

        Assert.False(result.Full);
        Assert.Contains("src/Removed.cs", store.DeletedPaths);
        Assert.Contains("src/Legacy.cs", store.DeletedPaths);
        Assert.Equal(2, store.Upserts.Count);
        Assert.Contains(
            "src/NewFeature.cs",
            store.Upserts.Select(p => Assert.IsType<string>(p.Payload["file_path"]))
        );
        Assert.Contains(
            "src/Modern.cs",
            store.Upserts.Select(p => Assert.IsType<string>(p.Payload["file_path"]))
        );
        Assert.Equal(1, result.Stats.ChunksUnchanged);
    }

    [Fact]
    public async Task ContextBuilder_UsesBudgetAndDeduplicatesOverlappingMatches()
    {
        var results = new[]
        {
            new CodeSearchResult
            {
                PointId = "1",
                Score = 0.96,
                FilePath = "src/App.cs",
                Content = "public class App { public void Run() { } }",
                ContentHash = "hash-1",
                StartLine = 1,
                EndLine = 5,
                Language = "cs",
            },
            new CodeSearchResult
            {
                PointId = "2",
                Score = 0.94,
                FilePath = "src/App.cs",
                Content = "public class App { public void Run() { } }",
                ContentHash = "hash-1",
                StartLine = 1,
                EndLine = 5,
                Language = "cs",
            },
            new CodeSearchResult
            {
                PointId = "3",
                Score = 0.90,
                FilePath = "src/App.cs",
                Content = "public class App { public void Run() { } }",
                ContentHash = "hash-2",
                StartLine = 2,
                EndLine = 6,
                Language = "cs",
            },
        };

        var builder = new ContextBuilder(
            new StubCodeSearch(results),
            new StubJobRepository(),
            new StubEnvironment(),
            null!,
            Options.Create(new IndexingOptions { TopK = 2, MaxSnippetTokens = 800 }),
            LoggerFactory.Create(_ => { }).CreateLogger<ContextBuilder>()
        );

        var request = new ContextRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "https://example.com/repo",
            "main",
            ModelTier.T2,
            "Need app logic",
            Enabled: true,
            BudgetTokens: 200
        );

        var result = await builder.BuildAsync(request, CancellationToken.None);

        Assert.Equal(ContextStatus.Included, result.Status);
        Assert.NotNull(result.Text);
        Assert.True(result.Snippets.Count <= 1);
        Assert.True(result.EstimatedTokens <= Assert.IsType<int>(request.BudgetTokens));
        Assert.Contains("src/App.cs", result.Text!);
    }

    [Fact]
    public async Task ContextBuilder_WhenSearchHasNoResults_ReportsNoResults()
    {
        var builder = new ContextBuilder(
            new StubCodeSearch(Array.Empty<CodeSearchResult>()),
            new StubJobRepository(),
            new StubEnvironment(),
            null!,
            Options.Create(new IndexingOptions { TopK = 2 }),
            LoggerFactory.Create(_ => { }).CreateLogger<ContextBuilder>()
        );

        var result = await builder.BuildAsync(
            new ContextRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "https://example.com/repo",
                "main",
                ModelTier.T2,
                "missing",
                Enabled: true,
                BudgetTokens: 200
            ),
            CancellationToken.None
        );

        Assert.Equal(ContextStatus.NoResults, result.Status);
        Assert.Null(result.Text);
    }

    [Fact]
    public async Task ContextExcludesSensitivePathsAndStaleSecretBearingSnippets()
    {
        var hits = new[]
        {
            new CodeSearchResult
            {
                PointId = "env",
                Score = 1,
                FilePath = "dir/.env.local",
                Content = "safe looking text",
            },
            new CodeSearchResult
            {
                PointId = "leak",
                Score = 0.95,
                FilePath = "src/leak.cs",
                Content = "AKIAABCDEFGHIJKLMNOP",
            },
            new CodeSearchResult
            {
                PointId = "safe",
                Score = 0.9,
                FilePath = "src/Safe.cs",
                Content = "class Safe {}",
            },
        };
        var security = Options.Create(
            new Hrm.Application.Abstractions.Security.SecretScanOptions()
        );
        var builder = new ContextBuilder(
            new StubCodeSearch(hits),
            new StubJobRepository(),
            new StubEnvironment(),
            null!,
            Options.Create(new IndexingOptions { AutoRefresh = false }),
            LoggerFactory.Create(_ => { }).CreateLogger<ContextBuilder>(),
            new Hrm.Infrastructure.Security.SensitivePathFilter(security),
            new Hrm.Infrastructure.Security.RegexSecretScanner(security)
        );
        var result = await builder.BuildAsync(
            new ContextRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "https://example.com/repo",
                "main",
                ModelTier.T2,
                "safe",
                Enabled: true,
                BudgetTokens: 500
            ),
            default
        );
        Assert.Equal(ContextStatus.Included, result.Status);
        Assert.Equal("src/Safe.cs", Assert.Single(result.Snippets).Path);
        Assert.DoesNotContain(".env", result.Text);
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", result.Text);
    }

    [Fact]
    public async Task MultilineKeyCannotLeakThroughChunksThatContainOnlyItsBody()
    {
        using var worktree = new TemporaryWorktree();
        Directory.CreateDirectory(Path.Combine(worktree.Root, "src"));
        var text =
            "-----BEGIN PRIVATE KEY-----\nbodyWithoutRecognizablePrefix\n-----END PRIVATE KEY-----";
        File.WriteAllText(Path.Combine(worktree.Root, "src/Key.cs"), text);
        var git = new FakeGitDetector
        {
            Tree = new[] { new TreeEntry("src/Key.cs", "100644", text.Length) },
        };
        var store = new RecordingVectorStore();
        var indexer = new IndexingService(
            new LineChunks(),
            new FixedEmbeddingService(),
            store,
            git,
            new StubEnvironment(),
            Options.Create(new IndexingOptions()),
            LoggerFactory.Create(_ => { }).CreateLogger<IndexingService>()
        );
        var result = await indexer.IndexAsync(
            new IndexJob("https://example.com/repo", "main", null, "commit"),
            new IndexTarget(Guid.NewGuid(), Guid.NewGuid(), worktree.Root),
            null,
            default
        );
        Assert.Empty(store.Upserts);
        Assert.Equal(0, result.Stats.EmbeddingTexts);
        Assert.Equal(3, result.Stats.ChunksSkippedSecret);
    }

    private sealed class LineChunks : IChunker
    {
        public IReadOnlyList<CodeChunk> Chunk(string path, string text) =>
            text.Split('\n')
                .Select((line, i) => new CodeChunk(path, i + 1, i + 1, "cs", "line", line))
                .ToArray();
    }

    private static IndexingService CreateService(
        FakeGitDetector fakeGit,
        RecordingVectorStore store
    )
    {
        return new IndexingService(
            new TestChunker(),
            new FixedEmbeddingService(),
            store,
            fakeGit,
            new StubEnvironment(),
            Options.Create(
                new IndexingOptions
                {
                    MaxFilesPerJob = 50,
                    EmbeddingBatchSize = 8,
                    UpsertBatchSize = 8,
                }
            ),
            LoggerFactory.Create(_ => { }).CreateLogger<IndexingService>()
        );
    }

    private static string BuildEmbedText(CodeChunk chunk)
    {
        var symbol =
            string.IsNullOrEmpty(chunk.MethodName) ? chunk.ClassName
            : string.IsNullOrEmpty(chunk.ClassName) ? chunk.MethodName
            : $"{chunk.ClassName}.{chunk.MethodName}";

        var title = string.IsNullOrEmpty(symbol)
            ? $"[{chunk.Language} {chunk.ChunkType}]"
            : $"[{chunk.Language} {chunk.ChunkType}] {symbol}";

        var builder = new StringBuilder();
        builder.Append(title).Append('\n');
        if (!string.IsNullOrEmpty(chunk.Namespace))
            builder.Append("Namespace: ").Append(chunk.Namespace).Append('\n');
        builder.Append("File: ").Append(chunk.Path).Append('\n');
        builder.Append("---\n");
        builder.Append(chunk.Content);
        return builder.ToString();
    }

    private sealed class TemporaryWorktree : IDisposable
    {
        public string Root { get; } =
            Path.Combine(Path.GetTempPath(), "hrm-indexing-tests", Guid.NewGuid().ToString("N"));

        public TemporaryWorktree() => Directory.CreateDirectory(Root);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class FakeGitDetector : IGitChangeDetector
    {
        public bool CommitExists { get; set; } = true;
        public IReadOnlyList<FileChange> Diff { get; set; } = Array.Empty<FileChange>();
        public IReadOnlyList<TreeEntry> Tree { get; set; } = Array.Empty<TreeEntry>();

        public Task<bool> CommitExistsAsync(
            string workTreePath,
            string commit,
            CancellationToken ct
        ) => Task.FromResult(CommitExists);

        public Task<IReadOnlyList<FileChange>> DiffAsync(
            string workTreePath,
            string fromCommit,
            string toCommit,
            CancellationToken ct
        ) => Task.FromResult(Diff);

        public Task<IReadOnlyList<TreeEntry>> ListTreeAsync(
            string workTreePath,
            string commit,
            CancellationToken ct
        ) => Task.FromResult(Tree);
    }

    private sealed class RecordingVectorStore : ICodeVectorStore
    {
        public List<IndexPoint> Upserts { get; } = new();
        public List<string> DeletedPaths { get; } = new();
        public List<string> DeletedPoints { get; } = new();
        public IReadOnlyList<string> ExistingPaths { get; set; } = Array.Empty<string>();
        public Dictionary<string, IReadOnlyList<StoredChunk>> ExistingChunksByPath { get; set; } =
            new(StringComparer.Ordinal);

        public Task EnsureCollectionAsync(
            string collection,
            int dimensions,
            CancellationToken ct
        ) => Task.CompletedTask;

        public Task<IReadOnlyList<StoredChunk>> GetFileChunksAsync(
            string collection,
            string repoId,
            string branch,
            string path,
            CancellationToken ct
        ) =>
            Task.FromResult(
                ExistingChunksByPath.TryGetValue(path, out var chunks)
                    ? chunks
                    : Array.Empty<StoredChunk>()
            );

        public Task<IReadOnlyList<string>> ListPathsAsync(
            string collection,
            string repoId,
            string branch,
            CancellationToken ct
        ) => Task.FromResult(ExistingPaths);

        public Task UpsertAsync(
            string collection,
            IReadOnlyList<IndexPoint> points,
            CancellationToken ct
        )
        {
            Upserts.AddRange(points);
            return Task.CompletedTask;
        }

        public Task UpdatePayloadAsync(
            string collection,
            IReadOnlyList<PayloadUpdate> updates,
            CancellationToken ct
        ) => Task.CompletedTask;

        public Task DeletePointsAsync(
            string collection,
            IReadOnlyCollection<string> pointIds,
            CancellationToken ct
        )
        {
            DeletedPoints.AddRange(pointIds);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(
            string collection,
            string repoId,
            string branch,
            string path,
            CancellationToken ct
        )
        {
            DeletedPaths.Add(path);
            return Task.CompletedTask;
        }
    }

    private sealed class TestChunker : IChunker
    {
        public IReadOnlyList<CodeChunk> Chunk(string path, string text) =>
            new[] { new CodeChunk(path, 1, 3, "cs", "method", text, "Demo", "Run", "Demo") };
    }

    private sealed class FixedEmbeddingService : IEmbeddingService
    {
        public Task<IReadOnlyList<float>> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float>>(new[] { 0.1f, 0.2f, 0.3f });
    }

    private sealed class StubCodeSearch : ICodeSearch
    {
        private readonly IReadOnlyList<CodeSearchResult> _results;

        public StubCodeSearch(IReadOnlyList<CodeSearchResult> results) => _results = results;

        public Task<IReadOnlyList<CodeSearchResult>> SearchAsync(
            CodeSearchQuery query,
            CancellationToken ct = default
        ) => Task.FromResult(_results);
    }

    private sealed class StubJobRepository : IIndexJobRepository
    {
        public Task AddAsync(CodeIndexJob job, CancellationToken ct) => Task.CompletedTask;

        public Task<CodeIndexJob?> GetAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<CodeIndexJob?>(null);

        public Task UpdateAsync(CodeIndexJob job, CancellationToken ct) => Task.CompletedTask;

        public Task<CodeIndexJob?> FindActiveAsync(
            Guid projectId,
            string repoKey,
            string branch,
            CancellationToken ct
        ) => Task.FromResult<CodeIndexJob?>(null);

        public Task<IReadOnlyList<CodeIndexJob>> ListAsync(
            Guid projectId,
            int take,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<CodeIndexJob>>(Array.Empty<CodeIndexJob>());

        public Task<CodeIndexState?> GetStateAsync(
            Guid projectId,
            string repoKey,
            string branch,
            CancellationToken ct
        )
        {
            var state = CodeIndexState.Create(
                Guid.NewGuid(),
                projectId,
                "https://example.com/repo",
                repoKey,
                branch,
                "collection",
                "abc123"
            );
            return Task.FromResult<CodeIndexState?>(state);
        }

        public Task SaveStateAsync(CodeIndexState state, CancellationToken ct) =>
            Task.CompletedTask;
    }

    private sealed class StubEnvironment : IIndexEnvironment
    {
        public string? UnavailableReason => null;
        public int EmbeddingDimensions => 3;
    }
}
