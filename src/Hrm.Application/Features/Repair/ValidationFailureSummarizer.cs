using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;

namespace Hrm.Application.Features.Repair;

/// <summary>Only recognized compiler/test diagnostics can request repairs. Raw logs never become prompts/history.</summary>
public sealed class ValidationFailureSummarizer(IOutputRedactor redactor)
    : IValidationFailureSummarizer
{
    private static readonly Regex EnvironmentError = new(
        @"\b(?:NU\d{4}|NETSDK(?:1045|1147|1004|1047)|MSB(?:4236|3644|4019|1009|1003))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200)
    );
    private static readonly string[] EnvironmentMessages =
    [
        "no .NET SDKs",
        "command not found",
        "service index",
        "no test is available",
        "no test was available",
        "out of memory",
        "permission denied",
        "connection refused",
    ];
    private static readonly Regex XunitPrefix = new(
        @"(?m)^\s*\[xUnit\.net [^\]]+\]\s*",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200)
    );
    private static readonly Regex Compiler = new(
        @"(?<file>[^/\\\s:]+\.[A-Za-z0-9]+)\((?<line>\d+)(?:,\d+)?\):\s*error\s+(?<code>(?:CS|FS|BC)\d+):\s*(?<message>[^\r\n]+)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200)
    );
    private static readonly Regex Test = new(
        @"(?:\]\s+|^\s*)Failed\s+(?<test>[^\r\n\[]+)|(?<test>[^\r\n]+)\s+\[FAIL\]",
        RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200)
    );

    public ValidationFailureSummary Summarize(RepairVerification verification, int maxChars)
    {
        if (maxChars is < 256 or > 16000)
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        if (verification.Output.Length > 4 * 1024 * 1024)
            return Create("Validation output exceeded summarization limits.", false, "Environment");
        var text = redactor.Redact(verification.Output);
        if (text.Length > 1024 * 1024)
            text = text[..(1024 * 1024)];
        text = UntrustedData.Sanitize(text);
        text = XunitPrefix.Replace(text, "");
        if (verification.Passed)
            return Create("Validation passed.", true, "Passed");
        if (
            verification.EnvironmentFailure
            || EnvironmentError.IsMatch(text)
            || EnvironmentMessages.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))
        )
            return Create(
                "Validation infrastructure is unavailable; inspect sandbox/SDK/packages/timeouts. Automatic code repair was not attempted.",
                false,
                "Environment"
            );
        var diagnostics = new SortedSet<string>(StringComparer.Ordinal);
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Compiler.Matches(text))
        {
            var file = match.Groups["file"].Value;
            if (!seenFiles.Add(file))
                continue;
            // Drop absolute workspace prefixes, columns, timestamps and project suffixes. Moving a line is not progress.
            var message = match.Groups["message"].Value.Split(" [", 2)[0].Trim();
            diagnostics.Add($"{file}: {match.Groups["code"].Value}: {Limit(message, 500)}");
            if (diagnostics.Count == 20)
                break;
        }
        if (diagnostics.Count == 0)
            foreach (Match match in Test.Matches(text))
            {
                diagnostics.Add("TEST: " + Limit(match.Groups["test"].Value.Trim(), 500));
                if (diagnostics.Count == 20)
                    break;
            }
        return diagnostics.Count == 0
            ? Create(
                "Validation failed without a recognized compiler/test diagnostic; human inspection is required.",
                false,
                "Unknown"
            )
            : Create(string.Join('\n', diagnostics), true, "Code");

        ValidationFailureSummary Create(string summary, bool repairable, string kind)
        {
            summary = Limit(redactor.Redact(summary), maxChars);
            var signature = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + summary)))
                .ToLowerInvariant();
            return new(signature, summary, repairable, kind);
        }
    }

    private static string Limit(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
