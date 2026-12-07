using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace RunsReader;

/// <summary>
/// Broadcasts coalesced run file changes and resync events to SSE subscribers using one watcher per root.
/// </summary>
public sealed class ChangeStream : IRunChangeNotifier, IDisposable
{
    private const int DefaultCoalesceMs = 150;
    private const int KeepaliveSeconds = 15;
    private const int WatcherBufferBytes = 65536;
    private const int ErrorBackoffMs = 200;
    private const int SubscriberCapacity = 1024;
    private const string ResyncPayloadJson = "{\"runId\":\"\",\"kind\":\"resync\"}";

    private static readonly Regex RunIdPattern = new("^[A-Za-z0-9._-]{1,80}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ValidKinds = new(StringComparer.Ordinal)
    {
        "state", "events", "activity", "plan", "active", "live"
    };

    private readonly ConcurrentDictionary<string, RootHub> _hubs = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _defaultRoot;
    private readonly int _coalesceMs;
    private int _disposed;

    public ChangeStream(string? defaultRoot = null, int coalesceMs = DefaultCoalesceMs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(coalesceMs, 1);
        _defaultRoot = string.IsNullOrWhiteSpace(defaultRoot) ? null : Path.GetFullPath(defaultRoot);
        _coalesceMs = coalesceMs;
    }

    public async Task WatchAsync(HttpContext context, string root)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";

        var hub = GetOrCreateHub(root);
        var (subscriberId, reader) = hub.Subscribe();
        try
        {
            await PumpEventsAsync(context, reader);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            hub.Unsubscribe(subscriberId);
        }
    }

    public void Notify(string runId, string kind, string file)
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        if (!IsValidNotification(runId, kind, file)) return;

        if (_defaultRoot is not null)
        {
            GetOrCreateHub(_defaultRoot).Enqueue(runId, kind, file);
            return;
        }

