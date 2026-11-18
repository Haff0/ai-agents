using Hrm.Application.Abstractions.Notifications;

namespace Hrm.Infrastructure.Chat;

/// <summary>Where a user can open a work request from a chat message; built from <c>Notifications:PublicBaseUrl</c>.</summary>
public sealed class WorkRequestLinks(NotificationOptions options)
{
    /// <summary>The dashboard page of the work request, or null when no public base URL is configured.</summary>
    public string? PageUrl(Guid workRequestId) =>
        string.IsNullOrWhiteSpace(options.PublicBaseUrl)
            ? null
            : options.PublicBaseUrl.Trim().TrimEnd('/')
                + "/requests/"
                + workRequestId.ToString("D");
}
