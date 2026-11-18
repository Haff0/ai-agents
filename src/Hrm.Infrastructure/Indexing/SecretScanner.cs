using System.Text.RegularExpressions;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Quét một đoạn văn bản trước khi gửi ra dịch vụ embedding/lưu vào Qdrant (plan 010 mục "An toàn").
/// Ưu tiên độ chính xác cao để không loại nhầm quá nhiều đoạn mã hợp lệ: chỉ bắt khoá có tiền tố đặc trưng, khối khoá riêng,
/// chuỗi kết nối kèm mật khẩu, URL có thông tin đăng nhập và phép gán literal có tên giống bí mật với giá trị trông như bí mật.
/// Trả về TÊN mẫu khớp (để log), không bao giờ trả giá trị bí mật.
/// </summary>
public static class SecretScanner
{
    private static readonly (string Name, Regex Pattern)[] Known =
    {
        (
            "private-key",
            new Regex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----", RegexOptions.Compiled)
        ),
        ("aws-access-key", new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled)),
        (
            "openai-key",
            new Regex(@"\bsk-(?:proj-|live-|test-|ant-)?[A-Za-z0-9_\-]{20,}", RegexOptions.Compiled)
        ),
        ("google-api-key", new Regex(@"\bAIza[0-9A-Za-z_\-]{30,}", RegexOptions.Compiled)),
        (
            "github-token",
            new Regex(
                @"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,})",
                RegexOptions.Compiled
            )
        ),
        ("gitlab-token", new Regex(@"\bglpat-[A-Za-z0-9_\-]{20,}", RegexOptions.Compiled)),
        ("slack-token", new Regex(@"\bxox[abprs]-[A-Za-z0-9\-]{10,}", RegexOptions.Compiled)),
        (
            "jwt",
            new Regex(
                @"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}",
                RegexOptions.Compiled
            )
        ),
        (
            "bearer-token",
            new Regex(@"(?i)\bbearer\s+[A-Za-z0-9._~+/=\-]{24,}", RegexOptions.Compiled)
        ),
        (
            "url-credentials",
            new Regex(
                @"\b[A-Za-z][A-Za-z0-9+.\-]*://[^/\s:@""'<>]+:[^/\s:@""'<>]{3,}@",
                RegexOptions.Compiled
            )
        ),
        (
            "connection-password",
            new Regex(@"(?i)\b(?:password|pwd)\s*=\s*[^;\s""'{}<>$@]{4,}", RegexOptions.Compiled)
        ),
    };

    // name = value với name chứa từ khoá bí mật; value là literal (có hoặc không có nháy).
    private static readonly Regex Assignment = new(
        @"(?i)\b[\w.\-]*(?:password|passwd|secret|api[_\-]?key|apikey|access[_\-]?key|private[_\-]?key|auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret)[\w.\-]*[""']?\s*[:=]\s*[""']?(?<value>[^\s""'#,;<>{}()\[\]]{12,})",
        RegexOptions.Compiled
    );

    private static readonly string[] PlaceholderMarkers =
    {
        "example",
        "your",
        "changeme",
        "change-me",
        "xxxx",
        "****",
        "dummy",
        "sample",
        "placeholder",
        "redacted",
        "todo",
        "secretvalue",
        "my-secret",
        "mysecret",
        "password123",
        "${",
        "{{",
        "%(",
    };

    /// <summary>Tên mẫu đầu tiên khớp, hoặc null nếu văn bản không chứa gì giống bí mật.</summary>
    public static string? FindSecret(string text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        foreach (var (name, pattern) in Known)
        {
            if (pattern.IsMatch(text))
                return name;
        }

        foreach (Match match in Assignment.Matches(text))
        {
            if (LooksLikeSecretValue(match.Groups["value"].Value))
                return "secret-assignment";
        }

        return null;
    }

    public static bool ContainsSecret(string text) => FindSecret(text) is not null;

    private static bool LooksLikeSecretValue(string value)
    {
        if (value.Length < 12)
            return false;
        if (value.Contains("://", StringComparison.Ordinal))
            return false;
        if (value.Contains('/') && !value.Contains('='))
            return false;
        if (PlaceholderMarkers.Any(m => value.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return false;

        var hasDigit = value.Any(char.IsDigit);
        var hasLetter = value.Any(char.IsLetter);
        if (!hasDigit || !hasLetter)
            return false;

        // Tên định danh/đường dẫn kiểu code (PascalCase.Dotted, snake_case_words) có entropy thấp và không có ký tự đặc biệt lẫn chữ hoa-thường.
        return ShannonEntropy(value) >= 3.0;
    }

    private static double ShannonEntropy(string value)
    {
        var counts = new Dictionary<char, int>();
        foreach (var c in value)
            counts[c] = counts.GetValueOrDefault(c) + 1;

        var entropy = 0.0;
        foreach (var count in counts.Values)
        {
            var p = (double)count / value.Length;
            entropy -= p * Math.Log2(p);
        }

        return entropy;
    }
}
