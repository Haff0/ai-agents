using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentGateway;

/// <summary>
/// Strictly read-only reader for AiKit task runs under %LOCALAPPDATA%\AiKit\runs (override: AI_RUNS_DIR).
/// Never allows path traversal and opens files with FileShare.ReadWrite so live PowerShell writers never block.
/// </summary>
public static class RunsStore
{
    private static readonly Regex SafeRunId = new("^[A-Za-z0-9._-]{1,80}$", RegexOptions.Compiled);
    private static readonly Regex SafeLogName = new("^[A-Za-z0-9._-]{1,120}\\.log$", RegexOptions.Compiled);

    public static string RunsRoot()
    {
        var fromEnv = Environment.GetEnvironmentVariable("AI_RUNS_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return Path.GetFullPath(fromEnv);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.GetFullPath(Path.Combine(local, "AiKit", "runs"));
    }

    public static string? LoadDashboardHtml()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("AgentGateway.src.RunsDashboard.html");
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static object ListRuns()
    {
        var root = RunsRoot();
        var active = ReadJsonElement(Path.Combine(root, "_active.json"));
        var items = new List<(string UpdatedAt, object Summary)>();

        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                var id = Path.GetFileName(dir);
                if (!SafeRunId.IsMatch(id))
                    continue;
                var statePath = Path.Combine(dir, "state.json");
                var state = ReadJsonElement(statePath);
                if (state is null)
                    continue;
                var updated = TryGetString(state.Value, "updatedAt") ?? "";
                var liveLogs = ListLiveLogNames(dir);
                items.Add(
                    (
                        updated,
                        new
                        {
                            runId = id,
                            state = state.Value,
                            liveLogs,
                            hasPlan = File.Exists(Path.Combine(dir, "plan.md")),
                        }
                    )
                );
            }
        }

        var ordered = items
            .OrderByDescending(x => x.UpdatedAt, StringComparer.Ordinal)
            .Select(x => x.Summary)
            .ToList();

        return new
        {
            ok = true,
            runsRoot = root,
            active,
            runs = ordered,
        };
    }

    public static object? GetRun(string runId)
    {
        var dir = ResolveRunDir(runId);
        if (dir is null || !Directory.Exists(dir))
            return null;
        var state = ReadJsonElement(Path.Combine(dir, "state.json"));
        if (state is null)
            return null;
        return new
        {
            ok = true,
            runId,
            state = state.Value,
            liveLogs = ListLiveLogNames(dir),
            hasPlan = File.Exists(Path.Combine(dir, "plan.md")),
        };
    }

    public static object? ReadJsonlTail(string runId, string fileName, int limit = 250)
    {
        if (fileName is not ("events.jsonl" or "activity.jsonl"))
            return null;
        var dir = ResolveRunDir(runId);
        if (dir is null || !Directory.Exists(dir))
            return null;
        var path = Path.Combine(dir, fileName);
        var items = new List<JsonElement>();
        if (File.Exists(path))
        {
            var raw = ReadSharedText(path);
            var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var start = Math.Max(0, lines.Length - Math.Clamp(limit, 1, 1000));
            for (var i = start; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.StartsWith('{'))
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    items.Add(doc.RootElement.Clone());
                }
                catch { }
            }
        }
        return new { ok = true, runId, items };
    }

    public static object? ReadPlan(string runId)
    {
        var dir = ResolveRunDir(runId);
        if (dir is null || !Directory.Exists(dir))
            return null;
        var path = Path.Combine(dir, "plan.md");
        if (!File.Exists(path))
            return new { ok = true, runId, exists = false, content = "" };
        var content = TrimTail(ReadSharedText(path), 60_000);
        return new { ok = true, runId, exists = true, content };
    }

    public static object? ReadLiveLog(string runId, string logName)
    {
        if (!SafeLogName.IsMatch(logName))
            return null;
        var dir = ResolveRunDir(runId);
        if (dir is null || !Directory.Exists(dir))
            return null;
        var liveDir = Path.GetFullPath(Path.Combine(dir, "live"));
        var full = Path.GetFullPath(Path.Combine(liveDir, logName));
        if (!full.StartsWith(liveDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!File.Exists(full))
            return new { ok = true, runId, file = logName, exists = false, content = "" };
        var content = TrimTail(ReadSharedText(full), 60_000);
        return new { ok = true, runId, file = logName, exists = true, content };
    }

    private static string? ResolveRunDir(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || !SafeRunId.IsMatch(runId))
            return null;
        var root = RunsRoot();
        var full = Path.GetFullPath(Path.Combine(root, runId));
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static List<string> ListLiveLogNames(string runDir)
    {
        var liveDir = Path.Combine(runDir, "live");
        if (!Directory.Exists(liveDir))
            return new List<string>();
        return Directory
            .GetFiles(liveDir, "*.log")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => f.Name)
            .Where(n => SafeLogName.IsMatch(n))
            .ToList();
    }

    private static JsonElement? ReadJsonElement(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var text = ReadSharedText(path);
            if (string.IsNullOrWhiteSpace(text))
                return null;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string ReadSharedText(string path)
    {
        using var fs = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object
        && obj.TryGetProperty(name, out var prop)
        && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string TrimTail(string text, int maxChars) =>
        text.Length <= maxChars ? text : "...[truncated]\n" + text[^maxChars..];
}
