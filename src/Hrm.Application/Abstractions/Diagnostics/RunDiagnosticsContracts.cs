namespace Hrm.Application.Abstractions.Diagnostics;

public sealed record RunCaptureContext(Guid TenantId, Guid ProjectId, Guid WorkRequestId, Guid RunId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> SensitiveValues { get; init; } = Array.Empty<string>();
}
public sealed record TranscriptEvent(long Seq, DateTimeOffset AtUtc, string Kind, string Text);
public sealed record TranscriptPage(IReadOnlyList<TranscriptEvent> Items, long NextSeq, bool HasMore, bool Sealed, bool Truncated);
public sealed record ArtifactInfo(string Name, long SizeBytes, string? Sha256, bool Truncated, long LastSequence, bool Sealed, DateTime UpdatedUtc);

public sealed class RunDiagnosticsOptions
{
    public const string SectionName = "RunDiagnostics";
    public bool Enabled { get; set; }
    public bool CapturePrompt { get; set; } = true;
    public string RootPath { get; set; } = Path.Combine(Path.GetTempPath(), "hrm-run-artifacts");
    public int MaxEventBytes { get; set; } = 16384;
    public int MaxTranscriptBytes { get; set; } = 1024 * 1024;
    public int MaxArtifactBytes { get; set; } = 1024 * 1024;
    public int MaxInputBytes { get; set; } = 4 * 1024 * 1024;
    public int BufferEvents { get; set; } = 128;
    public int FlushMilliseconds { get; set; } = 250;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RootPath) || !Path.IsPathFullyQualified(RootPath)
            || Path.GetFullPath(RootPath).TrimEnd(Path.DirectorySeparatorChar) == Path.GetPathRoot(RootPath)?.TrimEnd(Path.DirectorySeparatorChar)
            || MaxEventBytes is < 512 or > 65536 || MaxTranscriptBytes < MaxEventBytes * 2 || MaxTranscriptBytes > 16 * 1024 * 1024
            || MaxArtifactBytes is < 1024 or > 16 * 1024 * 1024 || MaxInputBytes < MaxArtifactBytes || MaxInputBytes > 32 * 1024 * 1024
            || BufferEvents is < 8 or > 1024 || FlushMilliseconds is < 50 or > 5000)
            throw new ArgumentException("Invalid run diagnostics storage or size limits.");
    }
}

public interface IRunTranscriptSession : IAsyncDisposable
{
    bool Append(string kind, string text);
    Task CompleteAsync(string status);
}
public interface IRunTranscriptWriter
{
    Task<IRunTranscriptSession?> StartAsync(RunCaptureContext context, CancellationToken ct);
    Task<TranscriptPage> ReadAsync(RunCaptureContext context, long after, int take, CancellationToken ct);
}
public interface IArtifactStore
{
    Task<bool> PutTextAsync(RunCaptureContext context, string name, string text, CancellationToken ct);
    Task<Stream?> OpenAsync(RunCaptureContext context, string name, CancellationToken ct);
    Task<IReadOnlyList<ArtifactInfo>> ListAsync(RunCaptureContext context, CancellationToken ct);
    Task DeleteAsync(RunCaptureContext context, string name, CancellationToken ct);
}
public interface IRunArtifactCapture
{
    Task CaptureWorkspaceAsync(RunCaptureContext context, string workspacePath, CancellationToken ct);
    Task CaptureValidationAsync(RunCaptureContext context, object report, CancellationToken ct);
}

/// <summary>Raw output may be observed only after the whole bounded stream is collected. A clipped stream is omitted.</summary>
public static class RunOutputObservation
{
    public static void Notify(Action<string, string>? observer, string kind, string text, bool truncated)
    {
        if (observer is null) return;
        try { observer(kind, truncated ? "[output omitted: capture limit reached]" : text); }
        catch { /* Diagnostics cannot change process execution or cancellation. */ }
    }
}

public static class RunDiagnosticsCapture
{
    public static async Task ValidationAsync(IRunArtifactCapture? capture, RunCaptureContext? context, object report, CancellationToken ct)
    {
        if (capture is null || context is null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try { await capture.CaptureValidationAsync(context, report, timeout.Token).WaitAsync(timeout.Token); }
        catch { /* Optional diagnostics must never alter contract validation or run outcomes. */ }
    }
}
