using System.Text.Json;

namespace RunsReader;

/// <summary>
/// Shared contracts for Plan 083 so parallel server tracks compile against a single contract without touching Program.cs.
/// </summary>
public interface IRunChangeNotifier
{
    void Notify(string runId, string kind, string file);
}

public sealed record ActivityIngestRequest(
    string RunId,
    string Ai,
    string Category,
    string Tool,
    string Target,
    string? Detail = null,
    string? SessionId = null,
    string? AgentRole = null,
    string? Model = null,
    string? CallId = null,
    string? Phase = null,
    string? Verdict = null,
    string? Status = null,
    int? DurationMs = null,
    int? ExitCode = null,
    string? Source = null
);

public sealed record JsonlSliceResult(
    bool Ok,
    string RunId,
    IReadOnlyList<JsonElement> Items,
    bool HasMore,
    long NextOffset,
    bool Reset
);

public sealed record LiveChunkResult(
    bool Ok,
    string RunId,
    string File,
    bool Exists,
    string Content,
    long NextOffset,
    bool Reset
);
