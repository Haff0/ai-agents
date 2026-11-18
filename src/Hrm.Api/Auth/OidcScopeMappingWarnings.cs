using Microsoft.Extensions.Options;

namespace Hrm.Api.Auth;

/// <summary>Nhắc vận hành rà soát quyền cao, không ghi tên người/claim/giá trị cấu hình.</summary>
public sealed class OidcScopeMappingWarnings(
    IOptions<OidcOptions> options,
    ILogger<OidcScopeMappingWarnings> logger
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (
            options.Value.Enabled
            && options.Value.Providers.Any(provider =>
                provider.ScopeMappings.Any(mapping =>
                    mapping.Scopes.Any(scope => scope is Scopes.Admin or Scopes.WorkApprove)
                )
            )
        )
            logger.LogWarning(
                "OIDC scope mappings can grant admin or work:approve; review the configured access policy."
            );
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
