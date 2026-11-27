using System.Text.Json;

namespace AgentGateway;

/// <summary>One JSON line per run. Holds routing and usage numbers only, never the prompt or the answer.</summary>
public static class UsageLog
{
    public static void Append(string path, RunResult run, DateTime nowUtc, string? caller = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var line = JsonSerializer.Serialize(
            new
            {
                atUtc = nowUtc,
                caller,
                run.Combo,
                run.Ok,
                run.Sensitivity,
                run.EscalatedBySecretScan,
                run.PolicyBlocked,
                run.Connection,
                run.Tier,
                run.Model,
                run.Usage,
                attempts = run.Attempts.Count,
                run.TotalMilliseconds,
            },
            Output.Options
        );
        File.AppendAllText(path, line + Environment.NewLine);
    }

    /// <summary>A call that was turned away before any provider was reached.</summary>
    public static void AppendRefusal(
        string path,
        CallerInfo caller,
        string endpoint,
        string reason,
        DateTime nowUtc
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var line = JsonSerializer.Serialize(
            new
            {
                atUtc = nowUtc,
                caller = caller.Name,
                depth = caller.DepthValid ? caller.Depth : (int?)null,
                endpoint,
                ok = false,
                refused = reason,
            },
            Output.Options
        );
        File.AppendAllText(path, line + Environment.NewLine);
    }
}
