using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Chat;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat.Slack;

/// <summary>
/// Slack adapter: REST for reading threads, members and sending, plus the push-path verifier (signing secret).
/// Ids are issued by Slack, so replies are reconciled with a marker line (<see cref="ReplyCorrelation.MarkerLookup"/>).
/// Token and secret values come from environment variables and never appear in an exception or log.
/// </summary>
public sealed partial class SlackChannelAdapter(
    IHttpClientFactory factory,
    IOptions<SlackChatOptions> options
) : IChatChannel, IChatInboundVerifier, IChatSecretSource
{
    public const string ClientName = "haff-slack";
    private static readonly IChatFormatter SlackMarkup = new SlackFormatter();

    public string Kind => ChatChannelKind.Slack;

    public bool Enabled => options.Value.Enabled;

    public ChatChannelCapabilities Capabilities { get; } =
        new(
            SupportsPull: true,
            SupportsPush: true,
            ReplyCorrelation: ReplyCorrelation.MarkerLookup,
            ThreadModel: ChatThreadModel.RootMessageId,
            SupportsMemberList: true,
            BotSelfEventsVisible: true
        );

    public IChatFormatter Formatter => SlackMarkup;

    public IReadOnlyList<ChatConnectionInfo> Connections =>
        options.Value.Enabled ? options.Value.Connections.Select(ToInfo).ToArray() : [];

    public bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public void RequireProfile(ChatConnectionInfo connection) => Profile(Raw(connection));

    public static void Profile(SlackConnection c)
    {
        if (!c.CapabilitiesVerified || string.IsNullOrWhiteSpace(c.CapabilityEvidence))
            throw new ChatTransportException("slack.capabilities_unverified");
        if (
            c.TenantId == Guid.Empty
            || c.Id.Length is 0 or > 64
            || !EnvName().IsMatch(c.BotTokenEnv)
            || !TeamPattern().IsMatch(c.TeamId)
            || c.ChannelIds.Count is 0 or > 100
            || c.ChannelIds.Any(x => !IdPattern().IsMatch(x))
            || (c.BotUserId.Length > 0 && !IdPattern().IsMatch(c.BotUserId))
            || !Enum.TryParse<ChatTransport>(c.Transport, true, out _)
            || c.MaxMessageChars is < 128 or > 4000
            || c.MaxPages is < 1 or > 100
            || c.ReplayWindowSeconds is < 30 or > 300
        )
            throw new ChatTransportException("slack.invalid_connection");
        var transport = Enum.Parse<ChatTransport>(c.Transport, true);
        if (
            (transport == ChatTransport.Push && !EnvName().IsMatch(c.SigningSecretEnv))
            || (transport == ChatTransport.Socket && !EnvName().IsMatch(c.AppTokenEnv))
        )
            throw new ChatTransportException("slack.invalid_connection");
        if (
            !Uri.TryCreate(c.ApiBaseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || (
                !c.AllowCustomApiHost
                && !(
                    uri.Host.Equals("slack.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase)
                )
            )
        )
            throw new ChatTransportException("slack.invalid_connection");
    }

    public async Task<string> VerifyIdentityAsync(
        ChatConnectionInfo connection,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        using var doc = await CallAsync(c, "auth.test", new Dictionary<string, string>(), ct);
        var root = doc.RootElement;
        if (Str(root, "team_id") != c.TeamId)
            throw new ChatTransportException("slack.team_mismatch", 403);
        var bot = Str(root, "user_id");
        if (!ValidId(bot) || (c.BotUserId.Length > 0 && bot != c.BotUserId))
            throw new ChatTransportException("slack.identity_mismatch", 403);
        return bot;
    }

    public async Task<IReadOnlyList<string>> MembersAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        var result = new HashSet<string>(StringComparer.Ordinal);
        var cursor = "";
        for (var page = 0; page < c.MaxPages; page++)
        {
            using var doc = await CallAsync(
                c,
                "conversations.members",
                new Dictionary<string, string>
                {
                    ["channel"] = roomId,
                    ["limit"] = "200",
                    ["cursor"] = cursor,
                },
                ct
            );
            if (doc.RootElement.TryGetProperty("members", out var members))
                foreach (var member in members.EnumerateArray())
                {
                    var id = member.GetString() ?? "";
                    if (!ValidId(id))
                        throw new ChatTransportException("slack.invalid_member");
                    result.Add(id);
                }
            // A short page does not mean the end: only an empty cursor does.
            cursor = NextCursor(doc.RootElement);
            if (cursor.Length == 0)
                return result.ToArray();
        }
        throw new ChatTransportException("slack.members_page_limit");
    }

    public async Task<ChatInboundBatch> ReadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        var rows = new List<ChatInboundMessage>();
        var cursor = "";
        for (var page = 0; page < c.MaxPages; page++)
        {
            using var doc = await CallAsync(
                c,
                "conversations.history",
                new Dictionary<string, string>
                {
                    ["channel"] = roomId,
                    ["oldest"] = SlackEventMapper.FormatTs(since),
                    ["latest"] = SlackEventMapper.FormatTs(until),
                    ["inclusive"] = "true",
                    ["limit"] = "200",
                    ["cursor"] = cursor,
                },
                ct
            );
            if (doc.RootElement.TryGetProperty("messages", out var messages))
                foreach (var node in messages.EnumerateArray())
                    if (SlackEventMapper.Map(connection, node, roomId) is { } m)
                        rows.Add(m);
            cursor = NextCursor(doc.RootElement);
            if (cursor.Length == 0)
                return new ChatInboundBatch(rows);
        }
        throw new ChatTransportException("slack.read_page_limit");
    }

    public async Task<IReadOnlyList<ChatInboundMessage>> ThreadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        if (!ValidId(rootId))
            throw new ChatTransportException("slack.invalid_root");
        var rows = new List<ChatInboundMessage>();
        var cursor = "";
        for (var page = 0; page < c.MaxPages; page++)
        {
            using var doc = await CallAsync(
                c,
                "conversations.replies",
                new Dictionary<string, string>
                {
                    ["channel"] = roomId,
                    ["ts"] = rootId,
                    ["limit"] = "200",
                    ["cursor"] = cursor,
                },
                ct
            );
            if (doc.RootElement.TryGetProperty("messages", out var messages))
                foreach (var node in messages.EnumerateArray())
                {
                    // Our own replies are needed as context, so bot posts are kept here (not via the mapper).
                    var m = ThreadMessage(connection, node, roomId, rootId);
                    if (m is not null && m.CreatedUtc <= anchor)
                        rows.Add(m);
                }
            cursor = NextCursor(doc.RootElement);
            if (cursor.Length == 0)
                return rows;
        }
        throw new ChatTransportException("slack.thread_page_limit");
    }

    public async Task<ChatInboundMessage?> FindAsync(
        ChatConnectionInfo connection,
        ChatReplyRef reply,
        CancellationToken ct
    )
    {
        var thread = await ThreadAsync(
            connection,
            reply.RoomId,
            reply.RootId,
            DateTime.MaxValue,
            ct
        );
        var needle = MarkerText(reply.Marker);
        return thread.FirstOrDefault(x =>
            x.ActorId == connection.BotUserId && x.Text.Contains(needle, StringComparison.Ordinal)
        );
    }

    public async Task<ChatSendResult> SendAsync(
        ChatConnectionInfo connection,
        ChatSendRequest request,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        if (!ValidId(request.RoomId) || !ValidId(request.RootId))
            throw new ChatTransportException("slack.invalid_reply");
        var text = request.Text + "\n" + MarkerText(request.Marker);
        if (text.Length > 4000)
            throw new ChatTransportException("slack.invalid_reply");
        using var doc = await CallJsonAsync(
            c,
            "chat.postMessage",
            new Dictionary<string, object?>
            {
                ["channel"] = request.RoomId,
                ["thread_ts"] = request.RootId,
                ["text"] = text,
                ["mrkdwn"] = true,
                ["parse"] = "none",
                ["link_names"] = false,
                ["unfurl_links"] = false,
                ["unfurl_media"] = false,
                ["reply_broadcast"] = false,
            },
            ct
        );
        var ts = Str(doc.RootElement, "ts");
        return new ChatSendResult(ts.Length == 0 ? null : ts);
    }

    // ---- push path -------------------------------------------------------------------------------------------

    public Task<ChatInboundVerdict> VerifyAsync(
        ChatConnectionInfo connection,
        ChatInboundRequest request,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        var secret = Environment.GetEnvironmentVariable(c.SigningSecretEnv);
        if (string.IsNullOrEmpty(secret))
            return Task.FromResult(ChatInboundVerdict.Reject("slack.secret_missing"));
        var stamp = request.Header("X-Slack-Request-Timestamp");
        var signature = request.Header("X-Slack-Signature");
        if (
            !long.TryParse(
                stamp,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var seconds
            )
            || signature.Length == 0
        )
            return Task.FromResult(ChatInboundVerdict.Reject("slack.signature_missing"));
        if (Math.Abs(request.ReceivedUtc.ToUnixTimeSeconds() - seconds) > c.ReplayWindowSeconds)
            return Task.FromResult(ChatInboundVerdict.Reject("slack.timestamp_stale"));
        if (!SignatureMatches(secret, stamp, request.Body, signature))
            return Task.FromResult(ChatInboundVerdict.Reject("slack.signature_invalid"));
        try
        {
            using var doc = JsonDocument.Parse(request.Body);
            var root = doc.RootElement;
            switch (Str(root, "type"))
            {
                case "url_verification":
                    var challenge = Str(root, "challenge");
                    return Task.FromResult(
                        challenge.Length is > 0 and <= 256
                            ? ChatInboundVerdict.Challenge(challenge)
                            : ChatInboundVerdict.Bad("slack.challenge_invalid")
                    );
                case "event_callback":
                    // Another workspace must never reach this connection's rooms, even with a valid signature.
                    if (Str(root, "team_id") != c.TeamId)
                        return Task.FromResult(ChatInboundVerdict.Reject("slack.team_mismatch"));
                    return Task.FromResult(
                        ChatInboundVerdict.Accept(SlackEventMapper.FromCallback(connection, root))
                    );
                default:
                    return Task.FromResult(ChatInboundVerdict.Ignore("slack.event_ignored"));
            }
        }
        catch (JsonException)
        {
            return Task.FromResult(ChatInboundVerdict.Bad("slack.invalid_json"));
        }
    }

    /// <summary>Signature check as documented by Slack: <c>v0=hex(HMAC_SHA256(secret, "v0:ts:body"))</c>, constant time.</summary>
    public static bool SignatureMatches(
        string secret,
        string timestamp,
        byte[] body,
        string signature
    )
    {
        var prefix = Encoding.UTF8.GetBytes("v0:" + timestamp + ":");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload, prefix.Length);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
        var expected = Encoding.ASCII.GetBytes("v0=" + Convert.ToHexString(mac).ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(
            expected,
            Encoding.ASCII.GetBytes(signature)
        );
    }

    public IEnumerable<string> SecretValues() =>
        options
            .Value.Connections.SelectMany(c =>
                new[] { c.BotTokenEnv, c.SigningSecretEnv, c.AppTokenEnv }
            )
            .Where(name => name.Length > 0)
            .Select(Environment.GetEnvironmentVariable)
            .Where(value => !string.IsNullOrEmpty(value))!;

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static string MarkerText(string marker) => "_ref " + marker + "_";

    private ChatInboundMessage? ThreadMessage(
        ChatConnectionInfo connection,
        JsonElement node,
        string roomId,
        string rootId
    )
    {
        var user = Str(node, "user");
        if (user.Length == 0 && Str(node, "bot_id").Length > 0)
            user = connection.BotUserId;
        var ts = Str(node, "ts");
        var created = SlackEventMapper.ParseTs(ts);
        if (user.Length == 0 || created is null)
            return null;
        return new ChatInboundMessage(
            ChatChannelKind.Slack,
            connection.Id,
            roomId,
            rootId,
            ts,
            user,
            SlackFormatter.Unescape(Str(node, "text")),
            created.Value,
            created.Value,
            node.TryGetProperty("edited", out _),
            false
        );
    }

    private SlackConnection Raw(ChatConnectionInfo connection) =>
        options.Value.Connections.SingleOrDefault(x => x.Id == connection.Id)
        ?? throw new ChatTransportException("chat.connection_unavailable");

    private static ChatConnectionInfo ToInfo(SlackConnection c) =>
        new(
            ChatChannelKind.Slack,
            c.Id,
            c.TenantId,
            c.BotUserId,
            c.MaxMessageChars,
            c.ChannelIds.ToArray(),
            Enum.TryParse<ChatTransport>(c.Transport, true, out var transport)
                ? transport
                : ChatTransport.Push
        );

    private Task<JsonDocument> CallAsync(
        SlackConnection c,
        string method,
        IReadOnlyDictionary<string, string> form,
        CancellationToken ct
    ) =>
        SendRequestAsync(
            c,
            method,
            () =>
                new FormUrlEncodedContent(
                    form.Where(x => x.Value.Length > 0)
                        .Select(x => new KeyValuePair<string, string>(x.Key, x.Value))
                ),
            ct
        );

    private Task<JsonDocument> CallJsonAsync(
        SlackConnection c,
        string method,
        IReadOnlyDictionary<string, object?> body,
        CancellationToken ct
    ) =>
        SendRequestAsync(
            c,
            method,
            () =>
                new StringContent(
                    JsonSerializer.Serialize(body),
                    new UTF8Encoding(false),
                    "application/json"
                ),
            ct
        );

    private async Task<JsonDocument> SendRequestAsync(
        SlackConnection c,
        string method,
        Func<HttpContent> content,
        CancellationToken ct
    )
    {
        var token = Environment.GetEnvironmentVariable(c.BotTokenEnv);
        if (string.IsNullOrEmpty(token))
            throw new ChatTransportException("slack.token_missing", 401);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(new Uri(c.ApiBaseUrl), method)
            )
            {
                Content = content(),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await factory
                .CreateClient(ClientName)
                .SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new ChatTransportException(
                    "slack.rate_limited",
                    429,
                    response.Headers.RetryAfter?.Delta
                );
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ChatTransportException("slack.http_auth", (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new ChatTransportException("slack.http_error", (int)response.StatusCode);
            var raw = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (raw.Length > 4_000_000)
                throw new ChatTransportException("slack.response_too_large");
            var doc = JsonDocument.Parse(raw);
            if (
                !doc.RootElement.TryGetProperty("ok", out var ok)
                || ok.ValueKind != JsonValueKind.True
            )
            {
                var error = Str(doc.RootElement, "error");
                doc.Dispose();
                throw Map(error);
            }
            return doc;
        }
        catch (HttpRequestException)
        {
            throw new ChatTransportException("slack.network");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatTransportException("slack.timeout");
        }
        catch (JsonException)
        {
            throw new ChatTransportException("slack.invalid_json");
        }
    }

    /// <summary>Platform error strings become fixed codes. Authorisation problems pause the binding; others retry.</summary>
    private static ChatTransportException Map(string error) =>
        error switch
        {
            "ratelimited" or "rate_limited" => new("slack.rate_limited", 429),
            "invalid_auth"
            or "not_authed"
            or "token_revoked"
            or "token_expired"
            or "account_inactive" => new("slack.auth_failed", 401),
            "missing_scope"
            or "not_in_channel"
            or "channel_not_found"
            or "is_archived"
            or "restricted_action"
            or "access_denied"
            or "no_permission" => new("slack.forbidden", 403),
            _ => new("slack.api_error", 502),
        };

    private static string NextCursor(JsonElement root) =>
        root.TryGetProperty("response_metadata", out var meta) ? Str(meta, "next_cursor") : "";

    private static string Str(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\A[A-Z0-9]{1,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TeamPattern();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EnvName();
}
