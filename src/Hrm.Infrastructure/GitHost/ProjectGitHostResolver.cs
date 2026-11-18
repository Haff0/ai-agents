using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Tenancy;

namespace Hrm.Infrastructure.GitHost;

public sealed class ProjectGitHostResolver(IEnumerable<GitHostRegistration> registrations)
    : IProjectGitHostResolver
{
    public IGitHost Resolve(string? provider)
    {
        var name = string.IsNullOrWhiteSpace(provider) ? "github" : provider.Trim();
        var matches = registrations
            .Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 1)
            throw new ProjectConfigurationException(
                "Project Git provider is unavailable or registered more than once."
            );
        return matches[0].Host;
    }
}
