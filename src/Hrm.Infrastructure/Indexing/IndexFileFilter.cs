using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Infrastructure.Validation;

namespace Hrm.Infrastructure.Indexing;

public enum FileSkipReason
{
    /// <summary>Được phép lập chỉ mục.</summary>
    None,

    /// <summary>Đường dẫn không hợp lệ hoặc trùng danh sách loại trừ (thư mục build, .git, <c>Indexing:Exclude</c>).</summary>
    Excluded,

    /// <summary>Tên file thuộc loại chứa bí mật (<c>.env</c>, khoá, credentials...): không bao giờ đọc để embedding.</summary>
    Sensitive,

    /// <summary>Phần mở rộng không nằm trong danh sách lập chỉ mục.</summary>
    Extension,

    /// <summary>Vượt <c>Indexing:SkipFileBytes</c>.</summary>
    TooLarge,

    /// <summary>Không phải file thường (symlink, submodule) hoặc nhị phân.</summary>
    NotText,
}

/// <summary>
/// Quyết định file nào được lập chỉ mục (plan 010 phase 1). Danh sách loại trừ và file nhạy cảm có sẵn trong mã
/// (<see cref="IndexDefaults"/>) luôn áp dụng; <c>Indexing:Exclude</c> chỉ CỘNG THÊM, không gỡ được. So khớp không phân biệt hoa thường.
/// </summary>
public sealed class IndexFileFilter
{
    private readonly Regex[] _sensitive;
    private readonly Regex[] _sensitiveExceptions;
    private readonly Regex[] _excluded;
    private readonly HashSet<string> _extensions;
    private readonly long _skipBytes;

    public IndexFileFilter(IndexingOptions options)
    {
        _sensitive = Compile(IndexDefaults.SensitivePaths);
        _sensitiveExceptions = Compile(IndexDefaults.SensitiveExceptions);
        _excluded = Compile(
            IndexDefaults.ExcludedPaths.Concat(
                options.Exclude.Where(e => !string.IsNullOrWhiteSpace(e))
            )
        );
        _extensions = new HashSet<string>(
            options.Extensions.Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0),
            StringComparer.OrdinalIgnoreCase
        );
        _skipBytes = Math.Max(1, options.SkipFileBytes);
    }

    /// <summary>Quyết định dựa trên đường dẫn tương đối (dấu <c>/</c>) và kích thước byte.</summary>
    public FileSkipReason Check(string path, long size)
    {
        var normalized = Normalize(path);
        if (
            normalized.Length == 0
            || normalized.StartsWith('/')
            || normalized.Split('/').Any(s => s is ".." or ".")
        )
            return FileSkipReason.Excluded;

        if (IsSensitive(normalized))
            return FileSkipReason.Sensitive;
        if (_excluded.Any(r => r.IsMatch(normalized)))
            return FileSkipReason.Excluded;
        if (!_extensions.Contains(ExtensionKey(normalized)))
            return FileSkipReason.Extension;
        if (size > _skipBytes)
            return FileSkipReason.TooLarge;
        return FileSkipReason.None;
    }

    /// <summary>Chỉ xét tên/đường dẫn nhạy cảm (dùng cho test và log).</summary>
    public bool IsSensitive(string path)
    {
        var normalized = Normalize(path);
        if (_sensitiveExceptions.Any(r => r.IsMatch(normalized)))
            return false;
        return _sensitive.Any(r => r.IsMatch(normalized));
    }

    /// <summary>Nhị phân nếu có byte NUL trong 8000 byte đầu (cách git dùng).</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> head) =>
        head[..Math.Min(head.Length, 8000)].Contains((byte)0);

    /// <summary>Giải mã UTF-8, bỏ BOM; cắt ở ranh giới dòng nếu vượt <paramref name="maxBytes"/> (báo qua <paramref name="truncated"/>).</summary>
    public static string DecodeText(byte[] bytes, int length, long maxBytes, out bool truncated)
    {
        truncated = false;
        var count = length;
        if (count > maxBytes)
        {
            truncated = true;
            count = (int)maxBytes;
            var lastNewline = Array.LastIndexOf(bytes, (byte)'\n', count - 1);
            if (lastNewline > 0)
                count = lastNewline;
        }

        var offset = count >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, offset, count - offset);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim();

    /// <summary>Phần mở rộng làm khoá tra cứu; file không có đuôi (Dockerfile) dùng chính tên file hạ chữ thường.</summary>
    private static string ExtensionKey(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[dot..].ToLowerInvariant() : "." + name.ToLowerInvariant();
    }

    private static Regex[] Compile(IEnumerable<string> patterns) =>
        patterns
            .Select(p => GlobMatcher.ToRegex(p))
            .Select(r => new Regex(
                r.ToString(),
                r.Options | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            ))
            .ToArray();
}
