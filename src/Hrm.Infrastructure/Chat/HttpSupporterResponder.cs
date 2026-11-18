using System.Text;
using ConnectAI.Abstractions;
using ConnectAI.Resilience;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

/// <summary>HTTP text only. No CLI, shell, tools, workspace or repository interfaces are available here.</summary>
public sealed class HttpSupporterResponder(
    IOptions<RocketChatOptions> settings,
    IOptions<AiConnectionsOptions> connections,
    IAiConnectionFactory factory,
    IAgentPrompts prompts,
    ChatSafety safety,
    ICostCalculator prices,
    IProviderGate gate
) : ISupporterResponder
{
    public async Task<SupporterAnswer> RespondAsync(SupporterInput input, CancellationToken ct)
    {
        var options = settings.Value;
        if (
            !connections.Value.Connections.TryGetValue(options.AiConnection, out var connection)
            || connection.Kind != AiConnectionKind.Http
        )
            throw new InvalidOperationException("chat.http_backend_required");
        var model = connection.Model;
        if (!prices.IsPriced(model) || prices.BillingOf("haff-http") != CliBilling.PerToken)
            throw new InvalidOperationException("chat.price_required");
        var prompt = SupporterPrompt.Render(prompts, safety, input);
        var maximumInput = Encoding.UTF8.GetByteCount(prompt) + 512;
        var maximumCost = prices
            .Calculate("haff-http", model, maximumInput, options.MaxOutputTokens)
            .CostUsd;
        if (
            maximumInput > options.MaxContextTokens
            || maximumCost is null
            || maximumCost > options.MaxTurnUsd
        )
            throw new InvalidOperationException("chat.input_or_cost_limit");
        var admission = await gate.EnterAsync("haff-http", ct);
        using var lease = admission.Lease;
        if (lease is null)
            throw new AiProviderException(admission.Rejection!, null, "chat.provider_unavailable");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            var answer = await factory
                .Get(options.AiConnection)
                .GenerateAsync(SupporterPrompt.Request(prompt, model, options), timeout.Token);
            lease.Report(null, true);
            var output = SupporterPrompt.CleanOutput(safety, options, answer.Text);
            var usage = answer.Usage;
            var actualModel = answer.Model ?? model;
            var cost =
                usage?.ReportedCostUsd
                ?? prices
                    .Calculate("haff-http", actualModel, usage?.InputTokens, usage?.OutputTokens)
                    .CostUsd;
            return new(
                output,
                cost,
                usage?.InputTokens,
                usage?.OutputTokens,
                actualModel,
                SupporterPrompt.Hash(prompt)
            );
        }
        catch (AiProviderException ex)
        {
            lease.Report(ex.Failure, false);
            throw;
        }
        catch
        {
            lease.Report(new AiProviderFailure(AiProviderFailureKind.Overloaded), false);
            throw;
        }
    }
}
