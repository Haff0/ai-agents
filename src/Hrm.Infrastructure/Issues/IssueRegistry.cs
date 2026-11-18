using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Issues;

namespace Hrm.Infrastructure.Issues;

public sealed class IssueRegistry
{
    private readonly FrozenDictionary<string, IssueConnection> _connections;
    public IntakePolicy Policy { get; }

    public IssueRegistry(IntakePolicy policy)
    {
        ValidatePolicy(policy);
        Policy = policy;
        var map = new Dictionary<string, IssueConnection>(StringComparer.Ordinal);
        var resources = new Dictionary<string, (Guid, Guid)>(StringComparer.Ordinal);
        foreach (var c in policy.Connections)
        {
            ValidateConnection(c);
            ValidateBindings(c, resources);
            if (
                IssueReportContent.ManagedLabels.Contains(
                    c.TriggerLabel,
                    StringComparer.OrdinalIgnoreCase
                )
            )
                throw new ArgumentException("Trigger label must not be an HRM status label.");
            if (!map.TryAdd(c.System + "/" + c.Id, c))
                throw new ArgumentException("Duplicate issue connection.");
        }
        _connections = map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void ValidatePolicy(IntakePolicy policy)
    {
        if (
            policy.MaxPayloadBytes is < 1024 or > 2 * 1024 * 1024
            || policy.MaxAttempts is < 1 or > 20
            || policy.RetentionDays is < 1 or > 365
        )
            throw new ArgumentException("Invalid issue intake limits.");
        if (
            policy.PublicBaseUrl.Length > 0
            && (
                !Uri.TryCreate(policy.PublicBaseUrl, UriKind.Absolute, out var baseUrl)
                || baseUrl.Scheme != "https"
                || baseUrl.UserInfo.Length > 0
                || baseUrl.Query.Length > 0
                || baseUrl.Fragment.Length > 0
            )
        )
            throw new ArgumentException(
                "Issue intake public base URL must be credential-free HTTPS."
            );
    }

    /// <summary>Danh tính kết nối, thông tin xác thực, nhãn kích hoạt và (với Jira) site Atlassian Cloud không chứa credential.</summary>
    private static void ValidateConnection(IssueConnection c)
    {
        if (
            c.System is not ("github" or "jira")
            || !Regex.IsMatch(
                c.Id,
                "^[a-z0-9][a-z0-9-]{0,63}$",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            )
            || c.WebhookSecret.Length < 32
            || string.IsNullOrWhiteSpace(c.ApiToken)
            || string.IsNullOrWhiteSpace(c.TriggerLabel)
            || !Regex.IsMatch(
                c.TriggerLabel,
                "^[a-zA-Z0-9_-]{1,64}$",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            )
        )
            throw new ArgumentException(
                "Invalid issue connection identity/credentials/trigger label."
            );
        if (
            c.System == "jira"
            && (
                !Uri.TryCreate(c.SiteUrl, UriKind.Absolute, out var site)
                || site.Scheme != "https"
                || !Regex.IsMatch(
                    site.Host,
                    "^[a-z0-9-]+[.]atlassian[.]net$",
                    RegexOptions.NonBacktracking
                )
                || !site.IsDefaultPort
                || site.UserInfo.Length > 0
                || site.AbsolutePath != "/"
                || site.Query.Length > 0
                || site.Fragment.Length > 0
                || string.IsNullOrWhiteSpace(c.Email)
            )
        )
            throw new ArgumentException(
                "Jira adapter requires a credential-free Jira Cloud site and service account email."
            );
    }

    /// <summary>Chuẩn hoá và kiểm tra binding; một resource ngoài không được ánh xạ sang nhiều tenant/project.</summary>
    private static void ValidateBindings(
        IssueConnection c,
        Dictionary<string, (Guid, Guid)> resources
    )
    {
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in c.Bindings)
        {
            if (
                b.TenantId == Guid.Empty
                || b.ProjectId == Guid.Empty
                || b.AllowedActors.Count == 0
                || b.AllowedActors.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 128)
            )
                throw new ArgumentException(
                    "Issue binding requires tenant/project and explicit allowed actors."
                );
            b.Resource =
                c.System == "github"
                    ? GitHostPolicy
                        .ParseGitHubRepository("https://github.com/" + b.Resource)
                        .Slug.ToLowerInvariant()
                    : b.Resource;
            if (
                c.System == "jira"
                && !Regex.IsMatch(
                    b.Resource,
                    "^[A-Z][A-Z0-9_]{0,63}$",
                    RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
                )
            )
                throw new ArgumentException("Invalid Jira project key.");
            if (!bound.Add(b.Resource))
                throw new ArgumentException("Duplicate issue binding.");
            var key =
                c.System
                + ":"
                + (c.System == "jira" ? new Uri(c.SiteUrl).Host.ToLowerInvariant() + ":" : "")
                + b.Resource;
            var target = (b.TenantId, b.ProjectId);
            if (resources.TryGetValue(key, out var existing) && existing != target)
                throw new ArgumentException(
                    "An external resource cannot map to different tenants/projects."
                );
            resources[key] = target;
        }
    }

    public IssueConnection? Get(string system, string id) =>
        _connections.GetValueOrDefault(system + "/" + id);

    public IssueBinding? Binding(IssueConnection connection, string resource) =>
        connection.Bindings.SingleOrDefault(b =>
            string.Equals(
                b.Resource,
                resource,
                connection.System == "github"
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal
            )
        );
}
