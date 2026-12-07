using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunsReader;

/// <summary>Polls transcript files and appends newly observed tool calls.</summary>
public sealed class TranscriptCollector(ReaderOptions options, IRunChangeNotifier notifier) : BackgroundService
{
    private const string OffsetFile = "_collector_offsets.json";
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly Dictionary<string, long> offsets = LoadOffsets(options.RunsRoot);
    private readonly Dictionary<string, HashSet<string>> calls = new(StringComparer.Ordinal);
    private readonly Regex runPattern = new(@"(?:wt-[^\\/]+[\\/]|jt-[^\\/]+[\\/])([a-z]{2,10}-\d{2,6}|plan-\d{3}[a-z0-9-]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Disabled()) return;
        var delay = PollMilliseconds();
        while (!stoppingToken.IsCancellationRequested)
        {
            await PollAsync(stoppingToken);
            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task PollAsync(CancellationToken token)
    {
        foreach (var (ai, directory) in TranscriptDirectories())
        {
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                if (IsRecent(file)) await ReadFileAsync(ai, file, token);
            }
        }
    }

    private async Task ReadFileAsync(string ai, string file, CancellationToken token)
    {
        var key = Path.GetFullPath(file);
        await using var stream = new FileStream(key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!offsets.TryGetValue(key, out var offset))
        {
            offset = Environment.GetEnvironmentVariable("AI_TRANSCRIPT_READ_FROM_START") == "1" ? 0 : stream.Length;
            offsets[key] = offset;
        }
        if (stream.Length < offset) offset = 0;
        stream.Position = offset;
        var bytes = new byte[checked((int)Math.Min(stream.Length - offset, int.MaxValue))];
        var read = await stream.ReadAsync(bytes, token);
        var completeLength = read == 0 ? 0 : Array.LastIndexOf(bytes, (byte)'\n', read - 1) + 1;
        var consumed = offset + completeLength;
        using var buffer = new MemoryStream(bytes, 0, completeLength, false);
        using var reader = new StreamReader(buffer, Encoding.UTF8, true);
        while (await reader.ReadLineAsync(token) is { } line)
        {
            foreach (var activity in Parse(ai, line)) Append(ai, activity);
        }
        offsets[key] = consumed;
        SaveOffsets();
    }

    private static IReadOnlyList<ParsedTranscriptActivity> Parse(string ai, string line) => ai switch
    {
        "codex" => TranscriptParsers.ParseCodex(line), "claude" => TranscriptParsers.ParseClaude(line),
        "agy" => TranscriptParsers.ParseAntigravity(line), _ => []
    };

    private void Append(string ai, ParsedTranscriptActivity item)
    {
        var runId = ResolveRunId(item);
        var seen = SeenCalls(runId);
        if (!string.IsNullOrEmpty(item.CallId) && !seen.Add(item.CallId)) return;
        if (seen.Count > 4000) seen.Remove(seen.First());
        var directory = Path.Combine(options.RunsRoot, runId);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "activity.jsonl");
        var record = new { ts = item.Ts, ai, category = item.Category, tool = item.Tool, target = item.Target, detail = item.Detail, callId = item.CallId, sessionId = item.SessionId, model = item.Model, source = "transcript", status = item.Status };
        File.AppendAllText(path, JsonSerializer.Serialize(record) + "\n", Utf8NoBom);
        notifier.Notify(runId, "activity", "activity.jsonl");
    }

    private HashSet<string> SeenCalls(string runId)
    {
        if (calls.TryGetValue(runId, out var found)) return found;
        found = new HashSet<string>(StringComparer.Ordinal);
        var path = Path.Combine(options.RunsRoot, runId, "activity.jsonl");
        if (File.Exists(path)) foreach (var line in File.ReadLines(path).TakeLast(2000))
            try { using var doc = JsonDocument.Parse(line); if (doc.RootElement.TryGetProperty("callId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } value) found.Add(value); }
            catch (JsonException) { }
        return calls[runId] = found;
    }

    private string ResolveRunId(ParsedTranscriptActivity item)
    {
        var worktrees = Path.Combine(options.RunsRoot, "_worktrees.json");
        var path = item.HintPath ?? item.Cwd ?? "";
        if (File.Exists(worktrees) && path.Length > 0) try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(worktrees, Utf8NoBom));
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var wt = entry.TryGetProperty("worktree", out var wtEl) ? wtEl.GetString() : null;
                    var rid = entry.TryGetProperty("runId", out var ridEl) ? ridEl.GetString() : null;
                    if (!string.IsNullOrEmpty(wt) && !string.IsNullOrEmpty(rid) && path.StartsWith(wt, StringComparison.OrdinalIgnoreCase)) return rid;
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in doc.RootElement.EnumerateObject())
                    if (path.Contains(entry.Name, StringComparison.OrdinalIgnoreCase) || entry.Value.ToString().Contains(path, StringComparison.OrdinalIgnoreCase)) return entry.Name;
            }
        }
        catch (JsonException) { }
        var match = runPattern.Match(path);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : "_session-" + DateTime.UtcNow.ToString("yyyy-MM-dd");
    }

    private IEnumerable<(string Ai, string Directory)> TranscriptDirectories()
    {
        var configured = Environment.GetEnvironmentVariable("AI_TRANSCRIPT_DIRS");
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(ParseDirectory).Where(entry => entry.Directory.Length > 0);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { ("codex", Path.Combine(profile, ".codex", "sessions")), ("claude", Path.Combine(profile, ".claude", "projects")), ("agy", Path.Combine(profile, ".gemini", "antigravity", "brain")) };
    }

    private static (string Ai, string Directory) ParseDirectory(string entry)
    {
        var split = entry.IndexOf(':');
        return split > 0 ? (entry[..split].Trim().ToLowerInvariant(), entry[(split + 1)..].Trim()) : ("", "");
    }

    private static bool IsRecent(string path) => DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= TimeSpan.FromHours(24) || Environment.GetEnvironmentVariable("AI_TRANSCRIPT_DIRS") is not null;
    private static bool Disabled() => Environment.GetEnvironmentVariable("AI_TRANSCRIPT_COLLECTOR") is "0" or "false";
    private static int PollMilliseconds() => int.TryParse(Environment.GetEnvironmentVariable("AI_TRANSCRIPT_POLL_MS"), out var ms) ? Math.Max(200, ms) : 2000;

    private static Dictionary<string, long> LoadOffsets(string runsRoot)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(Path.Combine(runsRoot, OffsetFile), Utf8NoBom)) ?? new(); }
        catch (IOException) { return new(); } catch (JsonException) { return new(); }
    }

    private void SaveOffsets()
    {
        Directory.CreateDirectory(options.RunsRoot);
        var path = Path.Combine(options.RunsRoot, OffsetFile);
        var temporary = path + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, JsonSerializer.Serialize(offsets), Utf8NoBom);
        File.Move(temporary, path, true);
    }
}