        foreach (var hub in _hubs.Values)
        {
            hub.Enqueue(runId, kind, file);
        }
    }

    public void TriggerResyncForTest()
    {
        if (Volatile.Read(ref _disposed) == 1) return;

        foreach (var hub in _hubs.Values)
        {
            hub.HandleWatcherError();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        foreach (var hub in _hubs.Values)
        {
            hub.Dispose();
        }
        _hubs.Clear();
    }

    private RootHub GetOrCreateHub(string root)
    {
        var normalizedRoot = Path.GetFullPath(root);
        return _hubs.GetOrAdd(normalizedRoot, path => new RootHub(path, _coalesceMs));
    }

    private static bool IsValidNotification(string runId, string kind, string file)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(file)) return false;
        if (file.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)) return false;
        if (!ValidKinds.Contains(kind)) return false;
        return kind == "active" || (!string.IsNullOrEmpty(runId) && RunIdPattern.IsMatch(runId));
    }

    private static async Task PumpEventsAsync(HttpContext context, ChannelReader<SseFrame> reader)
    {
        var ct = context.RequestAborted;
        var nextPing = DateTimeOffset.UtcNow.AddSeconds(KeepaliveSeconds);

        while (!ct.IsCancellationRequested)
        {
            var wait = nextPing - DateTimeOffset.UtcNow;
            if (wait <= TimeSpan.Zero)
            {
                await WriteSseAsync(context, ": ping\n\n", ct);
                nextPing = DateTimeOffset.UtcNow.AddSeconds(KeepaliveSeconds);
                continue;
            }

            if (!await WaitOrPingAsync(context, reader, wait, ct))
            {
                nextPing = DateTimeOffset.UtcNow.AddSeconds(KeepaliveSeconds);
                continue;
            }

            await DrainFramesAsync(context, reader, ct);
        }
    }

    private static async Task<bool> WaitOrPingAsync(
        HttpContext context,
        ChannelReader<SseFrame> reader,
        TimeSpan wait,
        CancellationToken ct)
    {
        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pingCts.CancelAfter(wait);

        try
        {
            if (!await reader.WaitToReadAsync(pingCts.Token))
            {
                throw new OperationCanceledException(ct);
            }
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await WriteSseAsync(context, ": ping\n\n", ct);
            return false;
        }
    }

    private static async Task DrainFramesAsync(HttpContext context, ChannelReader<SseFrame> reader, CancellationToken ct)
    {
        while (reader.TryRead(out var frame))
        {
            var payload = $"event: {frame.EventName}\ndata: {frame.PayloadJson}\n\n";
            await WriteSseAsync(context, payload, ct);
        }
    }

    private static async Task WriteSseAsync(HttpContext context, string text, CancellationToken ct)
    {
        await context.Response.WriteAsync(text, ct);
        await context.Response.Body.FlushAsync(ct);
    }

    private sealed record SseFrame(string EventName, string PayloadJson);

    private sealed class CoalesceState
    {
        public bool InWindow;
        public bool HasPending;
        public string RunId = string.Empty;
        public string Kind = string.Empty;
        public string File = string.Empty;
    }

    private sealed class RootHub : IDisposable
    {
        private readonly string _root;
        private readonly int _coalesceMs;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Dictionary<string, CoalesceState> _coalesce = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<long, Channel<SseFrame>> _subscribers = new();
        private FileSystemWatcher? _watcher;
        private DateTimeOffset _lastRebuild = DateTimeOffset.MinValue;
        private long _nextSubscriberId;
        private bool _disposed;

        public RootHub(string root, int coalesceMs)
        {
            _root = root;
            _coalesceMs = coalesceMs;
            _watcher = CreateWatcher(root);
        }

        public (long Id, ChannelReader<SseFrame> Reader) Subscribe()
        {
            var id = Interlocked.Increment(ref _nextSubscriberId);
            var channel = Channel.CreateBounded<SseFrame>(new BoundedChannelOptions(SubscriberCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            _subscribers[id] = channel;
            return (id, channel.Reader);
        }

        public void Unsubscribe(long id)
        {
            if (_subscribers.TryRemove(id, out var channel))
            {
                channel.Writer.TryComplete();
            }
        }

        public void Enqueue(string runId, string kind, string file)
        {
            var key = $"{runId}|{kind}|{file}";
            var emitNow = false;

            lock (_gate)
            {
                if (_disposed) return;

                if (!_coalesce.TryGetValue(key, out var state))
                {
                    state = new CoalesceState();
                    _coalesce[key] = state;
                }

                state.RunId = runId;
                state.Kind = kind;
                state.File = file;

                if (!state.InWindow)
                {
                    state.InWindow = true;
                    state.HasPending = false;
                    emitNow = true;
                    _ = RunCoalesceWindowAsync(key);
                }
                else
                {
                    state.HasPending = true;
                }
            }

            if (emitNow)
            {
                Broadcast(CreateChangeFrame(runId, kind, file));
            }
        }

        public void HandleWatcherError()
        {
            lock (_gate)
            {
                if (_disposed) return;
                var now = DateTimeOffset.UtcNow;
                if (now - _lastRebuild < TimeSpan.FromMilliseconds(ErrorBackoffMs)) return;

                _lastRebuild = now;
                DisposeWatcher(_watcher);
                _watcher = CreateWatcher(_root);
            }

            Broadcast(new SseFrame("resync", ResyncPayloadJson));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                DisposeWatcher(_watcher);
                _watcher = null;
                _coalesce.Clear();
            }

            _cts.Cancel();
            _cts.Dispose();

            foreach (var subscriber in _subscribers.Values)
            {
                subscriber.Writer.TryComplete();
            }
            _subscribers.Clear();
        }

        private FileSystemWatcher CreateWatcher(string root)
        {
            if (!Directory.Exists(root))
            {
                Directory.CreateDirectory(root);
            }

            var watcher = new FileSystemWatcher(root)
            {
                InternalBufferSize = WatcherBufferBytes,
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            watcher.Changed += OnWatcherChanged;
            watcher.Created += OnWatcherChanged;
            watcher.Renamed += OnWatcherChanged;
            watcher.Error += OnWatcherError;
            return watcher;
        }

        private void DisposeWatcher(FileSystemWatcher? watcher)
        {
            if (watcher is null) return;
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnWatcherChanged;
            watcher.Created -= OnWatcherChanged;
            watcher.Renamed -= OnWatcherChanged;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }

        private void OnWatcherChanged(object sender, FileSystemEventArgs e)
        {
            if (!TryClassifyPath(_root, e.FullPath, out var runId, out var kind, out var file)) return;
            Enqueue(runId, kind, file);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            HandleWatcherError();
        }

        private async Task RunCoalesceWindowAsync(string key)
        {
            try
            {
                await Task.Delay(_coalesceMs, _cts.Token);
                OnWindowElapsed(key);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void OnWindowElapsed(string key)
        {
            SseFrame? trailingFrame = null;

            lock (_gate)
            {
                if (_disposed || !_coalesce.TryGetValue(key, out var state)) return;

                if (state.HasPending)
                {
                    state.HasPending = false;
                    trailingFrame = CreateChangeFrame(state.RunId, state.Kind, state.File);
                    _ = RunCoalesceWindowAsync(key);
                }
                else
                {
                    state.InWindow = false;
                    _coalesce.Remove(key);
                }
            }

            if (trailingFrame is not null)
            {
                Broadcast(trailingFrame);
            }
        }

        private void Broadcast(SseFrame frame)
        {
            foreach (var subscriber in _subscribers.Values)
            {
                subscriber.Writer.TryWrite(frame);
            }
        }

        private static SseFrame CreateChangeFrame(string runId, string kind, string file)
        {
            var json = JsonSerializer.Serialize(new { runId, kind, file });
            return new SseFrame("change", json);
        }

        private static bool TryClassifyPath(
            string root,
            string fullPath,
            out string runId,
            out string kind,
            out string file)
        {
            runId = string.Empty;
            kind = string.Empty;
            file = Path.GetFileName(fullPath);

            if (string.IsNullOrEmpty(file) || file.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)) return false;

            var parts = Path.GetRelativePath(root, fullPath).Replace('\\', '/').Split('/');
            runId = parts.Length > 1 ? parts[0] : string.Empty;
            kind = ClassifyKind(file, parts);

            if (kind.Length == 0) return false;
            return kind == "active" || RunIdPattern.IsMatch(runId);
        }

        private static string ClassifyKind(string file, string[] parts)
        {
            return file switch
            {
                "state.json" => "state",
                "events.jsonl" => "events",
                "activity.jsonl" => "activity",
                "plan.md" => "plan",
                "_active.json" => "active",
                _ when parts.Length > 2 && parts[1] == "live" && file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) => "live",
                _ => string.Empty
            };
        }
    }
}
