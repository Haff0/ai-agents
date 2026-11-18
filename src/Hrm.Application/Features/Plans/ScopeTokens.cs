using System.Text.RegularExpressions;

namespace Hrm.Application.Features.Plans;

/// <summary>Rút các đường dẫn (dạng <c>`path`</c>) từ văn bản plan và chuẩn hoá thành glob của <c>files_scope</c>.</summary>
public static class ScopeTokens
{
    private static readonly Regex Backtick = new("`([^`\\s]+)`", RegexOptions.Compiled);
    private static readonly Regex PathLike = new(
        @"^[A-Za-z0-9_.@{},*/\-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly string[] SourcePrefixes = ["Hrm."];
    private static readonly string[] KnownRoots =
    [
        "src/",
        "tests/",
        "evals/",
        "documentation/",
        "prompts/",
        "director/",
        "clients/",
        "web/",
        "deploy/",
        "docker/",
        "scripts/",
        "ai/",
        "libs/",
        ".github/",
        "eng/",
    ];

    /// <summary>Glob đã chuẩn hoá, khử trùng, theo thứ tự xuất hiện.</summary>
    public static IReadOnlyList<string> Extract(string text)
    {
        var result = new List<string>();
        void Add(string token)
        {
            foreach (var expanded in ExpandBraces(token))
                if (
                    Normalize(expanded) is { } glob
                    && !result.Contains(glob, StringComparer.Ordinal)
                )
                    result.Add(glob);
        }

        foreach (Match m in Backtick.Matches(text))
            Add(m.Groups[1].Value);

        // Plan cũ liệt kê đường dẫn không có backtick: "Hrm.Domain, tests/Hrm.Tests, README.md (ghi chú)".
        var plain = Parenthetical.Replace(Backtick.Replace(text, " "), " ");
        foreach (var piece in plain.Split([',', ';', '\n']))
        {
            var word = piece
                .Trim()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (word is not null)
                Add(word);
        }
        return result;
    }

    public static string? Normalize(string token)
    {
        var t = token.Trim().TrimEnd('.', ',', ':');
        if (t.Length == 0 || !PathLike.IsMatch(t) || t.Contains("..", StringComparison.Ordinal))
            return null;
        if (!t.Contains('/'))
        {
            // Tên project trần hoặc tệp ở gốc repo; tên khác (kiểu, lệnh) không đủ để suy ra vị trí.
            if (ProjectName.IsMatch(t))
                return "src/" + t + "/**";
            return RootFile.IsMatch(t) ? t : null;
        }

        if (SourcePrefixes.Any(p => t.StartsWith(p, StringComparison.Ordinal)))
            t = "src/" + t;
        else if (!KnownRoots.Any(r => t.StartsWith(r, StringComparison.Ordinal)))
            return null;

        if (t.EndsWith("/**", StringComparison.Ordinal))
            return t;
        if (t.EndsWith("/*", StringComparison.Ordinal))
            return t[..^1] + "**";
        if (t.EndsWith('/'))
            return t + "**";
        var last = t[(t.LastIndexOf('/') + 1)..];
        // Phần mở rộng tệp viết thường (.cs, .md); "Hrm.Tests" là thư mục.
        return last.Contains('*') || FileName.IsMatch(last) ? t : t + "/**";
    }

    private static readonly Regex Parenthetical = new(@"\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex ProjectName = new(
        @"^Hrm\.[A-Za-z]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex RootFile = new(
        @"^[A-Za-z0-9_-][A-Za-z0-9_.-]*\.(md|yml|yaml|json|props|sln|csproj|txt)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex FileName = new(
        @"\.[a-z0-9]{1,8}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    internal static IEnumerable<string> ExpandBraces(string token)
    {
        var open = token.IndexOf('{');
        var close = open < 0 ? -1 : token.IndexOf('}', open);
        if (open < 0 || close < 0)
        {
            yield return token;
            yield break;
        }

        var head = token[..open];
        var tail = token[(close + 1)..];
        foreach (var option in token[(open + 1)..close].Split(','))
        foreach (var rest in ExpandBraces(head + option.Trim() + tail))
            yield return rest;
    }
}
