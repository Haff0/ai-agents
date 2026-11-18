using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Prompts;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

/// <summary>Triage model backed by the T0 tier CLI (fast, cheap model). Returns the model's text answer.</summary>
public sealed class CliTriageModel : ITriageModel
{
    private readonly IAiCliRunner _runner;
    private readonly RoutingOptions _options;
    private readonly IServiceScopeFactory? _scopes;
    private readonly IAgentPrompts _prompts;
    private readonly IProviderResilience? _providerResilience;
    private readonly IAiConnectionFactory? _connections;

    public CliTriageModel(
        IAiCliRunner runner,
        IOptions<RoutingOptions> options,
        IServiceScopeFactory? scopes = null,
        IAgentPrompts? prompts = null,
        IProviderResilience? providerResilience = null,
        IAiConnectionFactory? connections = null
    )
    {
        _connections = connections;
        _runner = runner;
        _options = options.Value;
        _scopes = scopes;
        _prompts = prompts ?? AgentPrompts.Default;
        _providerResilience = providerResilience;
    }

    public Task<string> CompleteAsync(string prompt, RoutingInput input, CancellationToken ct) =>
        ExecuteAsync(prompt, input, ct);

    public Task<string> CompleteAsync(string prompt, CancellationToken ct) =>
        ExecuteAsync(prompt, null, ct);

    private async Task<string> ExecuteAsync(
        string prompt,
        RoutingInput? input,
        CancellationToken ct
    )
    {
        if (!string.IsNullOrWhiteSpace(_options.TriageConnection) && _connections is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TriageTimeoutSeconds)));
            var generated = await _connections
                .Get(_options.TriageConnection)
                .GenerateAsync(new AiTextRequest(prompt), timeout.Token);
            return generated.Text.Trim();
        }

        var tier = _options.Tiers[ModelTier.T0];
        var initial = new RoutingDecision(
            ModelTier.T0,
            RoutingSource.Rule,
            tier.Model,
            tier.Cli,
            Array.Empty<string>(),
            null,
            tier.TimeoutMinutes,
            input?.Policy
        );
        async Task<string> Invoke(RoutingDecision actual, CancellationToken token)
        {
            var cliRequest = CreateRequest(
                new TierOptions { Cli = actual.Cli, Model = actual.Model },
                prompt
            );
            AiCliResult result;
            if (_scopes is not null && input?.CostContext is { } context)
            {
                using var scope = _scopes.CreateScope();
                scope
                    .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                    .SetTenant(context.TenantId, "triage");
                result = await scope
                    .ServiceProvider.GetRequiredService<IDispatchCostRunner>()
                    .RunAsync(
                        cliRequest,
                        new DispatchCostContext(
                            context.WorkRequestId,
                            context.PlanId,
                            "$triage",
                            actual.Tier,
                            context.ProjectId,
                            TriggerSource: RunTriggerSources.Triage
                        ),
                        token
                    );
            }
            else
                result = await _runner.RunAsync(cliRequest, token);
            if (result.ProviderFailure is { } failure)
                throw new ProviderExecutionException(failure, result.AgentRunId, "triage");
            if (result.TimedOut || result.ExitCode != 0)
                throw new InvalidOperationException("Triage CLI failed.");
            return ExtractText(result.Stdout);
        }
        async Task Wait(ProviderWait wait, CancellationToken token)
        {
            if (_scopes is null || input?.CostContext is not { } context)
                return;
            using var scope = _scopes.CreateScope();
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(context.TenantId, "triage");
            await scope
                .ServiceProvider.GetRequiredService<IDispatchCostRunner>()
                .SetProviderWaitAsync(context.WorkRequestId, wait, token);
        }
        return _providerResilience is null
            ? await Invoke(initial, ct)
            : await _providerResilience.ExecuteAsync("triage", initial, Invoke, Wait, ct);
    }

    private AiCliRequest CreateRequest(TierOptions tier, string prompt)
    {
        var template = _prompts.Get("triage");
        return _prompts.ApplyProfile(
            "triage",
            new RenderedPrompt(prompt, template.Id, template.Version),
            new AiCliRequest(
                tier.Cli,
                tier.Model,
                prompt,
                Path.GetTempPath(),
                TimeSpan.FromSeconds(Math.Max(1, _options.TriageTimeoutSeconds))
            )
        );
    }

    /// <summary>`claude --output-format json` wraps the answer in {"result": "..."}; other CLIs print plain text.</summary>
    public static string ExtractText(string stdout)
    {
        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('{'))
            return trimmed;
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (
                doc.RootElement.TryGetProperty("result", out var r)
                && r.ValueKind == JsonValueKind.String
            )
                return r.GetString() ?? string.Empty;
        }
        catch (JsonException) { }
        return trimmed;
    }
}
