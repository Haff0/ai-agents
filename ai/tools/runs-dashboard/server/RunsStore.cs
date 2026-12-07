using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RunsReader;

public sealed class RunsStore(ReaderOptions options)
{
    private static readonly Regex SafeRunId = new("^[A-Za-z0-9._-]{1,80}$", RegexOptions.Compiled);
    private static readonly Regex SafeLog = new("^[A-Za-z0-9._-]{1,120}\\.log$", RegexOptions.Compiled);
    private readonly ConcurrentDictionary<string, ActivityCounterState> activityCounters = new(StringComparer.Ordinal);
    public sealed record RunSummary(string UpdatedAt, object Value);

    public object ListRuns()
    {
        var active = ReadJson(Path.Combine(options.RunsRoot, "_active.json"));
        var runs = Directory.Exists(options.RunsRoot)
            ? Directory.GetDirectories(options.RunsRoot).Select(Path.GetFileName).Where(id => id is not null && SafeRunId.IsMatch(id)).Select(id => Summary(id!)).Where(item => item is not null).OrderByDescending(item => item!.UpdatedAt, StringComparer.Ordinal).Select(item => item!.Value).ToArray()
            : [];
        return new { ok = true, runsRoot = options.RunsRoot, active, runs };
    }

    public RunSummary? Summary(string id)
    {
        var dir = Resolve(id);
        if (dir is null || !Directory.Exists(dir)) return null;
        var state = ReadMergedState(id, dir);
        if (state is null) return null;
        var updated = state.Value.TryGetProperty("updatedAt", out var value) ? value.GetString() ?? "" : "";
        return new RunSummary(updated, new { runId = id, state = state.Value, liveLogs = LogNames(dir), hasPlan = File.Exists(Path.Combine(dir, "plan.md")) });
    }

    public object? GetRun(string id)
    {
        var dir = Resolve(id);
        if (dir is null || !Directory.Exists(dir)) return null;
        var state = ReadMergedState(id, dir);
        return state is null ? null : new { ok = true, runId = id, state = state.Value, liveLogs = LogNames(dir), hasPlan = File.Exists(Path.Combine(dir, "plan.md")) };
    }

    public object? Jsonl(string id, string name, int limit, string? before = null, long? afterOffset = null)
    {
        var dir = Resolve(id);
        if (dir is null || !Directory.Exists(dir)) return null;
        var result = IncrementalTailReader.Jsonl(Path.Combine(dir, name), limit, before, afterOffset);
        return new { ok = true, runId = id, items = result.Items, hasMore = result.HasMore, nextOffset = result.NextOffset, reset = result.Reset };
    }

    public object? Plan(string id) { if (!Exists(id, out var dir)) return null; var path = Path.Combine(dir, "plan.md"); return new { ok = true, runId = id, exists = File.Exists(path), content = File.Exists(path) ? Tail(Read(path), 60000) : "" }; }

    public object? Live(string id, string file, int tailChars, long? offset = null)
    {
        if (!SafeLog.IsMatch(file) || !Exists(id, out var dir)) return null;
        var live = Path.GetFullPath(Path.Combine(dir, "live"));
        var path = Path.GetFullPath(Path.Combine(live, file));
        if (!path.StartsWith(live + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        var result = IncrementalTailReader.Live(path, tailChars, offset);
        return new { ok = true, runId = id, file, exists = result.Exists, content = result.Content, nextOffset = result.NextOffset, reset = result.Reset };
    }

    public string? Worktree(string id) { var dir = Resolve(id); var state = dir is null ? null : ReadJson(Path.Combine(dir, "state.json")); return state is { } json && json.TryGetProperty("worktree", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null; }

    private JsonElement? ReadMergedState(string id, string dir)
    {
        var state = ReadJson(Path.Combine(dir, "state.json"));
        if (state is null) return null;
        var activityPath = Path.Combine(dir, "activity.jsonl");
        if (!File.Exists(activityPath)) return state;
        var counter = RefreshActivity(id, activityPath);
        var merged = JsonNode.Parse(state.Value.GetRawText())!.AsObject();
        merged["activityCount"] = counter.Count;
        merged["lastActivity"] = counter.LastActivityJson is null ? null : JsonNode.Parse(counter.LastActivityJson);
        return JsonDocument.Parse(merged.ToJsonString()).RootElement.Clone();
    }

    private ActivityCounterState RefreshActivity(string id, string path)
    {
        var state = activityCounters.GetOrAdd(id, _ => new ActivityCounterState());
        lock (state)
        {
            var length = new FileInfo(path).Length;
            var offset = length < state.LastOffset || length < state.LastLength ? 0 : state.LastOffset;
            if (offset == 0) { state.Count = 0; state.LastActivityJson = null; }
            var lines = IncrementalTailReader.ReadLines(path, offset);
            foreach (var line in lines.Lines) CountActivity(line, state);
            state.LastOffset = lines.NextOffset;
            state.LastLength = lines.Length;
            return state;
        }
    }

    private static void CountActivity(string line, ActivityCounterState state)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            state.Count++;
            var source = document.RootElement;
            if (source.ValueKind != JsonValueKind.Object) return;
            var selected = new JsonObject();
            foreach (var name in new[] { "ts", "ai", "category", "tool", "target" })
                if (source.TryGetProperty(name, out var value)) selected[name] = JsonNode.Parse(value.GetRawText());
            state.LastActivityJson = selected.ToJsonString();
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
    }

    private bool Exists(string id, out string dir) { dir = Resolve(id) ?? ""; return dir.Length > 0 && Directory.Exists(dir); }
    private string? Resolve(string id) { if (!SafeRunId.IsMatch(id)) return null; var root = Path.GetFullPath(options.RunsRoot); var path = Path.GetFullPath(Path.Combine(root, id)); return path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null; }
    private static string[] LogNames(string dir) { var live = Path.Combine(dir, "live"); return Directory.Exists(live) ? Directory.GetFiles(live, "*.log").Select(Path.GetFileName).OfType<string>().Where(name => SafeLog.IsMatch(name)).OrderByDescending(name => File.GetLastWriteTimeUtc(Path.Combine(live, name))).ToArray() : []; }
    private static JsonElement? ReadJson(string path) { try { var text = Read(path); return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text).RootElement.Clone(); } catch (IOException) { return null; } catch (JsonException) { return null; } }
    private static string Read(string path) { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(stream); return reader.ReadToEnd(); }
    private static string Tail(string text, int max) => text.Length <= max ? text : "...[truncated]\n" + text[^max..];

    private sealed class ActivityCounterState
    {
        internal long LastOffset;
        internal long LastLength;
        internal long Count;
        internal string? LastActivityJson;
    }
}
