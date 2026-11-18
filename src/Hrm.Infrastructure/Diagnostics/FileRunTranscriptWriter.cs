using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Hrm.Application.Abstractions.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Diagnostics;

public sealed class FileRunTranscriptWriter(FileArtifactStore store, RunArtifactIndex index, SafeRunText safe,
    RunDiagnosticsOptions options, TimeProvider time, ILogger<FileRunTranscriptWriter> logger) : IRunTranscriptWriter
{
    public async Task<IRunTranscriptSession?> StartAsync(RunCaptureContext context, CancellationToken ct)
    {
        if (!options.Enabled) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var file = await store.CreateTranscriptAsync(context, timeout.Token);
            return file is null ? null : new Session(file, context, index, safe, options, time, logger);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { logger.LogWarning("Run transcript could not be started; execution continues without capture."); return null; }
    }
    public async Task<TranscriptPage> ReadAsync(RunCaptureContext context, long after, int take, CancellationToken ct)
    {
        if (after < 0 || take is < 1 or > 200) throw new ArgumentException("Invalid transcript cursor or page size.");
        var metadata = (await index.ListAsync(context, ct)).SingleOrDefault(a => a.Name == "transcript.jsonl");
        if (metadata is null) return new([], after, false, false, false);
        await using var stream = await store.OpenAsync(context, "transcript.jsonl", ct);
        if (stream is null) return new([], after, false, metadata.Sealed, metadata.Truncated);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var items = new List<TranscriptEvent>();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            TranscriptEvent? item;
            try { item = JsonSerializer.Deserialize<TranscriptEvent>(line); }
            catch (JsonException) { break; } // an unfinished trailing line is never exposed
            if (item is not null && item.Seq > after && item.Seq <= metadata.LastSequence)
            {
                items.Add(item); if (items.Count > take) break;
            }
        }
        var more = items.Count > take; if (more) items.RemoveAt(items.Count - 1);
        return new(items, items.Count > 0 ? items[^1].Seq : after, more, metadata.Sealed, metadata.Truncated);
    }
    private sealed class Session : IRunTranscriptSession
    {
        private readonly FileStream _file;
        private readonly RunCaptureContext _context;
        private readonly RunArtifactIndex _index;
        private readonly SafeRunText _safe;
        private readonly RunDiagnosticsOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger _logger;
        private readonly Channel<(DateTimeOffset At, string Kind, string Text, bool Clipped, int Bytes)> _channel;
        private readonly Task _pump;
        private int _dropped;
        private long _pendingBytes;
        private int _completed;
        private string _status = "interrupted";
        public Session(FileStream file, RunCaptureContext context, RunArtifactIndex index, SafeRunText safe,
            RunDiagnosticsOptions options, TimeProvider time, ILogger logger)
        {
            _file = file; _context = context; _index = index; _safe = safe; _options = options; _time = time; _logger = logger;
            _channel = Channel.CreateBounded<(DateTimeOffset, string, string, bool, int)>(new BoundedChannelOptions(options.BufferEvents) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
            _pump = PumpAsync();
        }
        public bool Append(string kind, string text)
        {
            if (kind is not ("prompt" or "stdout" or "stderr" or "command" or "status")) throw new ArgumentException("Invalid transcript kind.");
            if (Volatile.Read(ref _completed) != 0) return false;
            var bytes = Encoding.UTF8.GetByteCount(text); var clipped = bytes > _options.MaxInputBytes;
            if (clipped) { text = "[content omitted: safe input limit reached]"; bytes = Encoding.UTF8.GetByteCount(text); }
            // Raw text stays only in bounded private memory; redaction runs in the pump before any file write.
            if (Interlocked.Add(ref _pendingBytes, bytes) <= 2L * _options.MaxInputBytes
                && _channel.Writer.TryWrite((_time.GetUtcNow(), kind, text, clipped, bytes))) return true;
            Interlocked.Add(ref _pendingBytes, -bytes); Interlocked.Increment(ref _dropped); return false;
        }
        public async Task CompleteAsync(string status)
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
            {
                _status = status is "completed" or "failed" or "cancelled" or "timed-out" ? status : "interrupted";
                _channel.Writer.TryComplete();
            }
            try { await _pump.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { _logger.LogWarning("Run transcript finalization is incomplete; retention will recover stale capture files."); }
        }
        public async ValueTask DisposeAsync() => await CompleteAsync(_status);
        private async Task PumpAsync()
        {
            long sequence = 0; long bytes = 0; long indexedBytes = -1; var clipped = false;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.FlushMilliseconds));
            try
            {
                var ready = _channel.Reader.WaitToReadAsync().AsTask();
                var tick = timer.WaitForNextTickAsync().AsTask();
                while (true)
                {
                    await Task.WhenAny(ready, tick);
                    if (ready.IsCompleted)
                    {
                        if (!await ready) break;
                        while (_channel.Reader.TryRead(out var item))
                        {
                            Interlocked.Add(ref _pendingBytes, -item.Bytes);
                            var prepared = _safe.Prepare(_context, item.Text, _options.MaxEventBytes);
                            clipped |= item.Clipped || prepared.Truncated;
                            if (!await WriteAsync(item.At, item.Kind, prepared.Text, reserve: 1024)) clipped = true;
                        }
                        ready = _channel.Reader.WaitToReadAsync().AsTask();
                    }
                    if (tick.IsCompleted) { await CheckpointAsync(false); tick = timer.WaitForNextTickAsync().AsTask(); }
                }
                if (clipped || _dropped > 0) { clipped = true; await WriteAsync(_time.GetUtcNow(), "status", "[truncated or omitted: capture policy, size or buffer limit]", 256); }
                await WriteAsync(_time.GetUtcNow(), "status", _status, 0);
                await CheckpointAsync(true);
            }
            catch { _logger.LogWarning("Run transcript storage failed; execution outcome is unchanged."); }
            finally { await _file.DisposeAsync(); }

            async Task<bool> WriteAsync(DateTimeOffset at, string kind, string text, int reserve)
            {
                var line = JsonSerializer.SerializeToUtf8Bytes(new TranscriptEvent(sequence + 1, at, kind, text));
                if (bytes + line.Length + 1 > _options.MaxTranscriptBytes - reserve) return false;
                await _file.WriteAsync(line); await _file.WriteAsync(new byte[] { (byte)'\n' });
                hash.AppendData(line); hash.AppendData(new byte[] { (byte)'\n' }); bytes += line.Length + 1; sequence++; return true;
            }
            async Task CheckpointAsync(bool complete)
            {
                if (bytes == indexedBytes && !complete) return;
                await _file.FlushAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _index.UpdateAsync(_context, "transcript.jsonl", bytes, sequence, clipped, complete,
                    complete ? Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() : null, timeout.Token);
                indexedBytes = bytes;
            }
        }
    }
}
