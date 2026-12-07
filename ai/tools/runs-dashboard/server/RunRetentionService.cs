using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunsReader;

public sealed record RetentionSummary(int Rotated, int Pruned, long BytesFreed)
{
    public static RetentionSummary None { get; } = new(0, 0, 0);

    public RetentionSummary Add(RetentionSummary other) =>
        new(Rotated + other.Rotated, Pruned + other.Pruned, BytesFreed + other.BytesFreed);
}

// Background sweep of the runs folder. It never prunes task runs; only the CLI (ai/tools/Prune-AiRuns.ps1
// -IncludeCompletedTasks) may do that. Rotation and pruning must keep the same rules as Prune-AiRuns.ps1.
public sealed class RunRetentionService(ReaderOptions options) : BackgroundService
{
    private const string ActivityFile = "activity.jsonl";
    private const string StateFile = "state.json";
    private const string RunningStatus = "running";
    private const int KeepLines = 500;
    private const long DefaultMaxActivityBytes = 10L * 1024 * 1024;
    private const double DefaultRetentionDays = 14;
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);
    private static readonly Regex SessionRunId = new(
        "^_session($|-)",
        RegexOptions.CultureInvariant
    );
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(SweepInterval);
            do
            {
                SweepSafely();
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
    }

    public RetentionSummary RunOnce(DateTimeOffset nowUtc)
    {
        if (!Directory.Exists(options.RunsRoot))
            return RetentionSummary.None;
        var maxBytes = ResolveMaxActivityBytes();
        var retentionAge = ResolveRetentionAge();
        return Directory
            .GetDirectories(options.RunsRoot)
            .Aggregate(
                RetentionSummary.None,
                (total, runDir) => total.Add(ProcessRun(runDir, nowUtc, maxBytes, retentionAge))
            );
    }

    private void SweepSafely()
    {
        try
        {
            RunOnce(DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The runs folder can be briefly unavailable; the next sweep retries.
        }
    }

    private static RetentionSummary ProcessRun(
        string runDir,
        DateTimeOffset nowUtc,
        long maxBytes,
        TimeSpan retentionAge
    )
    {
        try
        {
            var prunedBytes = PruneIfStale(runDir, nowUtc, retentionAge);
            if (prunedBytes is not null)
                return new(0, 1, prunedBytes.Value);
            var rotatedBytes = RotateIfOversized(runDir, nowUtc, maxBytes);
            return rotatedBytes is null ? RetentionSummary.None : new(1, 0, rotatedBytes.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // One locked run must not stop the sweep; it is retried on the next cycle.
            return RetentionSummary.None;
        }
    }

    private static long? PruneIfStale(string runDir, DateTimeOffset nowUtc, TimeSpan retentionAge)
    {
        if (!SessionRunId.IsMatch(Path.GetFileName(runDir)) || IsReparsePoint(runDir))
            return null;
        var facts = ReadStateFacts(runDir);
        if (facts.IsProtected)
            return null;
        var lastWrite = new DateTimeOffset(Directory.GetLastWriteTimeUtc(runDir), TimeSpan.Zero);
        var lastTouched =
            facts.UpdatedAt is { } updatedAt && updatedAt > lastWrite ? updatedAt : lastWrite;
        if (nowUtc - lastTouched <= retentionAge)
            return null;
        var bytes = DirectorySize(runDir);
        Directory.Delete(runDir, recursive: true);
        return bytes;
    }

    private static long? RotateIfOversized(string runDir, DateTimeOffset nowUtc, long maxBytes)
    {
        var activityPath = Path.Combine(runDir, ActivityFile);
        if (!File.Exists(activityPath) || new FileInfo(activityPath).Length <= maxBytes)
            return null;
        // Same named mutex as Enter-AiRunLock in ai/tools/lib/RunState.ps1: appends cannot slip in during rotation.
        using var gate = new Mutex(false, "Local\\AiKitRunState-" + Path.GetFileName(runDir));
        if (!TryAcquire(gate))
            return null;
        try
        {
            return RotateLocked(runDir, activityPath, nowUtc);
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static bool TryAcquire(Mutex gate)
    {
        try
        {
            return gate.WaitOne(LockTimeout);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static long RotateLocked(string runDir, string activityPath, DateTimeOffset nowUtc)
    {
        var originalBytes = new FileInfo(activityPath).Length;
        var archivePath = Path.Combine(
            runDir,
            $"activity.{nowUtc.UtcDateTime:yyyyMMddHHmmss}.jsonl.gz"
        );
        CompressTo(activityPath, archivePath);
        RewriteTail(activityPath, KeepLines);
        return originalBytes - new FileInfo(archivePath).Length - new FileInfo(activityPath).Length;
    }

    private static void CompressTo(string source, string target)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(
            target,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None
        );
        using var gzip = new GZipStream(output, CompressionLevel.Optimal);
        input.CopyTo(gzip);
    }

    private static void RewriteTail(string activityPath, int keepLines)
    {
        var lines = File.ReadAllLines(activityPath, Utf8NoBom)
            .Where(line => line.Length > 0)
            .ToArray();
        var kept = lines.Length > keepLines ? lines[^keepLines..] : lines;
        var content = kept.Length == 0 ? string.Empty : string.Join('\n', kept) + '\n';
        var tempPath = activityPath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tempPath, content, Utf8NoBom);
        File.Move(tempPath, activityPath, overwrite: true);
    }

    private static StateFacts ReadStateFacts(string runDir)
    {
        var statePath = Path.Combine(runDir, StateFile);
        if (!File.Exists(statePath))
            return new(false, null);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statePath, Utf8NoBom));
            var root = document.RootElement;
            var isProtected =
                GetString(root, "status") == RunningStatus
                || IsTrue(root, "needsDecision", "required");
            return new(isProtected, ReadTimestamp(root));
        }
        catch (JsonException)
        {
            // Unparseable state: fall back to folder timestamps, as Prune-AiRuns.ps1 does.
            return new(false, null);
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsTrue(JsonElement element, string parent, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(parent, out var nested)
        && nested.ValueKind == JsonValueKind.Object
        && nested.TryGetProperty(name, out var flag)
        && flag.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? ReadTimestamp(JsonElement root) =>
        DateTimeOffset.TryParse(
            GetString(root, "updatedAt"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var parsed
        )
            ? parsed
            : null;

    private static long DirectorySize(string path) =>
        new DirectoryInfo(path)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Sum(file => file.Length);

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static long ResolveMaxActivityBytes()
    {
        var bytes = ReadPositiveEnv("AI_RUNS_MAX_ACTIVITY_BYTES");
        if (bytes is not null)
            return (long)bytes.Value;
        var megabytes = ReadPositiveEnv("AI_RUNS_MAX_ACTIVITY_MB");
        return megabytes is null ? DefaultMaxActivityBytes : (long)(megabytes.Value * 1024 * 1024);
    }

    private static TimeSpan ResolveRetentionAge() =>
        TimeSpan.FromDays(
            ReadPositiveEnv("AI_RUNS_SESSION_RETENTION_DAYS") ?? DefaultRetentionDays
        );

    private static double? ReadPositiveEnv(string name) =>
        double.TryParse(
            Environment.GetEnvironmentVariable(name),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var value
        )
        && value > 0
            ? value
            : null;

    private sealed record StateFacts(bool IsProtected, DateTimeOffset? UpdatedAt);
}
