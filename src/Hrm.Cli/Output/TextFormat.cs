using System.Text;

namespace Hrm.Cli.Output;

/// <summary>Định dạng văn bản cho đầu ra người đọc.</summary>
public static class TextFormat
{
    /// <summary>
    /// Thay ký tự điều khiển (ESC, CSI, ...) bằng '?' để dữ liệu từ server/AI không thể điều khiển terminal
    /// (ghi đè màn hình, đổi tiêu đề...). Giữ xuống dòng và tab.
    /// </summary>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(char.IsControl(c) && c is not ('\n' or '\t' or '\r') ? '?' : c);
        return sb.ToString().Replace("\r", string.Empty);
    }

    /// <summary>Một dòng: ký tự xuống dòng thành khoảng trắng, cắt bớt kèm "..." nếu dài hơn <paramref name="max"/>.</summary>
    public static string OneLine(string? text, int max)
    {
        var flat = Sanitize(text).Replace('\n', ' ').Replace('\t', ' ').Trim();
        return flat.Length <= max ? flat : flat[..Math.Max(0, max - 3)] + "...";
    }

    public static string Duration(DateTime started, DateTime? ended)
    {
        if (ended is null)
            return "-";
        var span = ended.Value - started;
        if (span < TimeSpan.Zero)
            return "-";
        if (span.TotalSeconds < 60)
            return $"{span.TotalSeconds:0.#}s";
        if (span.TotalMinutes < 60)
            return $"{(int)span.TotalMinutes}m{span.Seconds:00}s";
        return $"{(int)span.TotalHours}h{span.Minutes:00}m";
    }

    public static string Utc(DateTime value) =>
        DateTime
            .SpecifyKind(value, DateTimeKind.Utc)
            .ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
