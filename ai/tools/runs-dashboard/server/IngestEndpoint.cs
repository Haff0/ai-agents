using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunsReader;

public sealed class IngestEndpoint(ReaderOptions options, IRunChangeNotifier notifier)
{
    private const int MaxTargetLength = 200;
    private const int MaxDetailLength = 160;
    private const int MaxCallIdLength = 120;
    private const string DefaultRunId = "_session";

    private static readonly Regex SafeRunId = new("^[a-z0-9._-]{1,80}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "read",
        "search",
        "write",
        "shell",
        "invoke",
        "tool",
    };
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object writeGate = new();

    public void Map(WebApplication app) => app.MapPost("/api/ingest/activity", Handle);

    private IResult Handle(ActivityIngestRequest? req)
    {
        var error = Validate(req);
        if (error is not null)
            return Results.Json(new { ok = false, error }, statusCode: 400);

        var runId = NormalizeRunId(req!.RunId);
        var record = BuildRecord(req);
        AppendActivityLine(runId, record);
        notifier.Notify(runId, "activity", "activity.jsonl");
        return Results.Json(new { ok = true, runId });
    }

    private static string? Validate(ActivityIngestRequest? req)
    {
        if (req is null)
            return "Request body is required.";
        if (string.IsNullOrWhiteSpace(req.Category) || !ValidCategories.Contains(req.Category.Trim()))
            return "Invalid category.";
        if (string.IsNullOrWhiteSpace(req.Tool))
            return "Tool is required.";
        return null;
    }

    private string NormalizeRunId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return DefaultRunId;
        var candidate = raw.Trim().ToLowerInvariant();
        if (candidate is "." or ".." || !SafeRunId.IsMatch(candidate))
            return DefaultRunId;
        var root = Path.GetFullPath(options.RunsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, candidate));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? candidate : DefaultRunId;
    }

    private static object BuildRecord(ActivityIngestRequest req) =>
        new
        {
            ts = DateTimeOffset.UtcNow.ToString("o"),
            ai = NullIfEmpty(req.Ai) ?? "unknown",
            agentRole = NullIfEmpty(req.AgentRole),
            model = NullIfEmpty(req.Model),
            category = req.Category.Trim().ToLowerInvariant(),
            tool = req.Tool.Trim(),
            target = SanitizeLine(req.Target, MaxTargetLength),
            detail = req.Detail is null ? null : SanitizeLine(req.Detail, MaxDetailLength),
            sessionId = NullIfEmpty(req.SessionId),
            callId = ClampNullable(req.CallId, MaxCallIdLength),
            phase = NullIfEmpty(req.Phase),
            verdict = NullIfEmpty(req.Verdict),
            status = NullIfEmpty(req.Status),
            durationMs = req.DurationMs is < 0 ? 0 : req.DurationMs,
            exitCode = req.ExitCode,
            source = NullIfEmpty(req.Source) ?? "ingest",
        };

    private void AppendActivityLine(string runId, object record)
    {
        var runDir = Path.Combine(Path.GetFullPath(options.RunsRoot), runId);
        Directory.CreateDirectory(runDir);
        var path = Path.Combine(runDir, "activity.jsonl");
        var bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(record, JsonOptions) + "\n");
        lock (writeGate)
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(bytes);
        }
    }

    private static string SanitizeLine(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var singleLine = SecretMasker.Hide(text).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength];
    }

    private static string? ClampNullable(string? value, int maxLength)
    {
        var trimmed = NullIfEmpty(value);
        if (trimmed is null)
            return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
