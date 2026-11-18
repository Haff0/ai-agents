using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Notifications;

namespace Hrm.Infrastructure.Notifications;

/// <summary>
/// Mã hoá URL đích/secret webhook bằng AES-256-GCM với khoá từ <c>Notifications:SecretKey</c> (base64, 32 byte).
/// Định dạng: <c>v1.</c> + base64(nonce[12] || tag[16] || ciphertext). Purpose đi vào AAD nên một giá trị mã hoá cho cột URL
/// không giải mã được khi bị chép sang cột secret. Đổi khoá = các giá trị cũ không giải mã được nữa (tạo lại subscription).
/// </summary>
public sealed class AesGcmNotificationSecretProtector : INotificationSecretProtector
{
    private const string Prefix = "v1.";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[]? _key;
    private readonly string? _configurationProblem;

    public AesGcmNotificationSecretProtector(NotificationOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SecretKey))
        {
            _configurationProblem =
                $"{NotificationOptions.SectionName}:SecretKey is not configured.";
            return;
        }

        try
        {
            var key = Convert.FromBase64String(options.SecretKey.Trim());
            if (key.Length == 32)
                _key = key;
            else
                _configurationProblem =
                    $"{NotificationOptions.SectionName}:SecretKey must be 32 bytes (base64), got {key.Length}.";
        }
        catch (FormatException)
        {
            _configurationProblem =
                $"{NotificationOptions.SectionName}:SecretKey is not valid base64.";
        }
    }

    public bool IsConfigured => _key is not null;

    public string Protect(string plaintext, string purpose)
    {
        var key = RequireKey();
        var data = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, cipher, tag, Aad(purpose));

        var blob = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, NonceSize);
        cipher.CopyTo(blob, NonceSize + TagSize);
        return Prefix + Convert.ToBase64String(blob);
    }

    public string Unprotect(string protectedValue, string purpose)
    {
        var key = RequireKey();
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("Unknown protected value format.");

        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Protected value is not valid base64.", ex);
        }
        if (blob.Length < NonceSize + TagSize)
            throw new CryptographicException("Protected value is truncated.");

        var nonce = blob.AsSpan(0, NonceSize);
        var tag = blob.AsSpan(NonceSize, TagSize);
        var cipher = blob.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, Aad(purpose));
        return Encoding.UTF8.GetString(plain);
    }

    private byte[] RequireKey() =>
        _key
        ?? throw new NotificationsNotConfiguredException(
            _configurationProblem ?? "Notification secret key is not configured."
        );

    private static byte[] Aad(string purpose) =>
        Encoding.UTF8.GetBytes("hrm-notification:" + purpose);
}
