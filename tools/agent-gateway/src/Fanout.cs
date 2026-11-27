using System.Text.Json;
using ConnectAI.Abstractions;

namespace AgentGateway;

/// <summary>One independent request in a jobs file. Give either <c>prompt</c> or <c>promptFile</c>.</summary>
public sealed class FanoutJob
{
    public string Id { get; set; } = string.Empty;
    public string Combo { get; set; } = string.Empty;
    public string? Prompt { get; set; }
    public string? PromptFile { get; set; }
    public string? System { get; set; }
    public string? Sensitivity { get; set; }
}

public sealed class FanoutFile
{
    public int MaxParallel { get; set; } = 3;
    public List<FanoutJob> Jobs { get; set; } = new();
}

public sealed record FanoutJobResult(string Id, RunResult? Result);

public sealed record FanoutReport(
    bool Ok,
    int MaxParallel,
    long TotalMilliseconds,
    IReadOnlyList<FanoutJobResult> Results
);

/// <summary>Runs independent jobs at the same time in one process, so they share one thread-safe state and one set of limits.</summary>
public static class Fanout
{
    public const int HardMaxParallel = 4;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static async Task<int> RunAsync(
        GatewayHost host,
        string jobsPath,
        int? maxParallelOverride,
        Sensitivity defaultSensitivity,
        CancellationToken ct
    )
    {
        var file = Parse(await File.ReadAllTextAsync(jobsPath, ct));
        var state = StateStore.Load(host.StatePath);
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(jobsPath))!;

        var report = await ExecuteAsync(
            host, file, baseDir, maxParallelOverride, defaultSensitivity, state, ct
        );

        StateStore.Save(host.StatePath, state);
        Output.Write(report);
        return report.Ok ? Commands.ExitOk : Commands.ExitAllFailed;
    }

    public static FanoutFile Parse(string json) =>
        JsonSerializer.Deserialize<FanoutFile>(json, ReadOptions)
        ?? throw new GatewayConfigException("The jobs document is empty.");

    /// <summary>Runs the jobs against a state the caller owns and saves; also used by the HTTP server.</summary>
    public static async Task<FanoutReport> ExecuteAsync(
        GatewayHost host,
        FanoutFile file,
        string baseDir,
        int? maxParallelOverride,
        Sensitivity defaultSensitivity,
        GatewayState state,
        CancellationToken ct,
        string? caller = null
    )
    {
        Validate(file, host);
        var parallel = Math.Clamp(maxParallelOverride ?? file.MaxParallel, 1, HardMaxParallel);
        using var gate = new SemaphoreSlim(parallel);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var tasks = file.Jobs.Select(async job =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return (job, result: await RunJobAsync(host, job, baseDir, defaultSensitivity, state, ct));
            }
            finally
            {
                gate.Release();
            }
        });
        var done = await Task.WhenAll(tasks);

        foreach (var (_, result) in done.Where(d => d.result is not null))
            UsageLog.Append(host.UsagePath, result!, DateTime.UtcNow, caller);

        return new FanoutReport(
            done.All(d => d.result?.Ok == true),
            parallel,
            watch.ElapsedMilliseconds,
            done.Select(d => new FanoutJobResult(d.job.Id, d.result)).ToList()
        );
    }

    private static async Task<RunResult?> RunJobAsync(
        GatewayHost host,
        FanoutJob job,
        string baseDir,
        Sensitivity defaultSensitivity,
        GatewayState state,
        CancellationToken ct
    )
    {
        var prompt =
            job.PromptFile is { } path
                ? await File.ReadAllTextAsync(Path.Combine(baseDir, path), ct)
                : job.Prompt!;
        var declared = Enum.TryParse<Sensitivity>(job.Sensitivity, true, out var value)
            ? value
            : defaultSensitivity;
        var options = host.Options.Policy;
        var policy = PolicyGuard.Context(options, declared, prompt);

        // A too-long prompt is a policy block for this job only; the other jobs still run.
        if (PolicyGuard.PromptTooLong(prompt, options) is { } tooLong)
            return new RunResult(
                false, job.Combo, policy.Effective, policy.EscalatedBySecretScan, true,
                null, null, null, null, null,
                new[] { new Attempt("-", "skipped", tooLong, 0) }, 0
            );

        return await host.Executor.RunAsync(
            new RunInput(
                job.Combo,
                host.GetCombo(job.Combo),
                new AiTextRequest(prompt, job.System, null, null),
                policy
            ),
            state,
            ct
        );
    }

    private static void Validate(FanoutFile file, GatewayHost host)
    {
        if (file.Jobs.Count == 0)
            throw new GatewayConfigException("The jobs file has no jobs.");
        var duplicate = file.Jobs.GroupBy(j => j.Id).FirstOrDefault(g => g.Key.Length == 0 || g.Count() > 1);
        if (duplicate is not null)
            throw new GatewayConfigException($"Job ids must be present and unique (problem: '{duplicate.Key}').");
        foreach (var job in file.Jobs)
        {
            if ((job.Prompt is null) == (job.PromptFile is null))
                throw new GatewayConfigException($"Job '{job.Id}' needs exactly one of prompt or promptFile.");
            host.GetCombo(job.Combo);
        }
    }
}
