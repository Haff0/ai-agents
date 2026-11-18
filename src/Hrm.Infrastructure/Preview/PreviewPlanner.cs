using System.Text;
using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Preview;

/// <summary>Optional bounded HTTP planning. Never creates a process, worktree, branch or cost reservation.</summary>
public sealed class PreviewPlanner(
    IAiConnectionFactory connections,
    IOptions<AiConnectionsOptions> connectionOptions,
    IOptions<PreviewOptions> options,
    IOptions<RoutingOptions> routing,
    ICostCalculator costs,
    IOutputRedactor redactor,
    IAgentPrompts prompts
) : IPreviewPlanner
{
    public async Task<PreviewPlanDraft> PlanAsync(
        CreateWorkRequestCommand request,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var fallback = FallbackPlan(request.Mode);
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.PlannerConnection))
            return Local(fallback);
        if (!TryResolveConnection(o.PlannerConnection, settings, out var config))
            return Local(
                fallback,
                "Preview planner must be an allowed HTTP connection using the configured T0 model; local plan used."
            );
        var task = redactor.Redact(
            UntrustedData.Sanitize(request.Title + "\n" + request.Description)
        );
        if (task.Length > o.MaxInputChars)
            return Local(
                fallback,
                "Preview planning input exceeds configured bound; local plan used."
            );
        var prompt = RenderPrompt(task);
        var bound = costs.Calculate(
            "preview-http",
            config.Model,
            Encoding.UTF8.GetByteCount(prompt),
            o.MaxOutputTokens
        );
        if (bound.CostUsd is not { } boundUsd || boundUsd > o.MaxPlanningCostUsd)
            return Local(
                fallback,
                "Preview planning price is unknown or exceeds its per-call cap; local plan used."
            );
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(o.PlannerTimeoutSeconds));
        try
        {
            return await GenerateAsync(config, prompt, fallback, deadline.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
            when (ex
                    is AiProviderException
                        or OperationCanceledException
                        or InvalidOperationException
                        or HttpRequestException
            )
        {
            return new(
                fallback,
                "preview-http",
                null,
                new[] { "Preview planner unavailable; local plan used. Planning cost is unknown." }
            );
        }
    }

    private static string FallbackPlan(string? mode) =>
        "1. Inspect the repository and confirm requirements.\n2. "
        + (
            mode == "analyze"
                ? "Analyze without modifying repository files."
                : "Implement the requested change within existing project policies."
        )
        + "\n3. Run appropriate validation and report evidence, risks and remaining work.";

    private static PreviewPlanDraft Local(string fallback, string? warning = null) =>
        new(
            fallback,
            "deterministic",
            0m,
            warning == null ? Array.Empty<string>() : new[] { warning }
        );

    /// <summary>Connection phải là HTTP, dùng đúng model T0 đã cấu hình và được chính sách project cho phép.</summary>
    private bool TryResolveConnection(
        string name,
        EffectiveProjectSettings settings,
        out AiConnectionOptions config
    )
    {
        config = null!;
        if (
            !connectionOptions.Value.Connections.TryGetValue(name, out var found)
            || found.Kind != AiConnectionKind.Http
            || !routing.Value.Tiers.TryGetValue(ModelTier.T0, out var cheapest)
            || found.Model != cheapest.Model
            || settings.AllowedModels != null
                && !settings.AllowedModels.Contains(found.Model, StringComparer.OrdinalIgnoreCase)
            || settings.AllowedClis != null
                && !settings.AllowedClis.Contains(cheapest.Cli, StringComparer.OrdinalIgnoreCase)
        )
            return false;
        config = found;
        return true;
    }

    private string RenderPrompt(string task) =>
        prompts
            .Render(
                "preview",
                new Dictionary<string, string>
                {
                    ["instruction"] = UntrustedData.Instruction,
                    ["boundary"] = "PREVIEW-" + Guid.NewGuid().ToString("N"),
                    ["task_data"] = prompts.EncodeData(task),
                }
            )
            .Text;

    /// <summary>Gọi model rồi dựng bản nháp: kết quả rỗng/quá lớn thì dùng kế hoạch cục bộ (vẫn có thể đã bị tính phí).</summary>
    private async Task<PreviewPlanDraft> GenerateAsync(
        AiConnectionOptions config,
        string prompt,
        string fallback,
        CancellationToken token
    )
    {
        var o = options.Value;
        var result = await connections
            .Get(o.PlannerConnection!)
            .GenerateAsync(
                new(
                    prompt,
                    Model: config.Model,
                    MaxOutputTokens: o.MaxOutputTokens,
                    Temperature: 0
                ),
                token
            );
        var usage = result.Usage;
        var actual = costs
            .Calculate(
                "preview-http",
                result.Model ?? config.Model,
                usage?.InputTokens,
                usage?.OutputTokens
            )
            .CostUsd;
        var safe = redactor.Redact(UntrustedData.Sanitize(result.Text));
        if (string.IsNullOrWhiteSpace(safe) || safe.Length > 16000)
            return new(
                fallback,
                "preview-http",
                actual,
                new[]
                {
                    "Preview model returned an invalid or oversized plan; local plan used. Planning may have been billed.",
                }
            );
        return new(
            safe,
            "preview-http",
            actual,
            actual == null
                ? new[] { "Preview planning usage/cost is unknown; provider may bill this call." }
                : new[]
                {
                    "Preview planning may be billed separately; no executor spending was reserved.",
                }
        );
    }
}
