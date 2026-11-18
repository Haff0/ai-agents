namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Hai tập glob <c>files_scope</c> có thể cùng khớp một đường dẫn hay không. Bảo thủ: khi không chắc thì báo "có thể chồng lấn"
/// (ép tuần tự hoá còn hơn để hai agent ghi cùng file). So khớp không phân biệt hoa/thường vì repo có thể nằm trên hệ file như vậy.
/// Cú pháp theo <c>GlobMatcher</c>: <c>**</c> nhiều cấp thư mục (kể cả không), <c>*</c> trong một đoạn, <c>?</c> một ký tự.
/// </summary>
public static class PackageScopes
{
    /// <summary>Cặp glob đầu tiên (một từ mỗi bên) có thể chồng lấn, hoặc null.</summary>
    public static (string A, string B)? FirstOverlap(
        IReadOnlyList<string> a,
        IReadOnlyList<string> b
    )
    {
        foreach (var pa in a)
        {
            var pb = b.FirstOrDefault(candidate => PatternsOverlap(pa, candidate));
            if (pb is not null)
                return (pa, pb);
        }

        return null;
    }

    public static bool Overlaps(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        FirstOverlap(a, b) is not null;

    public static bool PatternsOverlap(string a, string b)
    {
        var sa = Segments(a);
        var sb = Segments(b);
        if (sa.Length == 0 || sb.Length == 0)
            return false;
        var memo = new Dictionary<(int, int), bool>();
        return Overlap(sa, 0, sb, 0, memo);
    }

    private static string[] Segments(string pattern)
    {
        var p = (pattern ?? string.Empty).Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        if (p.Length == 0)
            return Array.Empty<string>();
        if (p.EndsWith('/'))
            p += "**";

        var result = new List<string>();
        foreach (var raw in p.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            // Đoạn chứa "**" lẫn ký tự khác (ví dụ "a**") hành xử như "*" trong GlobMatcher cũ; coi "**" chỉ đứng riêng một đoạn.
            var seg =
                raw.Contains("**", StringComparison.Ordinal) && raw != "**"
                    ? raw.Replace("**", "*")
                    : raw;
            if (seg == "**" && result.Count > 0 && result[^1] == "**")
                continue;
            result.Add(seg);
        }

        return result.ToArray();
    }

    private static bool Overlap(
        string[] a,
        int i,
        string[] b,
        int j,
        Dictionary<(int, int), bool> memo
    )
    {
        if (memo.TryGetValue((i, j), out var cached))
            return cached;
        var result = Compute(a, i, b, j, memo);
        memo[(i, j)] = result;
        return result;
    }

    private static bool Compute(
        string[] a,
        int i,
        string[] b,
        int j,
        Dictionary<(int, int), bool> memo
    )
    {
        if (i == a.Length && j == b.Length)
            return true;
        if (i == a.Length)
            return AllDoubleStar(b, j);
        if (j == b.Length)
            return AllDoubleStar(a, i);

        var x = a[i];
        var y = b[j];
        if (x == "**")
            return Overlap(a, i + 1, b, j, memo) || Overlap(a, i, b, j + 1, memo);
        if (y == "**")
            return Overlap(a, i, b, j + 1, memo) || Overlap(a, i + 1, b, j, memo);
        return SegmentsOverlap(x, y) && Overlap(a, i + 1, b, j + 1, memo);
    }

    private static bool AllDoubleStar(string[] segments, int from)
    {
        for (var k = from; k < segments.Length; k++)
        {
            if (segments[k] != "**")
                return false;
        }

        return true;
    }

    private static bool HasWildcard(string s) => s.Contains('*') || s.Contains('?');

    private static bool SegmentsOverlap(string x, string y)
    {
        var wx = HasWildcard(x);
        var wy = HasWildcard(y);
        if (!wx && !wy)
            return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        if (!wx)
            return WildcardMatch(y, x);
        if (!wy)
            return WildcardMatch(x, y);

        // Cả hai có ký tự đại diện: phần chữ cố định ở đầu và ở cuối phải tương thích, ngoài ra coi là chồng lấn.
        var px = Prefix(x);
        var py = Prefix(y);
        if (
            !px.StartsWith(py, StringComparison.OrdinalIgnoreCase)
            && !py.StartsWith(px, StringComparison.OrdinalIgnoreCase)
        )
            return false;

        var sx = Suffix(x);
        var sy = Suffix(y);
        return sx.EndsWith(sy, StringComparison.OrdinalIgnoreCase)
            || sy.EndsWith(sx, StringComparison.OrdinalIgnoreCase);
    }

    private static string Prefix(string s)
    {
        var index = s.IndexOfAny(new[] { '*', '?' });
        return index < 0 ? s : s[..index];
    }

    private static string Suffix(string s)
    {
        var index = s.LastIndexOfAny(new[] { '*', '?' });
        return index < 0 ? s : s[(index + 1)..];
    }

    /// <summary>So khớp một đoạn tên với mẫu có '*' và '?' (không phân biệt hoa/thường).</summary>
    private static bool WildcardMatch(string pattern, string text)
    {
        int p = 0,
            t = 0,
            star = -1,
            mark = 0;
        while (t < text.Length)
        {
            if (
                p < pattern.Length
                && (
                    pattern[p] == '?'
                    || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])
                )
                && pattern[p] != '*'
            )
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }
}
