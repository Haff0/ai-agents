using System.Diagnostics;
using System.Globalization;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Security;
using Hrm.Domain.Indexing;
using Hrm.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Lập chỉ mục mã nguồn vào kho vector (plan 010 phase 2-3). Đầy đủ: mọi file của cây tại <c>ToCommit</c>, rồi dọn điểm của file
/// không còn. Tăng dần: chỉ file đổi theo <c>git diff From..To</c> (Added/Modified/Deleted/Renamed).
/// Mỗi file được đối chiếu với điểm đang có theo (contentHash, lần xuất hiện): chunk không đổi thì KHÔNG embedding và KHÔNG ghi lại.
/// Chunk chứa chuỗi giống secret không bao giờ rời máy (bỏ trước khi embedding) và file nhạy cảm không bao giờ được đọc.
/// </summary>
public sealed class IndexingService : IIndexer
{
    private readonly IChunker _chunker;
    private readonly IEmbeddingService _embedding;
    private readonly ICodeVectorStore _store;
    private readonly IGitChangeDetector _git;
    private readonly IIndexEnvironment _environment;
    private readonly IndexingOptions _options;
    private readonly IndexFileFilter _filter;
    private readonly ILogger<IndexingService> _logger;
    private readonly ISensitivePathFilter _sensitivePaths;
    private readonly ISecretScanner _scanner;

    public IndexingService(
        IChunker chunker,
        IEmbeddingService embedding,
        ICodeVectorStore store,
        IGitChangeDetector git,
        IIndexEnvironment environment,
        IOptions<IndexingOptions> options,
        ILogger<IndexingService> logger,
        ISensitivePathFilter? sensitivePaths = null,
        ISecretScanner? scanner = null
    )
    {
        _chunker = chunker;
        _embedding = embedding;
        _store = store;
        _git = git;
        _environment = environment;
        _options = options.Value;
        _filter = new IndexFileFilter(_options);
        _logger = logger;
        var security = Options.Create(new SecretScanOptions());
        _sensitivePaths = sensitivePaths ?? new SensitivePathFilter(security);
        _scanner = scanner ?? new RegexSecretScanner(security);
    }

    public async Task<IndexResult> IndexAsync(
        IndexJob job,
        IndexTarget target,
        IIndexProgress? progress,
        CancellationToken ct
    )
    {
        var clock = Stopwatch.StartNew();
        var collection = IndexNaming.Collection(
            job.RepoId,
            job.Branch,
            target.TenantId,
            target.ProjectId
        );
        await _store.EnsureCollectionAsync(collection, _environment.EmbeddingDimensions, ct);

        var (from, fellBack) = await ResolveFromCommitAsync(job, target, collection, ct);

        var tree = (await _git.ListTreeAsync(target.WorkTreePath, job.ToCommit, ct)).ToDictionary(
            e => e.Path,
            StringComparer.Ordinal
        );
        var run = new Run(job, target, collection, tree, progress, new IndexStats());

        if (from is null)
            await IndexAllAsync(run, ct);
        else
            await IndexChangesAsync(run, from, ct);

        await ReportAsync(run, force: true, ct);
        clock.Stop();

        var full = from is null;
        IndexingMetrics.RecordJob(run.Stats, full, clock.ElapsedMilliseconds);
        LogSummary(run, from, clock.ElapsedMilliseconds);

        return new IndexResult(
            run.Stats,
            full,
            from,
            job.ToCommit,
            fellBack,
            collection,
            clock.ElapsedMilliseconds
        );
    }

    /// <summary>Mốc commit để diff; commit cũ không còn (force-push, clone nông) thì bỏ mốc và lập đầy đủ.</summary>
    private async Task<(string? From, bool FellBack)> ResolveFromCommitAsync(
        IndexJob job,
        IndexTarget target,
        string collection,
        CancellationToken ct
    )
    {
        var from = job.FromCommit;
        if (
            string.IsNullOrWhiteSpace(from)
            || await _git.CommitExistsAsync(target.WorkTreePath, from, ct)
        )
            return (from, false);

        // Lịch sử bị viết lại (force-push) hoặc clone nông: không còn mốc để diff, lập đầy đủ cho chắc.
        _logger.LogWarning(
            "Commit {From} của chỉ mục {Collection} không còn trong repo; lập chỉ mục đầy đủ.",
            from,
            collection
        );
        return (null, true);
    }

