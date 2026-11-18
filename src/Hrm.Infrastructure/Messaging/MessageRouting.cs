namespace Hrm.Infrastructure.Messaging;

public static class MessageRouting
{
    /// <summary>
    /// Routing key theo tên kiểu sự kiện: <c>WorkRequestCreatedEvent</c> → <c>workrequest.created</c>.
    /// Các kiểu khác dùng tên viết thường bỏ hậu tố "Event".
    /// </summary>
    public static string RoutingKeyFor(Type eventType)
    {
        var name = eventType.Name;
        if (name.EndsWith("Event", StringComparison.Ordinal))
            name = name[..^"Event".Length];
        const string prefix = "WorkRequest";
        return name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length
            ? $"workrequest.{name[prefix.Length..].ToLowerInvariant()}"
            : name.ToLowerInvariant();
    }
}
