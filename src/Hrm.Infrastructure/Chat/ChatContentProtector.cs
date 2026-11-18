using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Infrastructure.Notifications;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed class ChatContentProtector(IOptions<RocketChatOptions> options)
{
    private readonly AesGcmNotificationSecretProtector _cipher = new(
        new NotificationOptions { SecretKey = options.Value.ContentKey }
    );

    public string Protect(string text, Guid tenant, Guid binding, Guid row) =>
        _cipher.Protect(text, $"chat:{tenant:N}:{binding:N}:{row:N}");

    public string Unprotect(string text, Guid tenant, Guid binding, Guid row) =>
        _cipher.Unprotect(text, $"chat:{tenant:N}:{binding:N}:{row:N}");
}
