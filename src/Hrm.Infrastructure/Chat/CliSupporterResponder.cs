using System.Text;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed class CliSupporterResponder(
    IOptions<RocketChatOptions> settings,
    ChatCliBackendGuard guard,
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            var connection = await guard.RequireAsync(timeout.Token);
            var billing = prices.BillingOf(connection.Cli);
            if (billing == CliBilling.PerToken && !prices.IsPriced(connection.Model))
                throw new InvalidOperationException("chat.price_required");
            var prompt = SupporterPrompt.Render(prompts, safety, input);
            var maximumInput = Encoding.UTF8.GetByteCount(prompt) + 512;
            var maximumCost =
                billing == CliBilling.Subscription
                    ? null
                    : prices
                        .Calculate(
                            connection.Cli,
                            connection.Model,
                            maximumInput,
                            options.MaxOutputTokens
                        )
                        .CostUsd;
            if (
                maximumInput > options.MaxContextTokens
                || billing == CliBilling.PerToken
                    && (maximumCost is null || maximumCost > options.MaxTurnUsd)
            )
                throw new InvalidOperationException("chat.input_or_cost_limit");
            var admission = await gate.EnterAsync(
                "haff-cli:" + connection.Cli.ToLowerInvariant(),
                timeout.Token
            );
            using var lease = admission.Lease;
            if (lease is null)
                throw new AiProviderException(
                    admission.Rejection!,
                    null,
                    "chat.provider_unavailable"
                );
            try
            {
                var answer = await factory
                    .Get(options.AiConnection)
                    .GenerateAsync(
                        SupporterPrompt.Request(prompt, connection.Model, options),
                        timeout.Token
                    );
                lease.Report(null, true);
                var actualModel = answer.Model ?? connection.Model;
                var cost =
                    billing == CliBilling.Subscription
                        ? null
                        : answer.Usage?.ReportedCostUsd
                            ?? prices
                                .Calculate(
                                    connection.Cli,
                                    actualModel,
                                    answer.Usage?.InputTokens,
                                    answer.Usage?.OutputTokens
                                )
                                .CostUsd;
                return new(
                    SupporterPrompt.CleanOutput(safety, options, answer.Text),
                    cost,
                    answer.Usage?.InputTokens,
                    answer.Usage?.OutputTokens,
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
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiProviderException(
                new(AiProviderFailureKind.Overloaded),
                null,
                "chat.cli_timeout"
            );
        }
        catch (AiCliToolsCannotBeDisabledException)
        {
            throw new ChatCliBackendUnavailableException();
        }
        catch (Hrm.Infrastructure.Sandbox.SandboxPolicyViolationException)
        {
            throw new ChatCliBackendUnavailableException();
        }
        catch (Hrm.Infrastructure.Sandbox.SandboxUnavailableException)
        {
            throw new ChatCliBackendUnavailableException();
        }
    }
}
