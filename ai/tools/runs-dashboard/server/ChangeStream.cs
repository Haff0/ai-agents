using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace RunsReader;

public sealed class ChangeStream
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> recent = new(StringComparer.OrdinalIgnoreCase);

    public async Task WatchAsync(HttpContext context, string root)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        using var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
        var queue = Channel.CreateUnbounded<object>();
        watcher.Changed += (_, e) => Enqueue(e.FullPath);
        watcher.Created += (_, e) => Enqueue(e.FullPath);
        watcher.Renamed += (_, e) => Enqueue(e.FullPath);
        void Enqueue(string path)
        {
            var file = Path.GetFileName(path);
            if (file.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)) return;
            var parts = Path.GetRelativePath(root, path).Replace('\\', '/').Split('/');
            var runId = parts.Length > 1 ? parts[0] : "";
            var kind = file switch { "state.json" => "state", "events.jsonl" => "events", "activity.jsonl" => "activity", "plan.md" => "plan", "_active.json" => "active", _ when parts.Length > 2 && parts[1] == "live" && file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) => "live", _ => "" };
            if (kind.Length == 0 || (kind != "active" && !Regex.IsMatch(runId, "^[A-Za-z0-9._-]{1,80}$"))) return;
            var key = $"{runId}|{kind}|{file}"; var now = DateTimeOffset.UtcNow;
            if (recent.TryGetValue(key, out var last) && now - last < TimeSpan.FromMilliseconds(250)) return;
            recent[key] = now; queue.Writer.TryWrite(new { runId, kind, file });
        }
        var nextPing = DateTimeOffset.UtcNow.AddSeconds(15);
        try
        {
            while (!context.RequestAborted.IsCancellationRequested)
            {
                var read = queue.Reader.WaitToReadAsync(context.RequestAborted).AsTask();
                var delay = Task.Delay(nextPing - DateTimeOffset.UtcNow, context.RequestAborted);
                if (await Task.WhenAny(read, delay) == delay) { await context.Response.WriteAsync(": ping\n\n", context.RequestAborted); await context.Response.Body.FlushAsync(context.RequestAborted); nextPing = DateTimeOffset.UtcNow.AddSeconds(15); continue; }
                if (!await read) break;
                while (queue.Reader.TryRead(out var item)) { await context.Response.WriteAsync($"event: change\ndata: {JsonSerializer.Serialize(item)}\n\n", context.RequestAborted); await context.Response.Body.FlushAsync(context.RequestAborted); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
