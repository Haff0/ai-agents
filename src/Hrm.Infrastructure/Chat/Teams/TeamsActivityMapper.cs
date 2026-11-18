using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat.Teams;

/// <summary>Turns a Bot Connector activity into a <see cref="ChatInboundMessage"/> and drops everything Haff must not act on.</summary>
public static class TeamsActivityMapper
{
    public static ChatInboundVerdict Map(
        ChatConnectionInfo connection,
        TeamsConnection config,
        JsonElement activity
    )
    {
        if (activity.ValueKind != JsonValueKind.Object)
            return ChatInboundVerdict.Bad("teams.invalid_activity");
        // Edits, deletions, installs and reactions never start a turn.
        if (Str(activity, "type") != "message" || Str(activity, "channelId") != "msteams")
            return ChatInboundVerdict.Ignore("teams.not_a_message");
        var conversation = Obj(activity, "conversation");
        // Personal chats and group chats are disabled (plan 040): only team channels are served.
        if (Str(conversation, "conversationType") != "channel")
            return ChatInboundVerdict.Ignore("teams.not_a_channel");
        // The signature proves Microsoft sent it, not that the author belongs to the configured organisation.
        var tenant = Str(Obj(Obj(activity, "channelData"), "tenant"), "id");
        if (tenant.Length == 0)
            tenant = Str(conversation, "tenantId");
        if (!string.Equals(tenant, config.AadTenantId, StringComparison.OrdinalIgnoreCase))
            return ChatInboundVerdict.Reject("teams.tenant_mismatch");

        var conversationId = Str(conversation, "id");
        var split = conversationId.Split(";messageid=", 2, StringSplitOptions.None);
        var channelId = Str(Obj(Obj(activity, "channelData"), "channel"), "id");
        if (channelId.Length == 0)
            channelId = split[0];
        var messageId = Str(activity, "id");
        var root = split.Length == 2 ? split[1] : messageId;
        var from = Obj(activity, "from");
        var recipient = Obj(activity, "recipient");
        var actor = Str(from, "aadObjectId");
        if (
            channelId.Length == 0
            || messageId.Length == 0
            || root.Length == 0
            || actor.Length == 0
            || Str(from, "id") == Str(recipient, "id")
        )
            return ChatInboundVerdict.Ignore("teams.missing_identity");
        if (
            !DateTime.TryParse(
                Str(activity, "timestamp"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var created
            )
        )
            return ChatInboundVerdict.Bad("teams.invalid_timestamp");
        var text = StripBotMention(activity, Str(recipient, "id"));
        return ChatInboundVerdict.Accept([
            new ChatInboundMessage(
                ChatChannelKind.Teams,
                connection.Id,
                channelId,
                root,
                messageId,
                actor,
                text,
                created,
                created
            ),
        ]);
    }

    /// <summary>
    /// Removes only the mention that targets this bot (matched by id from the entities, never by text), then trims.
    /// Mentions of other people stay because they can be part of the question.
    /// </summary>
    public static string StripBotMention(JsonElement activity, string botId)
    {
        var text = Str(activity, "text");
        if (
            !activity.TryGetProperty("entities", out var entities)
            || entities.ValueKind != JsonValueKind.Array
        )
            return text.Trim();
        foreach (var entity in entities.EnumerateArray())
        {
            if (Str(entity, "type") != "mention")
                continue;
            if (Str(Obj(entity, "mentioned"), "id") != botId)
                continue;
            var markup = Str(entity, "text");
            if (markup.Length > 0)
                text = text.Replace(markup, "", StringComparison.Ordinal);
        }
        return text.Trim();
    }

    public static string Str(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";

    private static JsonElement Obj(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.Object
            ? p
            : default;
}
