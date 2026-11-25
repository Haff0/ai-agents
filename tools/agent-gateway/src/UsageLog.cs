using System.Text.Json;

namespace AgentGateway;

/// <summary>One JSON line per run. Holds routing and usage numbers only, never the prompt or the answer.</summary>
public static class UsageLog
{
    public static void Append(string path, RunResult run, DateTime nowUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var line = JsonSerializer.Serialize(
            new
            {
                atUtc = nowUtc,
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
}
