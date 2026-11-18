using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Prompts;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

public sealed class LlmComplexityTriage : IComplexityTriage
{
    private readonly ITriageModel _model;
    private readonly RoutingOptions _options;
    private readonly IAgentPrompts _prompts;

    public LlmComplexityTriage(
        ITriageModel model,
        IOptions<RoutingOptions> options,
        IAgentPrompts? prompts = null
    )
    {
        _model = model;
        _options = options.Value;
        _prompts = prompts ?? AgentPrompts.Default;
    }

    public async Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TriageTimeoutSeconds)));
            var raw = await _model
                .CompleteAsync(RenderPrompt(input, _prompts), input, cts.Token)
                .WaitAsync(cts.Token)
                .ConfigureAwait(false);
            return Parse(raw);
        }
        catch
        {
            return null;
        }
    }

    public static string BuildPrompt(RoutingInput input) =>
        RenderPrompt(input, AgentPrompts.Default);

    private static string RenderPrompt(RoutingInput input, IAgentPrompts prompts) =>
        prompts
            .Render(
                "triage",
                new Dictionary<string, string>
                {
                    ["title"] = Sanitize(input.Title),
                    ["description"] = Sanitize(input.Description),
                    ["files_scope"] = string.Concat(
                        (input.FilesScope ?? Array.Empty<string>()).Select(f =>
                            "- " + Sanitize(f) + "\n"
                        )
                    ),
                }
            )
            .Text;

    // Chặn mọi biến thể thẻ mở/đóng khối dữ liệu (hoa/thường, khoảng trắng) để nội dung task không thoát khỏi khối.
    private static readonly Regex TaskDataTag = new(
        @"<\s*(/?)\s*task_data\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static string Sanitize(string? s) =>
        TaskDataTag.Replace(s ?? string.Empty, m => $"<\\{m.Groups[1].Value}task_data>");

    public static TriageResult? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var text = raw.Trim();
        if (text.StartsWith("```"))
        {
            var nl = text.IndexOf('\n');
            if (nl < 0)
                return null;
            text = text[(nl + 1)..];
            var end = text.LastIndexOf("```", StringComparison.Ordinal);
            if (end < 0)
                return null;
            text = text[..end].Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (
                !root.TryGetProperty("complexity", out var c)
                || c.ValueKind != JsonValueKind.Number
                || !c.TryGetInt32(out var complexity)
                || complexity < 1
                || complexity > 5
            )
                return null;

            if (!root.TryGetProperty("tier", out var t) || t.ValueKind != JsonValueKind.String)
                return null;
            ModelTier? tier = t.GetString() switch
            {
                "T1" => ModelTier.T1,
                "T2" => ModelTier.T2,
                "T3" => ModelTier.T3,
                "T4" => ModelTier.T4,
                _ => null,
            };
            if (tier is null)
                return null;

            if (!root.TryGetProperty("risk", out var r) || r.ValueKind != JsonValueKind.String)
                return null;
            var risk = r.GetString();
            if (risk is not ("low" or "medium" or "high"))
                return null;

            if (
                !root.TryGetProperty("confidence", out var cf)
                || cf.ValueKind != JsonValueKind.Number
            )
                return null;
            var confidence = cf.GetDouble();
            if (double.IsNaN(confidence) || confidence < 0 || confidence > 1)
                return null;

            var needsDesign = false;
            if (root.TryGetProperty("needs_design", out var nd))
            {
                if (nd.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return null;
                needsDesign = nd.GetBoolean();
            }

            var reasons = new List<string>();
            if (root.TryGetProperty("reasons", out var rs))
            {
                if (rs.ValueKind != JsonValueKind.Array)
                    return null;
                foreach (var item in rs.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        return null;
                    if (reasons.Count < 3)
                        reasons.Add(item.GetString()!);
                }
            }

            return new TriageResult(
                complexity,
                tier.Value,
                risk!,
                needsDesign,
                confidence,
                reasons
            );
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
