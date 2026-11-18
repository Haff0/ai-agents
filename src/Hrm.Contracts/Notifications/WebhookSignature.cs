using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hrm.Contracts.Notifications;

/// <summary>
/// Chữ ký webhook gửi ra ngoài (plan 020). Dùng chung cho bên gửi (Worker) và bên nhận viết bằng .NET.
/// <para>
/// <c>X-Hrm-Signature: sha256=&lt;hex(HMAC-SHA256(secret, "&lt;timestamp&gt;." + body))&gt;</c> và
/// <c>X-Hrm-Timestamp: &lt;unix giây&gt;</c>. Timestamp NẰM TRONG phần được ký nên kẻ chặn bắt không thể đổi nó để
/// replay lại một thông báo cũ; bên nhận từ chối khi timestamp lệch quá <see cref="DefaultTolerance"/>.
/// </para>
/// </summary>
public static class WebhookSignature
{
    public const string SignatureHeader = "X-Hrm-Signature";
    public const string TimestampHeader = "X-Hrm-Timestamp";
    public const string EventIdHeader = "X-Hrm-Event-Id";
    public const string EventTypeHeader = "X-Hrm-Event-Type";
    public const string DeliveryIdHeader = "X-Hrm-Delivery-Id";
    public const string Scheme = "sha256";

    public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);

    /// <summary>Giá trị header chữ ký cho (secret, timestamp, body).</summary>
    public static string Compute(string secret, long unixSeconds, ReadOnlySpan<byte> body)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var prefix = Encoding.ASCII.GetBytes(
            unixSeconds.ToString(CultureInfo.InvariantCulture) + "."
        );
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        var mac = HMACSHA256.HashData(key, message);
        return $"{Scheme}={Convert.ToHexString(mac).ToLowerInvariant()}";
    }

    /// <summary>
    /// Kiểm tra chữ ký và độ tươi của timestamp. So sánh hằng thời gian; trả false với mọi header sai định dạng.
    /// </summary>
    public static bool Verify(
        string secret,
        string? timestampHeader,
        string? signatureHeader,
        ReadOnlySpan<byte> body,
        DateTimeOffset now,
        TimeSpan? tolerance = null
    )
    {
        if (
            string.IsNullOrWhiteSpace(timestampHeader) || string.IsNullOrWhiteSpace(signatureHeader)
        )
            return false;
        if (
            !long.TryParse(
                timestampHeader,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var ts
            )
        )
            return false;

        var age = now - DateTimeOffset.FromUnixTimeSeconds(ts);
        var window = tolerance ?? DefaultTolerance;
        if (age > window || age < -window)
            return false;

        var expected = Encoding.ASCII.GetBytes(Compute(secret, ts, body));
        var presented = Encoding.ASCII.GetBytes(signatureHeader.Trim());
        return expected.Length == presented.Length
            && CryptographicOperations.FixedTimeEquals(expected, presented);
    }
}
