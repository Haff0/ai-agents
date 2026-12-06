using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunsReader;

public sealed class RunsStore(ReaderOptions options)
{
    private static readonly Regex SafeRunId = new("^[A-Za-z0-9._-]{1,80}$", RegexOptions.Compiled);
    private static readonly Regex SafeLog = new("^[A-Za-z0-9._-]{1,120}\\.log$", RegexOptions.Compiled);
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
        var dir = Resolve(id); if (dir is null || !Directory.Exists(dir)) return null;
        var state = ReadJson(Path.Combine(dir, "state.json")); if (state is null) return null;
        var updated = state.Value.TryGetProperty("updatedAt", out var value) ? value.GetString() ?? "" : "";
        return new RunSummary(updated, new { runId = id, state = state.Value, liveLogs = LogNames(dir), hasPlan = File.Exists(Path.Combine(dir, "plan.md")) });
    }

    public object? GetRun(string id)
    {
        var dir = Resolve(id); if (dir is null || !Directory.Exists(dir)) return null;
        var state = ReadJson(Path.Combine(dir, "state.json")); if (state is null) return null;
        return new { ok = true, runId = id, state = state.Value, liveLogs = LogNames(dir), hasPlan = File.Exists(Path.Combine(dir, "plan.md")) };
    }

    public object? Jsonl(string id, string name, int limit, string? before)
    {
        var dir = Resolve(id); if (dir is null || !Directory.Exists(dir)) return null;
        var rows = ReadLines(Path.Combine(dir, name)).Select(ParseLine).Where(item => item.HasValue).Select(item => item!.Value).ToList();
        if (!string.IsNullOrWhiteSpace(before)) rows = rows.Where(item => !item.TryGetProperty("ts", out var ts) || string.CompareOrdinal(ts.GetString(), before) < 0).ToList();
        var selected = rows.TakeLast(Math.Clamp(limit, 1, 1000)).ToArray();
        return new { ok = true, runId = id, items = selected, hasMore = rows.Count > selected.Length };
    }

    public object? Plan(string id) { var dir = Resolve(id); if (dir is null || !Directory.Exists(dir)) return null; var path = Path.Combine(dir, "plan.md"); return new { ok = true, runId = id, exists = File.Exists(path), content = File.Exists(path) ? Tail(Read(path), 60000) : "" }; }
    public object? Live(string id, string file, int tailChars) { if (!SafeLog.IsMatch(file)) return null; var dir = Resolve(id); if (dir is null || !Directory.Exists(dir)) return null; var live = Path.GetFullPath(Path.Combine(dir, "live")); var path = Path.GetFullPath(Path.Combine(live, file)); if (!path.StartsWith(live + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null; return new { ok = true, runId = id, file, exists = File.Exists(path), content = File.Exists(path) ? Tail(Read(path), Math.Clamp(tailChars, 1, 60000)) : "" }; }
    public string? Worktree(string id) { var dir = Resolve(id); var state = dir is null ? null : ReadJson(Path.Combine(dir, "state.json")); return state is { } json && json.TryGetProperty("worktree", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null; }
    private string? Resolve(string id) { if (!SafeRunId.IsMatch(id)) return null; var root = Path.GetFullPath(options.RunsRoot); var path = Path.GetFullPath(Path.Combine(root, id)); return path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null; }
    private static string[] LogNames(string dir) { var live = Path.Combine(dir, "live"); return Directory.Exists(live) ? Directory.GetFiles(live, "*.log").Select(Path.GetFileName).OfType<string>().Where(name => SafeLog.IsMatch(name)).OrderByDescending(name => File.GetLastWriteTimeUtc(Path.Combine(live, name))).ToArray() : []; }
    private static JsonElement? ReadJson(string path) { try { var text = Read(path); return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text).RootElement.Clone(); } catch (IOException) { return null; } catch (JsonException) { return null; } }
    private static string[] ReadLines(string path) { try { return Read(path).Split('\n', StringSplitOptions.RemoveEmptyEntries); } catch (IOException) { return []; } }
    private static JsonElement? ParseLine(string line) { try { return JsonDocument.Parse(line.Trim()).RootElement.Clone(); } catch (JsonException) { return null; } }
    private static string Read(string path) { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(stream, Encoding.UTF8); return reader.ReadToEnd(); }
    private static string Tail(string text, int max) => text.Length <= max ? text : "...[truncated]\n" + text[^max..];
}

