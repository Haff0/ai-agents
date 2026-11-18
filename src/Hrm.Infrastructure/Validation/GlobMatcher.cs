using System.Text;
using System.Text.RegularExpressions;

namespace Hrm.Infrastructure.Validation;

/// <summary>Minimal glob: "**" any depth, "*" within a segment, "?" one non-separator char. Case-sensitive, '/' separators.</summary>
public static class GlobMatcher
{
    public static bool IsMatch(string pattern, string path)
    {
        if (string.IsNullOrEmpty(pattern) || path is null)
            return false;
        return ToRegex(pattern).IsMatch(Normalize(path));
    }

    public static bool IsMatchAny(IEnumerable<string> patterns, string path) =>
        patterns.Any(p => IsMatch(p, path));

    private static string Normalize(string p)
    {
        p = p.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        return p;
    }

    internal static Regex ToRegex(string pattern)
    {
        pattern = Normalize(pattern);
        if (pattern.EndsWith('/'))
            pattern += "**";
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        sb.Append("(?:.*/)?");
                    }
                    else
                        sb.Append(".*");
                }
                else
                    sb.Append("[^/]*");
            }
            else if (c == '?')
                sb.Append("[^/]");
            else
                sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.CultureInvariant);
    }
}
