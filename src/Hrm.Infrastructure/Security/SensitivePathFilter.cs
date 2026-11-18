using Hrm.Application.Abstractions.Security;
using Hrm.Infrastructure.Validation;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Security;

public sealed class SensitivePathFilter(IOptions<SecretScanOptions> options) : ISensitivePathFilter
{
    private static readonly string[] Defaults =
    {
        "**/.env*",
        "**/*.pem",
        "**/*.key",
        "**/*.p12",
        "**/*.pfx",
        "**/id_rsa*",
        "**/id_ed25519*",
        "**/id_dsa*",
        "**/.aws/**",
        "**/.ssh/**",
        "**/credentials*",
    };

    public bool IsSensitive(string path)
    {
        var normalized = path.Replace('\\', '/').ToLowerInvariant();
        return normalized.StartsWith('/')
            || normalized.Split('/').Any(p => p == "..")
            || GlobMatcher.IsMatchAny(
                Defaults.Concat(options.Value.SensitivePaths.Select(p => p.ToLowerInvariant())),
                normalized
            );
    }
}