    private void LogSummary(Run run, string? from, long elapsedMs)
    {
        var stats = run.Stats;
        _logger.LogInformation(
            "Index {Collection} {Mode} {From}..{To}: files={Files} indexed={Indexed} unchanged={Unchanged} skipped={Skipped} deleted={Deleted} "
                + "chunksUpserted={Upserted} chunksUnchanged={ChunksUnchanged} chunksRemoved={Removed} secretSkipped={Secret} "
                + "embeddingTexts={Texts} embeddingChars={Chars} ms={Ms}",
            run.Collection,
            from is null ? "full" : "incremental",
            from ?? "-",
            run.Job.ToCommit,
            stats.FilesScanned,
            stats.FilesIndexed,
            stats.FilesUnchanged,
            stats.FilesSkipped,
            stats.FilesDeleted,
            stats.ChunksUpserted,
            stats.ChunksUnchanged,
            stats.ChunksRemoved,
            stats.ChunksSkippedSecret,
            stats.EmbeddingTexts,
            stats.EmbeddingChars,
            elapsedMs
        );
    }

    private sealed class Run
    {
        public Run(
            IndexJob job,
            IndexTarget target,
            string collection,
            Dictionary<string, TreeEntry> tree,
            IIndexProgress? progress,
            IndexStats stats
        )
        {
            Job = job;
            Target = target;
            Collection = collection;
            Tree = tree;
            Progress = progress;
            Stats = stats;
        }

        public IndexJob Job { get; }
        public IndexTarget Target { get; }
        public string Collection { get; }
        public Dictionary<string, TreeEntry> Tree { get; }
        public IIndexProgress? Progress { get; }
        public IndexStats Stats { get; }
        public int SinceReport { get; set; }
        public long LastReportMs { get; set; }
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
    }

    private async Task IndexAllAsync(Run run, CancellationToken ct)
    {
        var candidates = run
            .Tree.Values.Where(e =>
                _filter.Check(e.Path, e.Size) == FileSkipReason.None && e.IsRegularFile
            )
            .OrderBy(e => e.Path, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count > _options.MaxFilesPerJob)
        {
            throw new InvalidOperationException(
                $"Repo has {candidates.Count} indexable files, above Indexing:MaxFilesPerJob={_options.MaxFilesPerJob}. "
                    + "Narrow it with Indexing:Exclude or raise the limit."
            );
        }

        var kept = candidates.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var ignored = run.Tree.Count - kept.Count;
        run.Stats.FilesScanned += ignored;
        run.Stats.FilesSkipped += ignored;

        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            await IndexFileAsync(run, entry, ct);
        }

