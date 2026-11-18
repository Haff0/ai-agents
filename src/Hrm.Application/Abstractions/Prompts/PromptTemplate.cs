using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Hrm.Application.Abstractions.Prompts;

/// <summary>Trusted template text. Values are substituted once; callers delimit/encode untrusted data.</summary>
public sealed class PromptTemplate
{
    internal static readonly Regex Tokens = new(
        @"\{\{\{\{|\}\}\}\}|\{\{([a-z][a-z0-9_]*)\}\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
    );
    private static readonly Regex Identifier = new(
        @"\A[a-z][a-z0-9-]{0,63}/[a-z][a-z0-9-]{0,63}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
    );
    public string Id { get; }
    public int Version { get; }
    public string Body { get; }
    public IReadOnlySet<string> RequiredVariables { get; }

    public PromptTemplate(string id, int version, string body)
    {
        if (!Identifier.IsMatch(id))
            throw new ArgumentException("Template id must be role/name.", nameof(id));
        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));
        if (string.IsNullOrWhiteSpace(body) || body.Length > 262144)
            throw new ArgumentException(
                $"Template {id}.v{version} is empty or exceeds 256 Ki characters.",
                nameof(body)
            );
        var remainder = Tokens.Replace(body, "");
        if (
            remainder.Contains("{{", StringComparison.Ordinal)
            || remainder.Contains("}}", StringComparison.Ordinal)
        )
            throw new ArgumentException(
                $"Template {id}.v{version} has an invalid variable. Use {{{{name}}}} or escape braces with four braces.",
                nameof(body)
            );
        Id = id;
        Version = version;
        Body = body;
        RequiredVariables = Tokens
            .Matches(body)
            .Where(m => m.Groups[1].Success)
            .Select(m => m.Groups[1].Value)
            .ToFrozenSet(StringComparer.Ordinal);
    }
}
