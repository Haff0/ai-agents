using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Laya;
using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Laya;
using Hrm.Infrastructure.Laya;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

/// <summary>
/// Bọc ngoài IComplexityTriage hiện tại: gọi LLM triage như cũ (blocking),
/// đồng thời gọi Laya trong background (fire-and-forget) để ghi shadow log.
/// Zero latency overhead trên critical path.
/// </summary>
public sealed class ShadowingComplexityTriage : IComplexityTriage
{
    private static readonly LayaQuestion TierQuestion = new("choice", ["T1", "T2", "T3", "T4"]);
    private static readonly LayaQuestion RiskQuestion = new("choice", ["low", "medium", "high"]);
    private static readonly LayaQuestion DesignQuestion = new("choice", ["yes", "no"]);
    private static readonly LayaQuestion ComplexityQuestion = new("scale", Range: [1, 5]);

    private readonly IComplexityTriage _inner;
    private readonly ILayaClient _laya;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ShadowingComplexityTriage> _logger;
    private readonly string _modelVersion;

    public ShadowingComplexityTriage(
        IComplexityTriage inner,
        ILayaClient laya,
        IServiceScopeFactory scopeFactory,
        ILogger<ShadowingComplexityTriage> logger,
        IOptions<LayaOptions> options
    )
    {
        _inner = inner;
        _laya = laya;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _modelVersion = options.Value.ModelVersion;
    }

    public async Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct)
    {
        var llmResult = await _inner.TriageAsync(input, ct);

        // Fire-and-forget — không bao giờ throw, không block routing
        _ = Task.Run(() => RunShadowAsync(input, llmResult), CancellationToken.None);

        return llmResult;
    }

    private async Task RunShadowAsync(RoutingInput input, TriageResult? llmResult)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        LayaAskResponse? layaResponse = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            layaResponse = await _laya.AskAsync(
                new LayaAskRequest(
                    BuildState(input),
                    new Dictionary<string, LayaQuestion>
                    {
                        ["tier"] = TierQuestion,
                        ["risk"] = RiskQuestion,
                        ["needs_design"] = DesignQuestion,
                        ["complexity"] = ComplexityQuestion,
                    }
                ),
                cts.Token
            );
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Laya shadow call failed");
        }
        sw.Stop();

        try
        {
            string? layaTier = null;
            double? layaConf = null;
            string? layaRisk = null;
            int? layaComplexity = null;

            if (layaResponse?.Answers is { } answers)
            {
                if (answers.TryGetValue("tier", out var ta))
                {
                    layaTier = ta.Label;
                    layaConf = ta.Probability;
                }
                if (answers.TryGetValue("risk", out var ra))
                    layaRisk = ra.Label;
                if (
                    answers.TryGetValue("complexity", out var ca)
                    && int.TryParse(ca.Label, out var cv)
                )
                    layaComplexity = cv;
            }

            var entry = LayaShadowLog.Create(
                inputHash: ComputeHash(input),
                inputTitle: input.Title ?? string.Empty,
                inputDescription: input.Description ?? string.Empty,
                layaTier: layaTier,
                layaConfidence: layaConf,
                layaRisk: layaRisk,
                layaComplexity: layaComplexity,
                layaDurationMs: sw.ElapsedMilliseconds,
                layaAvailable: layaResponse is not null,
                llmTier: llmResult?.Tier.ToString() ?? "unknown",
                llmConfidence: llmResult?.Confidence,
                modelVersion: _modelVersion
            );

            using var scope = _scopeFactory.CreateScope();
            var shadowLogger = scope.ServiceProvider.GetRequiredService<ILayaShadowLogger>();
            using var logCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await shadowLogger.LogAsync(entry, logCts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Laya shadow log write failed");
        }
    }

    private static string BuildState(RoutingInput input)
    {
        var sb = new StringBuilder();
        sb.Append("Title: ").AppendLine(input.Title);
        sb.Append("Description: ").AppendLine(input.Description);
        if (input.FilesScope is { Count: > 0 } files)
        {
            sb.AppendLine("Files:");
            foreach (var f in files.Take(20))
                sb.Append("- ").AppendLine(f);
        }
        return sb.ToString();
    }

    public static string ComputeHash(RoutingInput input)
    {
        var files = input.FilesScope is { Count: > 0 } fs
            ? string.Join("|", fs.OrderBy(x => x))
            : string.Empty;
        var raw = $"{input.Title}\n{input.Description}\n{files}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }
}
