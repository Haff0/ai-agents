using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Infrastructure.Validation;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Security;

public sealed class RegexSecretScanner : ISecretScanner
{
    private readonly SecretScanOptions _options;
    private readonly IOutputRedactor _redactor;

    public RegexSecretScanner(IOptions<SecretScanOptions> options)
    {
        _options = options.Value;
        _redactor = new Hrm.Application.Features.Security.DefaultOutputRedactor(options);
        if (
            !Enum.IsDefined(_options.Action)
            || _options.MaxScanChars < 1
            || _options.MaxScanChars > 8_000_000
        )
            throw new InvalidOperationException("Secret scan action or size limit is invalid.");
        SecretTextRules.ValidateRules(_options.Rules);
        if (
            _options.Allow.Any(a =>
                string.IsNullOrWhiteSpace(a.Path) && string.IsNullOrWhiteSpace(a.Fingerprint)
            )
        )
            throw new InvalidOperationException(
                "Secret scan allowlist entries require a path or fingerprint."
            );
        if (
            _options.Allow.Any(a =>
                a.Fingerprint is not null && !Regex.IsMatch(a.Fingerprint, "^[0-9a-fA-F]{8}$")
            )
        )
            throw new InvalidOperationException(
                "Secret allowlist fingerprints must be eight hex characters."
            );
    }

    public IReadOnlyList<SecretFinding> ScanText(string text, string file = "output")
    {
        if (text.Length > _options.MaxScanChars)
            return new[] { new SecretFinding("scan-size-limit", _redactor.Redact(file), 0, "") };
        try
        {
            return Limit(
                SecretTextRules
                    .Find(text, _options.Rules)
                    .Select(m => new SecretFinding(
                        m.RuleId,
                        file,
                        1 + text.AsSpan(0, m.Index).Count('\n'),
                        m.Fingerprint
                    ))
                    .Where(f => !Allowed(f))
                    .Select(f => f with { File = _redactor.Redact(f.File) }),
                _redactor.Redact(file)
            );
        }
        catch (RegexMatchTimeoutException)
        {
            return new[] { new SecretFinding("scan-timeout", _redactor.Redact(file), 0, "") };
        }
    }

    public IReadOnlyList<SecretFinding> ScanDiff(string patch)
    {
        if (patch.Length > _options.MaxScanChars)
            return new[] { new SecretFinding("scan-size-limit", "diff", 0, "") };
        var found = new List<SecretFinding>();
        var file = "diff";
        var lineNumber = 0;
        var inHunk = false;
        var added = new List<string>();
        var locations = new List<int>();
        foreach (var line in patch.Split('\n'))
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                file = "diff";
                inHunk = false;
            }
            else if (!inHunk && line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                Flush();
                var path = line[4..].TrimEnd('\r');
                if (path.StartsWith('"'))
                {
                    try
                    {
                        path = JsonSerializer.Deserialize<string>(path)!;
                    }
                    catch (JsonException)
                    {
                        found.Add(new("unscannable-path", "diff", 0, ""));
                        continue;
                    }
                }
                file = path.StartsWith("b/", StringComparison.Ordinal) ? path[2..] : path;
                found.AddRange(ScanText(file, file));
                lineNumber = 0;
            }
            else if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                inHunk = true;
                var m = Regex.Match(line, @"\+(\d+)(?:,\d+)? @@");
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out lineNumber))
                    found.Add(new("unscannable-hunk", file, 0, ""));
            }
            else if (line.StartsWith('+'))
            {
                added.Add(line[1..]);
                locations.Add(lineNumber);
                lineNumber++;
            }
            else if (line.StartsWith(' '))
                lineNumber++;
            else if (
                line.StartsWith("Binary files ", StringComparison.Ordinal)
                || line == "GIT binary patch"
            )
                found.Add(new("unscannable-binary", file, 0, ""));
        }
        Flush();
        return Limit(found.Select(f => f with { File = _redactor.Redact(f.File) }), "diff");

        void Flush()
        {
            if (added.Count == 0)
                return;
            found.AddRange(
                ScanText(string.Join('\n', added), file)
                    .Select(f =>
                        f with
                        {
                            Line =
                                f.Line > 0 && f.Line <= locations.Count ? locations[f.Line - 1] : 0,
                        }
                    )
            );
            added.Clear();
            locations.Clear();
        }
    }

    private bool Allowed(SecretFinding f) =>
        _options.Allow.Any(a =>
            (a.Path is null || GlobMatcher.IsMatch(a.Path, f.File))
            && (
                a.Fingerprint is null
                || string.Equals(a.Fingerprint, f.Fingerprint, StringComparison.OrdinalIgnoreCase)
            )
            && (a.RuleId is null || a.RuleId == f.RuleId)
        );

    internal static IReadOnlyList<SecretFinding> Limit(
        IEnumerable<SecretFinding> findings,
        string file
    )
    {
        var first = findings.Distinct().Take(101).ToArray();
        return first.Length <= 100
            ? first
            : first
                .Take(100)
                .Append(new SecretFinding("scan-findings-limit", file, 0, ""))
                .ToArray();
    }
}
