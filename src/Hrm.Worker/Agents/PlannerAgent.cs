using System.Diagnostics;
using ConnectAI.Catalog;
using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.Security;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker.Agents;

/// <summary>Bound from <c>Agents:Planner</c>. The connection is mandatory: there is no default provider (plan 041).</summary>
public sealed class PlannerOptions
{
    public const string SectionName = "Agents:Planner";

    /// <summary>Name of an <c>AiConnections</c> entry (HTTP API of any provider, or an AI CLI).</summary>
    public string? Connection { get; set; }
}

public sealed class PlannerAgent : IPlannerAgent
{
    private readonly IAiConnectionFactory _connections;
    private readonly PlannerOptions _options;
    private readonly AiConnectionsOptions _connectionOptions;
    private readonly ILogger<PlannerAgent> _logger;
    private readonly IOutputRedactor _redactor;
    private readonly IAgentPrompts _prompts;
    private readonly IDispatchCostRunner? _cost;
    private readonly IProviderResilience? _resilience;

    public PlannerAgent(
        IAiConnectionFactory connections,
        IOptions<PlannerOptions> options,
        IOptions<AiConnectionsOptions> connectionOptions,
        ILogger<PlannerAgent> logger,
        IOutputRedactor? redactor = null,
        IAgentPrompts? prompts = null,
        IDispatchCostRunner? cost = null,
        IProviderResilience? resilience = null
    )
    {
        _connections = connections;
        _options = options.Value;
        _connectionOptions = connectionOptions.Value;
        _logger = logger;
        _redactor = redactor ?? new DefaultOutputRedactor();
        _prompts = prompts ?? AgentPrompts.Default;
        _cost = cost;
        _resilience = resilience;
    }

    public async Task<string> CreatePlanAsync(WorkRequest request, CancellationToken ct = default)
    {
        _logger.LogInformation("Planner: generating plan for '{Title}'", request.Title);
        var name =
            _options.Connection
            ?? throw new InvalidOperationException(
                $"{PlannerOptions.SectionName}:Connection is not configured."
            );
        var client = _connections.Get(name);
        var connection = _connectionOptions.Connections[name];
        var (label, model) = Describe(connection);

        var cliRequest = BuildRequest(request, connection, label, model);
        Task<string> Attempt(RoutingDecision decision, CancellationToken token) =>
            AttemptAsync(client, request, cliRequest, token);
        Task Wait(ProviderWait wait, CancellationToken token) => WaitAsync(request, wait, token);

        var initial = new RoutingDecision(
            ModelTier.T1,
            RoutingSource.Rule,
            model,
            label,
            Array.Empty<string>(),
            null,
            Math.Max(1, (connection.TimeoutSeconds + 59) / 60)
        );
        var text = _resilience is null
            ? await Attempt(initial, ct)
            : await _resilience.ExecuteAsync("planner", initial, Attempt, Wait, ct);
        return _redactor.Redact(UntrustedData.Sanitize(text));
    }

    private AiCliRequest BuildRequest(
        WorkRequest request,
        AiConnectionOptions connection,
        string label,
        string model
    )
    {
        var prompt = _prompts.Render(
            "planner",
            new Dictionary<string, string>
            {
                ["instruction"] = UntrustedData.Instruction,
                ["task_data"] = UntrustedData.Wrap(
                    _redactor.Redact($"Title: {request.Title}\nDescription: {request.Description}")
                ),
            }
        );

        return new AiCliRequest(
            label,
            model,
            prompt.Text.TrimEnd('\n'),
            Path.GetTempPath(),
            TimeSpan.FromSeconds(Math.Max(1, connection.TimeoutSeconds))
        )
        {
            PromptTemplateId = prompt.TemplateId,
            PromptTemplateVersion = prompt.TemplateVersion,
        };
    }

    /// <summary>Một lần gọi planner qua sổ chi phí (nếu có); lỗi provider và lỗi thường được tách riêng.</summary>
    private async Task<string> AttemptAsync(
        ConnectAI.Abstractions.ITextGenerationClient client,
        WorkRequest request,
        AiCliRequest cliRequest,
        CancellationToken token
    )
    {
        Task<AiCliResult> Execute(AiCliRequest r, CancellationToken t) =>
            GenerateAsync(client, r, t);
        var result = _cost is null
            ? await Execute(cliRequest, token)
            : await _cost.RunAsync(
                cliRequest,
                new DispatchCostContext(
                    request.Id,
                    null,
                    "$planner",
                    ModelTier.T1,
                    request.ProjectId,
                    TriggerSource: RunTriggerSources.Planner
                ),
                Execute,
                token
            );
        if (result.ProviderFailure is { } failure)
            throw new ProviderExecutionException(failure, result.AgentRunId, "planner");
        if (result.TimedOut || result.ExitCode != 0)
            throw new InvalidOperationException("Planner failed.");
        return result.Stdout;
    }

    private static async Task<AiCliResult> GenerateAsync(
        ConnectAI.Abstractions.ITextGenerationClient client,
        AiCliRequest r,
        CancellationToken token
    )
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var generated = await client.GenerateAsync(
                new AiTextRequest(r.Prompt, Model: r.Model),
                token
            );
            return new AiCliResult(0, generated.Text, string.Empty, false, clock.Elapsed, false)
            {
                Usage = generated.Usage,
            };
        }
        catch (AiProviderException ex)
        {
            // Structured failure only; the message (already filtered) is not carried into the ledger.
            return new AiCliResult(1, string.Empty, string.Empty, false, clock.Elapsed, false)
            {
                ProviderFailure = ex.Failure,
            };
        }
    }

    private async Task WaitAsync(WorkRequest request, ProviderWait wait, CancellationToken token)
    {
        if (_cost is not null)
            await _cost.SetProviderWaitAsync(request.Id, wait, token);
    }

    /// <summary>Ledger label (CLI key or provider id) and model of the connection.</summary>
    private static (string Label, string Model) Describe(AiConnectionOptions c)
    {
        if (c.Kind == AiConnectionKind.Cli)
            return (c.Cli, c.Model);
        var info = ProviderCatalog.Find(c.Provider);
        return (
            info?.Id ?? c.Provider,
            string.IsNullOrWhiteSpace(c.Model) ? info?.DefaultModel ?? string.Empty : c.Model
        );
    }
}
