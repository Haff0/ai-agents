using System.Diagnostics;
using System.Text.Json;
using ConnectAI.Abstractions;
using ConnectAI.Catalog;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Reviews;

/// <summary>A bounded, tool-free named HTTP connection; every physical attempt enters the normal cost/resilience ledger.</summary>
public sealed class ReviewCommentModel(
    IAiConnectionFactory connections,
    IOptions<AiConnectionsOptions> connectionOptions,
    IOptions<FollowUpPolicy> options,
    IAgentPrompts prompts,
    IDispatchCostRunner cost,
    IProviderResilience resilience,
    IProjectPolicyProvider policies
) : IReviewCommentModel
{
    /// <summary>Kết nối HTTP đã chọn cho bộ phân loại cùng model và thời gian chờ đã chuẩn hoá.</summary>
    private sealed record Classifier(string Name, string Label, string Model, int TimeoutSeconds);

    public async Task<string> ClassifyAsync(
        ReviewFeedback feedback,
        WorkRequest request,
        CancellationToken ct
    )
    {
        var policy = options.Value;
        if (!policy.ModelClassification)
            return "{\"kind\":\"none\",\"answer\":\"Please clarify the requested change.\"}";
        var classifier = ResolveClassifier(policy);
        await EnsureAllowedAsync(request, classifier.Model, ct);
        var cli = BuildRequest(feedback, classifier);
        using var operation = resilience.BeginOperation();
        var initial = new RoutingDecision(
            ModelTier.T0,
            RoutingSource.Rule,
            classifier.Model,
            classifier.Label,
            Array.Empty<string>(),
            null,
            2
        );
        return await resilience.ExecuteAsync(
            "review-classifier",
            initial,
            (_, token) => AttemptAsync(request, cli, classifier, token),
            (wait, token) => cost.SetProviderWaitAsync(request.Id, wait, token),
            ct
        );
    }

    private Classifier ResolveClassifier(FollowUpPolicy policy)
    {
        if (
            policy.ClassifierConnection is not { } name
            || !connectionOptions.Value.Connections.TryGetValue(name, out var connection)
            || connection.Kind != AiConnectionKind.Http
        )
            throw new InvalidOperationException(
                "Review classifier requires a configured HTTP connection."
            );
        var label = ProviderCatalog.Find(connection.Provider)?.Id ?? connection.Provider;
        var model = string.IsNullOrWhiteSpace(connection.Model)
            ? ProviderCatalog.Find(connection.Provider)?.DefaultModel ?? ""
            : connection.Model;
        return new Classifier(name, label, model, Math.Clamp(connection.TimeoutSeconds, 1, 120));
    }

    private async Task EnsureAllowedAsync(WorkRequest request, string model, CancellationToken ct)
    {
        var settings = await policies.GetEffectiveAsync(request.ProjectId, ct);
        if (
            !settings.AllowNetwork
            || settings.AllowedModels is { } models
                && !models.Contains(model, StringComparer.OrdinalIgnoreCase)
        )
            throw new InvalidOperationException(
                "Project policy does not allow this classifier connection."
            );
    }

    private AiCliRequest BuildRequest(ReviewFeedback feedback, Classifier classifier)
    {
        var prompt = prompts.Render(
            "review-classifier",
            new Dictionary<string, string>
            {
                ["instruction"] = UntrustedData.Instruction,
                ["boundary"] = "DATA-" + Guid.NewGuid().ToString("N"),
                ["feedback_data"] = UntrustedData.Wrap(
                    prompts.EncodeData(JsonSerializer.Serialize(feedback))
                ),
            }
        );
        return new AiCliRequest(
            classifier.Label,
            classifier.Model,
            prompt.Text,
            Path.GetTempPath(),
            TimeSpan.FromSeconds(classifier.TimeoutSeconds)
        )
        {
            PromptTemplateId = prompt.TemplateId,
            PromptTemplateVersion = prompt.TemplateVersion,
        };
    }

    /// <summary>Một lần gọi vật lý qua sổ chi phí; lỗi provider và lỗi bất thường được tách riêng.</summary>
    private async Task<string> AttemptAsync(
        WorkRequest request,
        AiCliRequest cli,
        Classifier classifier,
        CancellationToken token
    )
    {
        var result = await cost.RunAsync(
            cli,
            new(request.Id, null, "$review-classifier", ModelTier.T0, request.ProjectId),
            (r, innerToken) => GenerateAsync(classifier, r, innerToken),
            token
        );
        if (result.ProviderFailure is { } failure)
            throw new ProviderExecutionException(failure, result.AgentRunId, "review-classifier");
        if (result.TimedOut || result.ExitCode != 0)
            throw new InvalidOperationException("Review classifier unavailable.");
        return result.Stdout;
    }

    private async Task<AiCliResult> GenerateAsync(
        Classifier classifier,
        AiCliRequest r,
        CancellationToken token
    )
    {
        var clock = Stopwatch.StartNew();
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
        bounded.CancelAfter(TimeSpan.FromSeconds(classifier.TimeoutSeconds));
        try
        {
            var result = await connections
                .Get(classifier.Name)
                .GenerateAsync(
                    new(r.Prompt, Model: classifier.Model, MaxOutputTokens: 512, Temperature: 0),
                    bounded.Token
                );
            return result.Text.Length > 8192
                ? new AiCliResult(1, "", "", false, clock.Elapsed, false) { Usage = result.Usage }
                : new AiCliResult(0, result.Text, "", false, clock.Elapsed, false)
                {
                    Usage = result.Usage,
                };
        }
        catch (AiProviderException ex)
        {
            return new AiCliResult(1, "", "", false, clock.Elapsed, false)
            {
                ProviderFailure = ex.Failure,
            };
        }
    }
}
