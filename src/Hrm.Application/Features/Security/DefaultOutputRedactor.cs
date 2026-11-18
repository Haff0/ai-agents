using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Security;

public sealed class DefaultOutputRedactor : IOutputRedactor
{
    private readonly IReadOnlyList<SecretRuleOptions> _rules;

    public DefaultOutputRedactor(IOptions<SecretScanOptions>? options = null)
    {
        _rules = options?.Value.Rules ?? new List<SecretRuleOptions>();
        SecretTextRules.ValidateRules(_rules);
    }

    public string Redact(string? text) => Scrub(text, _rules);

    public static string RedactDefault(string? text) =>
        Scrub(text, Array.Empty<SecretRuleOptions>());

    private static string Scrub(string? text, IReadOnlyList<SecretRuleOptions> rules)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;
        // Environment values are never copied to diagnostics or configuration.
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var name = e.Key?.ToString()?.ToUpperInvariant() ?? "";
            if (
                e.Value is string value
                && value.Length >= 8
                && new[] { "API_KEY", "TOKEN", "SECRET", "PASSWORD" }.Any(name.Contains)
            )
                text = text.Replace(value, SecretRedactor.Mask, StringComparison.Ordinal);
        }
        IReadOnlyList<SecretTextMatch> matches;
        try
        {
            matches = SecretTextRules.Find(text, rules);
        }
        catch (RegexMatchTimeoutException)
        {
            return SecretRedactor.Mask;
        }
        var ranges = new List<(int Start, int End)>();
        foreach (var match in matches.OrderBy(m => m.Index))
        {
            var end = match.Index + match.Length;
            if (ranges.Count > 0 && match.Index <= ranges[^1].End)
                ranges[^1] = (ranges[^1].Start, Math.Max(end, ranges[^1].End));
            else
                ranges.Add((match.Index, end));
        }
        var output = new StringBuilder();
        var cursor = 0;
        foreach (var (start, end) in ranges)
        {
            output.Append(text, cursor, start - cursor).Append(SecretRedactor.Mask);
            cursor = end;
        }
        output.Append(text, cursor, text.Length - cursor);
        return output.ToString();
    }
}
