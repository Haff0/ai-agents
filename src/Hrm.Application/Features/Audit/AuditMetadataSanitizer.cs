using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Audit;

namespace Hrm.Application.Features.Audit;

/// <summary>
/// Bộ làm sạch metadata audit (plan 025). Mọi dòng audit đi qua đây trước khi lưu nên giá trị giống secret bị che và
/// metadata luôn là một JSON object PHẲNG, nhỏ, chỉ gồm số/bool/chuỗi ngắn (tham chiếu, không phải nội dung).
///
/// Quy tắc: (1) khoá nghe giống secret (apiKey, token, password...) thì giá trị luôn bị che bất kể nội dung;
/// (2) chuỗi qua <see cref="SecretRedactor"/> (token, cặp khoá=giá trị, giá trị biến môi trường secret) và che địa chỉ email;
/// (3) bỏ ký tự điều khiển, cắt chuỗi dài; (4) đối tượng/tập hợp không được lưu nguyên, chỉ lấy dạng chuỗi ngắn;
/// (5) quá số trường hoặc quá dung lượng thì bỏ phần dư và đánh dấu <c>_truncated</c>.
/// </summary>
public static class AuditMetadataSanitizer
{
    public const string Mask = SecretRedactor.Mask;
    public const int MaxEntries = 24;
    public const int MaxKeyLength = 64;
    public const int MaxValueLength = 200;
    public const string TruncatedKey = "_truncated";

    private static readonly string[] SensitiveKeyMarkers =
    {
        "apikey",
        "token",
        "secret",
        "password",
        "passwd",
        "credential",
        "authorization",
        "cookie",
        "privatekey",
        "connectionstring",
        "keyhash",
        "bearer",
    };

    private static readonly Regex Email = new(
        @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}",
        RegexOptions.Compiled
    );

    /// <summary>Khoá có nghe giống secret không (so khớp không phân biệt hoa thường, bỏ <c>_</c> <c>-</c> <c>.</c>).</summary>
    public static bool IsSensitiveKey(string key)
    {
        var normalized = new string(key.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return SensitiveKeyMarkers.Any(normalized.Contains);
    }

    /// <summary>Làm sạch một chuỗi đơn lẻ (dùng cho ID/mã tương quan do bên ngoài cung cấp).</summary>
    public static string? SanitizeText(string? value, int maxLength = MaxValueLength)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        var cleaned = new StringBuilder(value.Length);
        foreach (var ch in value)
            cleaned.Append(char.IsControl(ch) ? ' ' : ch);

        var text = Email.Replace(SecretRedactor.Redact(cleaned.ToString()), Mask);
        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    /// <summary>JSON đã làm sạch, hoặc null khi không có gì để lưu. Không bao giờ ném vì dữ liệu đầu vào.</summary>
    public static string? ToJson(IReadOnlyDictionary<string, object?>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
            return null;

        var values = new List<KeyValuePair<string, object?>>();
        var truncated = false;
        foreach (var (rawKey, rawValue) in metadata)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
                continue;
            if (values.Count >= MaxEntries)
            {
                truncated = true;
                break;
            }

            var key = SanitizeKey(rawKey);
            if (values.Any(v => v.Key == key))
                continue;
            values.Add(new(key, IsSensitiveKey(rawKey) ? Mask : Normalize(rawValue)));
        }

        // Thu gọn dần cho vừa cột: bỏ từ cuối lên (các trường đầu thường quan trọng hơn).
        while (true)
        {
            var json = Serialize(values, truncated);
            if (json.Length <= AuditEntry.MaxMetadataLength)
                return values.Count == 0 && !truncated ? null : json;
            if (values.Count == 0)
                return null;
            values.RemoveAt(values.Count - 1);
            truncated = true;
        }
    }

    private static string SanitizeKey(string key)
    {
        var sb = new StringBuilder(Math.Min(key.Length, MaxKeyLength));
        foreach (var ch in key.Trim())
        {
            if (sb.Length >= MaxKeyLength)
                break;
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_');
        }
        return sb.Length == 0 ? "_" : sb.ToString();
    }

    private static object? Normalize(object? value) =>
        value switch
        {
            null => null,
            bool or byte or sbyte or short or ushort or int or uint or long or ulong => value,
            float f when float.IsFinite(f) => value,
            double d when double.IsFinite(d) => value,
            decimal => value,
            Guid g => g.ToString("D"),
            DateTime dt => dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            Enum e => e.ToString(),
            string s => SanitizeText(s),
            IFormattable f => SanitizeText(f.ToString(null, CultureInfo.InvariantCulture)),
            _ => SanitizeText(value.ToString()),
        };

    private static string Serialize(List<KeyValuePair<string, object?>> values, bool truncated)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in values)
            {
                writer.WritePropertyName(key);
                switch (value)
                {
                    case null:
                        writer.WriteNullValue();
                        break;
                    case bool b:
                        writer.WriteBooleanValue(b);
                        break;
                    case string s:
                        writer.WriteStringValue(s);
                        break;
                    case float f:
                        writer.WriteNumberValue(f);
                        break;
                    case double d:
                        writer.WriteNumberValue(d);
                        break;
                    case decimal m:
                        writer.WriteNumberValue(m);
                        break;
                    case ulong ul:
                        writer.WriteNumberValue(ul);
                        break;
                    case uint ui:
                        writer.WriteNumberValue(ui);
                        break;
                    default:
                        writer.WriteNumberValue(
                            Convert.ToInt64(value, CultureInfo.InvariantCulture)
                        );
                        break;
                }
            }
            if (truncated)
                writer.WriteBoolean(TruncatedKey, true);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
