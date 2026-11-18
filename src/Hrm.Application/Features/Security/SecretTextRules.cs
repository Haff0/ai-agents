using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Security;

namespace Hrm.Application.Features.Security;

public sealed record SecretTextMatch(string RuleId, int Index, int Length, string Fingerprint);

/// <summary>Shared detection rules for scanning and redaction; bounded regex execution.</summary>
public static class SecretTextRules
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, Timeout);

    private static readonly (string Id, Regex Pattern)[] Known =
    {
        (
            "private-key",
            Rx(
                @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|\z)"
            )
        ),
        ("aws-access-key", Rx(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")),
        ("openai-key", Rx(@"\bsk-(?:proj-|live-|test-|ant-)?[A-Za-z0-9_\-]{16,}")),
        ("google-api-key", Rx(@"\bAIza[0-9A-Za-z_\-]{20,}")),
        ("github-token", Rx(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{40,})")),
        ("gitlab-token", Rx(@"\bglpat-[A-Za-z0-9_\-]{20,}")),
        ("slack-token", Rx(@"\bxox[abprs]-[A-Za-z0-9\-]{10,}")),
        ("jwt", Rx(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")),
        ("bearer-token", Rx(@"(?i)\bbearer\s+(?<value>[A-Za-z0-9._~+/=\-]{12,})")),
        (
            "url-credentials",
            Rx(@"\b[A-Za-z][A-Za-z0-9+.\-]*://[^/\s:@""'<>]+:(?<value>[^/\s:@""'<>]{3,})@")
        ),
        (
            "connection-password",
            Rx(
                @"(?i)\b(?:password|passwd|pwd|token|secret|api[_\-]?key|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|auth[_\-]?token)(?:\\?[""'])?\s*[:=]\s*(?:\\?[""'])?(?<value>[^\s""'\\,;{}<>$]{4,})"
            )
        ),
    };
    private static readonly Regex Assignment = Rx(
        @"\b[A-Za-z_][\w.\-]*\s*[:=]\s*[""'](?<value>[A-Za-z0-9_+/=\-]{20,})[""']"
    );
    private static readonly string[] Placeholders =
    {
        "example",
        "changeme",
        "placeholder",
        "redacted",
        "your_",
        "xxxx",
        "dummy",
        "sample",
    };

    public static IReadOnlyList<SecretTextMatch> Find(
        string text,
        IReadOnlyList<SecretRuleOptions>? custom = null
    )
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<SecretTextMatch>();
        var found = new List<SecretTextMatch>();
        foreach (var (id, pattern) in Known)
            Collect(id, pattern, false);
        Collect("high-entropy-assignment", Assignment, true);
        foreach (var rule in custom ?? Array.Empty<SecretRuleOptions>())
            Collect(rule.Id, Rx(rule.Pattern), false);
        return found;

        void Collect(string id, Regex pattern, bool entropy)
        {
            foreach (Match match in pattern.Matches(text))
            {
                var group = match.Groups["value"].Success ? match.Groups["value"] : match.Groups[0];
                if (group.Length == 0)
                    continue;
                var value = group.Value;
                if (
                    entropy
                    && (
                        Placeholders.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase))
                        || Guid.TryParse(value, out _)
                        || Regex.IsMatch(
                            value,
                            @"\A[0-9a-fA-F]{20,}\z",
                            RegexOptions.CultureInvariant,
                            Timeout
                        )
                        || !value.Any(char.IsDigit)
                        || !value.Any(char.IsLetter)
                        || Entropy(value) < 4.0
                    )
                )
                    continue;
                found.Add(new(id, group.Index, group.Length, Fingerprint(value)));
            }
        }
    }

    public static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..8].ToLowerInvariant();

    public static void ValidateRules(IEnumerable<SecretRuleOptions> rules)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (
                !Regex.IsMatch(rule.Id, "^[a-z0-9-]{1,60}$")
                || !seen.Add(rule.Id)
                || string.IsNullOrWhiteSpace(rule.Pattern)
            )
                throw new InvalidOperationException(
                    "Secret scan rule IDs must be unique and patterns nonempty."
                );
            try
            {
                Rx(rule.Pattern);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("Secret scan rule pattern is invalid.");
            }
        }
    }

    private static double Entropy(string value) =>
        value
            .GroupBy(c => c)
            .Sum(g =>
            {
                var p = (double)g.Count() / value.Length;
                return -p * Math.Log2(p);
            });
}
