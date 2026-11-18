using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat.Slack;

/// <summary>Turns Slack message events/history rows into <see cref="ChatInboundMessage"/>. Drops everything Haff must not act on.</summary>
public static class SlackEventMapper
{
    /// <summary>Maps an Events API <c>event_callback</c> body or a Socket Mode <c>payload</c>.</summary>
    public static IReadOnlyList<ChatInboundMessage> FromCallback(
        ChatConnectionInfo connection,
        JsonElement callback
    )
    {
        if (
            !callback.TryGetProperty("event", out var ev)
            || ev.ValueKind != JsonValueKind.Object
            || Str(ev, "type") != "message"
        )
            return [];
        // Direct and group DMs stay disabled (plan 040): only channels (public/private) are served.
        var channelType = Str(ev, "channel_type");
        if (channelType is not ("channel" or "group"))
            return [];
        return Map(connection, ev, channelOverride: null) is { } message ? [message] : [];
    }

    /// <summary>Maps one message object (event, history row or thread reply).</summary>
    public static ChatInboundMessage? Map(
        ChatConnectionInfo connection,
        JsonElement message,
        string? channelOverride
    )
    {
        var subtype = Str(message, "subtype");
        // Edits and deletions never start a turn; bot posts (including ours) are never input.
        if (subtype is "message_changed" or "message_deleted" or "bot_message")
            return null;
        if (Str(message, "bot_id").Length > 0)
            return null;
        var user = Str(message, "user");
        var room = channelOverride ?? Str(message, "channel");
        var ts = Str(message, "ts");
        if (user.Length == 0 || room.Length == 0 || ts.Length == 0 || user == connection.BotUserId)
            return null;
        var created = ParseTs(ts);
        if (created is null)
            return null;
        var root = Str(message, "thread_ts");
        if (root.Length == 0)
            root = ts;
        return new ChatInboundMessage(
            ChatChannelKind.Slack,
            connection.Id,
            room,
            root,
            ts,
            user,
            SlackFormatter.Unescape(Str(message, "text")),
            created.Value,
            created.Value,
            message.TryGetProperty("edited", out _),
            subtype.Length > 0 && subtype != "thread_broadcast"
        );
    }

    public static DateTime? ParseTs(string ts)
    {
        var parts = ts.Split('.');
        if (
            parts.Length is < 1 or > 2
            || !long.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var seconds
            )
            || seconds is < 0 or > 253402300799
        )
            return null;
        long micro = 0;
        if (
            parts.Length == 2
            && (
                parts[1].Length is 0 or > 6
                || !long.TryParse(
                    parts[1].PadRight(6, '0'),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out micro
                )
            )
        )
            return null;
        return DateTime.UnixEpoch.AddSeconds(seconds).AddTicks(micro * 10);
    }

    public static string FormatTs(DateTime utc)
    {
        var ticks = (utc.ToUniversalTime() - DateTime.UnixEpoch).Ticks;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{ticks / TimeSpan.TicksPerSecond}.{ticks % TimeSpan.TicksPerSecond / 10:D6}"
        );
    }

    private static string Str(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";
}
