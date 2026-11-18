using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Chat;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed class ChatSafety(
    IOutputRedactor redactor,
    ISecretScanner scanner,
    IOptions<RocketChatOptions> options,
    IEnumerable<IChatSecretSource>? secrets = null
)
{
    public string Clean(string text)
    {
        var result = text.Replace(
            options.Value.ContentKey.Length > 0 ? options.Value.ContentKey : "\0",
            "[REDACTED]",
            StringComparison.Ordinal
        );
        foreach (var connection in options.Value.Connections)
        {
            var token = Environment.GetEnvironmentVariable(connection.TokenEnv);
            if (!string.IsNullOrEmpty(token))
                result = result.Replace(token, "[REDACTED]", StringComparison.Ordinal);
        }
        foreach (var secret in (secrets ?? []).SelectMany(x => x.SecretValues()))
            if (secret.Length >= 8)
                result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        result = redactor.Redact(result);
        return scanner.ScanText(result, "chat").Count == 0 ? result : ChatMessages.SecretsHidden;
    }
}