        // Dọn điểm của file không còn trong cây (hoặc nay bị loại trừ).
        foreach (
            var path in await _store.ListPathsAsync(
                run.Collection,
                run.Job.RepoId,
                run.Job.Branch,
                ct
            )
        )
        {
            if (kept.Contains(path))
                continue;
            ct.ThrowIfCancellationRequested();
            await RemoveFileAsync(run, path, ct);
        }
    }

    private async Task IndexChangesAsync(Run run, string from, CancellationToken ct)
    {
        var changes = await _git.DiffAsync(run.Target.WorkTreePath, from, run.Job.ToCommit, ct);

        // Gộp theo đường dẫn đích; xoá trước, ghi sau để đổi tên A->B rồi B->C không làm mất dữ liệu.
        foreach (
            var change in changes.Where(c =>
                c.Kind is FileChangeKind.Deleted or FileChangeKind.Renamed
            )
        )
        {
            ct.ThrowIfCancellationRequested();
            var removed = change.Kind == FileChangeKind.Renamed ? change.OldPath! : change.Path;
            if (change.Kind == FileChangeKind.Deleted && run.Tree.ContainsKey(removed))
                continue; // đã có lại ở commit đích
            await RemoveFileAsync(run, removed, ct);
        }

        var touched = changes
            .Where(c =>
                c.Kind is FileChangeKind.Added or FileChangeKind.Modified or FileChangeKind.Renamed
            )
            .ToList();
        if (touched.Count > _options.MaxFilesPerJob)
        {
            throw new InvalidOperationException(
                $"Change set has {touched.Count} files, above Indexing:MaxFilesPerJob={_options.MaxFilesPerJob}. Run a full index instead."
            );
        }

        foreach (var change in touched)
        {
            ct.ThrowIfCancellationRequested();
            if (!run.Tree.TryGetValue(change.Path, out var entry))
            {
                run.Stats.FilesScanned++;
                run.Stats.FilesSkipped++;
                continue;
            }

            if (
                _filter.Check(entry.Path, entry.Size) != FileSkipReason.None
                || !entry.IsRegularFile
            )
            {
                run.Stats.FilesScanned++;
                run.Stats.FilesSkipped++;
                // File từng được lập chỉ mục nhưng nay bị loại (thành symlink, quá lớn...): bỏ điểm cũ.
                await RemoveFileAsync(run, entry.Path, ct);
                continue;
            }

            await IndexFileAsync(run, entry, ct);
        }
    }

    private async Task RemoveFileAsync(Run run, string path, CancellationToken ct)
    {
        var existing = await _store.GetFileChunksAsync(
            run.Collection,
            run.Job.RepoId,
            run.Job.Branch,
            path,
            ct
        );
        if (existing.Count == 0)
            return;

        await _store.DeleteFileAsync(run.Collection, run.Job.RepoId, run.Job.Branch, path, ct);
        run.Stats.FilesDeleted++;
        run.Stats.ChunksRemoved += existing.Count;
    }

    private async Task IndexFileAsync(Run run, TreeEntry entry, CancellationToken ct)
    {
        run.Stats.FilesScanned++;
        if (_sensitivePaths.IsSensitive(entry.Path))
        {
            await SkipFileAsync(run, entry, ct);
            return;
        }

        var text = ReadText(run, entry, out var truncated);
        if (text is null)
        {
            await SkipFileAsync(run, entry, ct);
            return;
        }

        if (truncated)
            run.Stats.FilesTruncated++;

        var wanted = BuildWanted(run, entry, text);
        var existing = await _store.GetFileChunksAsync(
            run.Collection,
            run.Job.RepoId,
            run.Job.Branch,
            entry.Path,
            ct
        );
        var plan = PlanChunkChanges(wanted, existing);

        run.Stats.ChunksUnchanged += wanted.Count - plan.Add.Count;

        if (plan.Add.Count > 0)
            await EmbedAndUpsertAsync(run, entry, plan.Add, ct);

        if (plan.Moved.Count > 0)
            await UpdateMovedChunksAsync(run, plan.Moved, ct);

        if (plan.Stale.Count > 0)
        {
            await _store.DeletePointsAsync(run.Collection, plan.Stale, ct);
            run.Stats.ChunksRemoved += plan.Stale.Count;
        }

        if (plan.Add.Count > 0 || plan.Stale.Count > 0 || plan.Moved.Count > 0)
            run.Stats.FilesIndexed++;
        else
            run.Stats.FilesUnchanged++;

        await ReportAsync(run, force: false, ct);
    }

    private async Task SkipFileAsync(Run run, TreeEntry entry, CancellationToken ct)
    {
        run.Stats.FilesSkipped++;
        await RemoveFileAsync(run, entry.Path, ct);
    }

    /// <summary>Chunk cần thêm, chunk chỉ đổi số dòng, và điểm cũ không còn trong file.</summary>
    private sealed record ChunkPlan(List<Wanted> Add, List<Wanted> Moved, List<string> Stale);

    private static ChunkPlan PlanChunkChanges(
        List<Wanted> wanted,
        IReadOnlyList<StoredChunk> existing
    )
    {
        var existingById = existing.ToDictionary(c => c.PointId, StringComparer.Ordinal);
        var add = wanted.Where(w => !existingById.ContainsKey(w.Id)).ToList();
        var moved = wanted
            .Where(w =>
                existingById.TryGetValue(w.Id, out var old)
                && (old.StartLine != w.Chunk.StartLine || old.EndLine != w.Chunk.EndLine)
            )
            .ToList();
        var wantedIds = wanted.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        var stale = existing
            .Where(c => !wantedIds.Contains(c.PointId))
            .Select(c => c.PointId)
            .ToList();
        return new ChunkPlan(add, moved, stale);
    }

    private Task UpdateMovedChunksAsync(Run run, List<Wanted> moved, CancellationToken ct) =>
        _store.UpdatePayloadAsync(
            run.Collection,
            moved
                .Select(w => new PayloadUpdate(
                    w.Id,
                    new Dictionary<string, object?>
                    {
                        ["start_line"] = w.Chunk.StartLine,
                        ["end_line"] = w.Chunk.EndLine,
                        ["chunk_index"] = w.Ordinal,
                    }
                ))
                .ToList(),
            ct
        );

    private sealed record Wanted(
        string Id,
        CodeChunk Chunk,
        string EmbedText,
        string Hash,
        int Ordinal,
        string BlobSha
    );

    private List<Wanted> BuildWanted(Run run, TreeEntry entry, string text)
    {
        var chunks = _chunker.Chunk(entry.Path, text);
        var wanted = new List<Wanted>(chunks.Count);
        // Scan before splitting: a multiline key may span multiple embedding chunks.
        if (_scanner.ScanText(text, entry.Path).Count > 0)
        {
            run.Stats.ChunksSkippedSecret += chunks.Count;
            return wanted;
        }
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var embedText = EmbedText(chunk);

            if (_scanner.ScanText(embedText, chunk.Path) is { Count: > 0 } findings)
            {
                run.Stats.ChunksSkippedSecret++;
                _logger.LogWarning(
                    "Bỏ chunk {Path}:{Start}-{End}: giống bí mật ({Kind}); không gửi đi embedding.",
                    chunk.Path,
                    chunk.StartLine,
                    chunk.EndLine,
                    findings[0].RuleId
                );
                continue;
            }

            var hash = IndexNaming.Sha256Hex(embedText);
            var occurrence = occurrences.GetValueOrDefault(hash);
            occurrences[hash] = occurrence + 1;
            var id = IndexNaming.PointId(
                run.Job.RepoId,
                run.Job.Branch,
                entry.Path,
                hash,
                occurrence
            );
            wanted.Add(new Wanted(id, chunk, embedText, hash, i, entry.Sha));
        }

        return wanted;
    }

    /// <summary>Văn bản gửi embedding: nhãn ngôn ngữ/loại, tên kiểu.method, namespace, đường dẫn, rồi nội dung.</summary>
    public static string EmbedText(CodeChunk chunk)
    {
        var symbol =
            chunk.MethodName is null ? chunk.ClassName
            : string.IsNullOrEmpty(chunk.ClassName) ? chunk.MethodName
            : $"{chunk.ClassName}.{chunk.MethodName}";
        var title = string.IsNullOrEmpty(symbol)
            ? $"[{chunk.Language} {chunk.ChunkType}]"
            : $"[{chunk.Language} {chunk.ChunkType}] {symbol}";

        var builder = new System.Text.StringBuilder();
        builder.Append(title).Append('\n');
        if (!string.IsNullOrEmpty(chunk.Namespace))
            builder.Append("Namespace: ").Append(chunk.Namespace).Append('\n');
        builder.Append("File: ").Append(chunk.Path).Append('\n');
        builder.Append("---\n");
        builder.Append(chunk.Content);
        return builder.ToString();
    }

    private async Task EmbedAndUpsertAsync(
        Run run,
        TreeEntry entry,
        List<Wanted> add,
        CancellationToken ct
    )
    {
        var batchSize = Math.Max(1, _options.EmbeddingBatchSize);
        var upsertSize = Math.Max(1, _options.UpsertBatchSize);
        var pending = new List<IndexPoint>();
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        foreach (var batch in add.Chunk(batchSize))
        {
            var texts = batch.Select(w => w.EmbedText).ToArray();
            var vectors = await _embedding.EmbedBatchAsync(texts, ct);
            if (vectors.Count != batch.Length)
                throw new InvalidOperationException(
                    "Embedding service returned a different number of vectors than inputs."
                );

            run.Stats.EmbeddingTexts += texts.Length;
            run.Stats.EmbeddingChars += texts.Sum(t => t.Length);
            run.Stats.EmbeddingTokensEstimated += texts.Sum(TokenEstimator.Estimate);

            for (var i = 0; i < batch.Length; i++)
            {
                var w = batch[i];
                pending.Add(new IndexPoint(w.Id, vectors[i], Payload(run, w, now)));
            }

            if (pending.Count >= upsertSize)
                await FlushAsync(run, pending, ct);
        }

        await FlushAsync(run, pending, ct);
    }

    private async Task FlushAsync(Run run, List<IndexPoint> pending, CancellationToken ct)
    {
        if (pending.Count == 0)
            return;
        await _store.UpsertAsync(run.Collection, pending.ToList(), ct);
        run.Stats.ChunksUpserted += pending.Count;
        pending.Clear();
    }

    private static Dictionary<string, object?> Payload(Run run, Wanted w, string now) =>
        new()
        {
            ["repo_url"] = run.Job.RepoId,
            ["branch"] = run.Job.Branch,
            ["file_path"] = w.Chunk.Path,
            ["file_type"] = w.Chunk.Language,
            ["language"] = w.Chunk.Language,
            ["chunk_type"] = w.Chunk.ChunkType,
            ["class_name"] = w.Chunk.ClassName,
            ["method_name"] = w.Chunk.MethodName,
            ["namespace"] = w.Chunk.Namespace,
            ["summary"] = Summary(w.Chunk),
            ["content"] = w.Chunk.Content,
            ["start_line"] = w.Chunk.StartLine,
            ["end_line"] = w.Chunk.EndLine,
            ["content_hash"] = w.Hash,
            ["commit"] = run.Job.ToCommit,
            ["git_hash"] = w.BlobSha,
            ["chunk_index"] = w.Ordinal,
            ["last_indexed"] = now,
        };

    private static string Summary(CodeChunk chunk)
    {
        var symbol = chunk.MethodName is null
            ? chunk.ClassName
            : $"{chunk.ClassName}.{chunk.MethodName}";
        return string.IsNullOrEmpty(symbol)
            ? $"[{chunk.Language} {chunk.ChunkType}] {chunk.Path}"
            : $"[{chunk.Language} {chunk.ChunkType}] {symbol} in {chunk.Path}";
    }

    /// <summary>Đọc file trong worktree; null nếu không đọc được/nhị phân/là liên kết. Không bao giờ theo symlink ra ngoài worktree.</summary>
    private string? ReadText(Run run, TreeEntry entry, out bool truncated)
    {
        truncated = false;
        try
        {
            var root = Path.GetFullPath(run.Target.WorkTreePath);
            var full = Path.GetFullPath(
                Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar))
            );
            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;

            var info = new FileInfo(full);
            if (
                !info.Exists
                || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || info.LinkTarget is not null
            )
                return null;

            var limit = Math.Max(1, _options.MaxFileBytes);
            var toRead = (int)Math.Min(info.Length, limit + 1);
            var buffer = new byte[toRead];
            using (
                var stream = new FileStream(
                    full,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite
                )
            )
            {
                var read = 0;
                while (read < toRead)
                {
                    var n = stream.Read(buffer, read, toRead - read);
                    if (n == 0)
                        break;
                    read += n;
                }

                toRead = read;
            }

            if (IndexFileFilter.LooksBinary(buffer.AsSpan(0, toRead)))
                return null;

            var text = IndexFileFilter.DecodeText(buffer, toRead, limit, out truncated);
            // File còn lớn hơn phần đã đọc: coi như bị cắt kể cả khi phần đọc nằm trọn trong giới hạn.
            if (info.Length > toRead)
                truncated = true;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            _logger.LogDebug(ex, "Không đọc được {Path}; bỏ qua.", entry.Path);
            return null;
        }
    }

    private async Task ReportAsync(Run run, bool force, CancellationToken ct)
    {
        if (run.Progress is null)
            return;
        run.SinceReport++;
        var elapsed = run.Clock.ElapsedMilliseconds;
        if (!force && run.SinceReport < 25 && elapsed - run.LastReportMs < 2000)
            return;

        run.SinceReport = 0;
        run.LastReportMs = elapsed;
        await run.Progress.ReportAsync(run.Stats.Clone(), ct);
    }
}
