using System.Diagnostics.Metrics;
using Hrm.Domain.Indexing;

namespace Hrm.Application.Abstractions.Indexing;

/// <summary>
/// Số đo của chỉ mục mã nguồn (plan 010 phase 5), phát qua <see cref="System.Diagnostics.Metrics"/> dưới meter
/// <see cref="MeterName"/>. Plan 007 (quan sát) gắn exporter vào meter này; chưa có exporter thì chi phí vẫn có trong
/// bản ghi job (<c>GET /api/index/{id}</c>) và log.
/// </summary>
public static class IndexingMetrics
{
    public const string MeterName = "Hrm.Indexing";

    private static readonly Meter Meter = new(MeterName, "1.0");

    private static readonly Counter<long> FilesScanned = Meter.CreateCounter<long>(
        "hrm.index.files.scanned",
        "files"
    );
    private static readonly Counter<long> ChunksUpserted = Meter.CreateCounter<long>(
        "hrm.index.chunks.upserted",
        "chunks"
    );
    private static readonly Counter<long> ChunksUnchanged = Meter.CreateCounter<long>(
        "hrm.index.chunks.unchanged",
        "chunks"
    );
    private static readonly Counter<long> ChunksSkippedSecret = Meter.CreateCounter<long>(
        "hrm.index.chunks.skipped_secret",
        "chunks"
    );
    private static readonly Counter<long> EmbeddingTexts = Meter.CreateCounter<long>(
        "hrm.index.embedding.texts",
        "texts"
    );
    private static readonly Counter<long> EmbeddingChars = Meter.CreateCounter<long>(
        "hrm.index.embedding.chars",
        "chars"
    );
    private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>(
        "hrm.index.job.duration",
        "ms"
    );
    private static readonly Counter<long> ContextBuilds = Meter.CreateCounter<long>(
        "hrm.index.context.builds",
        "builds"
    );
    private static readonly Counter<long> ContextChars = Meter.CreateCounter<long>(
        "hrm.index.context.chars",
        "chars"
    );
    private static readonly Counter<long> ContextSnippets = Meter.CreateCounter<long>(
        "hrm.index.context.snippets",
        "snippets"
    );

    public static void RecordJob(IndexStats stats, bool full, long durationMs)
    {
        var mode = new KeyValuePair<string, object?>("mode", full ? "full" : "incremental");
        FilesScanned.Add(stats.FilesScanned, mode);
        ChunksUpserted.Add(stats.ChunksUpserted, mode);
        ChunksUnchanged.Add(stats.ChunksUnchanged, mode);
        ChunksSkippedSecret.Add(stats.ChunksSkippedSecret, mode);
        EmbeddingTexts.Add(stats.EmbeddingTexts, mode);
        EmbeddingChars.Add(stats.EmbeddingChars, mode);
        JobDuration.Record(durationMs, mode);
    }

    public static void RecordContext(ContextStatus status, int chars, int snippets)
    {
        var tag = new KeyValuePair<string, object?>("status", status.ToString());
        ContextBuilds.Add(1, tag);
        if (chars > 0)
            ContextChars.Add(chars, tag);
        if (snippets > 0)
            ContextSnippets.Add(snippets, tag);
    }
}
