using System.Text;
using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Gọi mô hình HTTP text-only cho bước tinh chỉnh DAG: không công cụ, không tiến trình, không repo. Chỉ dùng kết nối
/// HTTP đã khai báo, model phải là model T0 đã cấu hình (như preview), giá phải biết trước và dưới hạn mức mỗi lần gọi.
/// </summary>
public sealed class HttpDagRefinerModel(
    IAiConnectionFactory connections,
    IOptions<AiConnectionsOptions> connectionOptions,
    IOptions<DagRefineOptions> options,
    IOptions<RoutingOptions> routing,
    ICostCalculator costs,
    IOutputRedactor redactor
) : IDagRefinerModel
{
    public async Task<DagRefineReply> CompleteAsync(string prompt, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Connection))
            throw new InvalidOperationException("No refine connection is configured.");
        if (
            !connectionOptions.Value.Connections.TryGetValue(o.Connection, out var config)
            || config.Kind != AiConnectionKind.Http
            || !routing.Value.Tiers.TryGetValue(ModelTier.T0, out var cheapest)
            || config.Model != cheapest.Model
        )
            throw new InvalidOperationException(
                "The refine connection must be an HTTP connection using the configured T0 model."
            );

        var bound = costs.Calculate(
            "plan-refine-http",
            config.Model,
            Encoding.UTF8.GetByteCount(prompt),
            o.MaxOutputTokens
        );
        if (bound.CostUsd is not { } usd || usd > o.MaxCostUsd)
            throw new InvalidOperationException(
                "The refine call price is unknown or above its cap."
            );

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
        var result = await connections
            .Get(o.Connection)
            .GenerateAsync(
                new(
                    prompt,
                    Model: config.Model,
                    MaxOutputTokens: o.MaxOutputTokens,
                    Temperature: 0
                ),
                deadline.Token
            )
            .ConfigureAwait(false);
        var actual = costs
            .Calculate(
                "plan-refine-http",
                result.Model ?? config.Model,
                result.Usage?.InputTokens,
                result.Usage?.OutputTokens
            )
            .CostUsd;
        return new DagRefineReply(redactor.Redact(result.Text), actual ?? usd);
    }
}
