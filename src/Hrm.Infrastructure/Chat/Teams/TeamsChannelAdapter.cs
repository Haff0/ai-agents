using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Chat;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat.Teams;

/// <summary>
/// Microsoft Teams adapter. Push only: activities arrive at the messaging endpoint and are authenticated by
/// <see cref="TeamsTokenValidator"/>. Replies go through the Bot Connector; thread context and reconciliation read
/// through Microsoft Graph (needs the <c>ChannelMessage.Read.Group</c> RSC permission). Message ids are issued by
/// Teams, so unknown deliveries are reconciled by a marker line or left Unknown.
/// </summary>
public sealed partial class TeamsChannelAdapter(
    IHttpClientFactory factory,
    IOptions<TeamsChatOptions> options,
    TeamsTokenCache cache,
    TimeProvider time
) : IChatChannel, IChatInboundVerifier, IChatSecretSource
{
    public const string ClientName = "haff-teams";
    private const string ConnectorScope = "https://api.botframework.com/.default";
    private const string GraphScope = "https://graph.microsoft.com/.default";
    private const string KeySetMetadata =
        "https://login.botframework.com/v1/.well-known/openidconfiguration";
    private static readonly IChatFormatter TeamsMarkup = new TeamsFormatter();

    public string Kind => ChatChannelKind.Teams;

    public bool Enabled => options.Value.Enabled;

    public ChatChannelCapabilities Capabilities { get; } =
        new(
            SupportsPull: false,
            SupportsPush: true,
            ReplyCorrelation: ReplyCorrelation.MarkerLookup,
            ThreadModel: ChatThreadModel.RootMessageId,
            SupportsMemberList: true,
            BotSelfEventsVisible: false
        );

    public IChatFormatter Formatter => TeamsMarkup;

    public IReadOnlyList<ChatConnectionInfo> Connections =>
        options.Value.Enabled ? options.Value.Connections.Select(ToInfo).ToArray() : [];

    public bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public void RequireProfile(ChatConnectionInfo connection) => Profile(Raw(connection));

    public static void Profile(TeamsConnection c)
    {
        if (!c.CapabilitiesVerified || string.IsNullOrWhiteSpace(c.CapabilityEvidence))
            throw new ChatTransportException("teams.capabilities_unverified");
        if (
            c.TenantId == Guid.Empty
            || c.Id.Length is 0 or > 64
            || !Guid.TryParse(c.AadTenantId, out _)
            || !EnvName().IsMatch(c.AppIdEnv)
            || !EnvName().IsMatch(c.SecretEnv)
            || c.Rooms.Count is 0 or > 100
            || c.Rooms.Any(r => !IdPattern().IsMatch(r.ChannelId) || !IdPattern().IsMatch(r.TeamId))
            || c.MaxMessageChars is < 128 or > 20000
            || c.MaxPages is < 1 or > 100
        )
            throw new ChatTransportException("teams.invalid_connection");
        if (
            !c.AllowCustomHosts
            && !(
                HostIs(c.ServiceUrl, "trafficmanager.net")
                || HostIs(c.ServiceUrl, "botframework.com")
                || HostIs(c.ServiceUrl, "teams.microsoft.com")
                || HostIs(c.ServiceUrl, "microsoft.us")
            )
        )
            throw new ChatTransportException("teams.invalid_connection");
        if (
            !c.AllowCustomHosts
            && !(
                HostIs(c.LoginHost, "login.microsoftonline.com")
                && HostIs(c.GraphBaseUrl, "graph.microsoft.com")
            )
        )
            throw new ChatTransportException("teams.invalid_connection");
    }

    public async Task<string> VerifyIdentityAsync(
        ChatConnectionInfo connection,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        // A successful client-credentials exchange proves the app id, secret and tenant are consistent.
        await TokenAsync(c, ConnectorScope, ct);
        return BotId(c);
    }

    public async Task<IReadOnlyList<string>> MembersAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        Room(c, roomId);
        var result = new HashSet<string>(StringComparer.Ordinal) { BotId(c) };
        var continuation = "";
        for (var page = 0; page < c.MaxPages; page++)
        {
            var url =
                $"{ServiceUrl(c)}v3/conversations/{roomId}/pagedmembers?pageSize=200"
                + (
                    continuation.Length > 0
                        ? "&continuationToken=" + Uri.EscapeDataString(continuation)
                        : ""
                );
            using var doc = await CallAsync(c, HttpMethod.Get, url, ConnectorScope, null, ct);
            if (doc.RootElement.TryGetProperty("members", out var members))
                foreach (var member in members.EnumerateArray())
                {
                    var id = TeamsActivityMapper.Str(member, "aadObjectId");
                    if (id.Length == 0)
                        id = TeamsActivityMapper.Str(member, "id");
                    if (!ValidId(id))
                        throw new ChatTransportException("teams.invalid_member");
                    result.Add(id);
                }
            continuation = TeamsActivityMapper.Str(doc.RootElement, "continuationToken");
            if (continuation.Length == 0)
                return result.ToArray();
        }
        throw new ChatTransportException("teams.members_page_limit");
    }

    /// <summary>Teams has no pull transport: activities are pushed to the endpoint.</summary>
    public Task<ChatInboundBatch> ReadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    ) => Task.FromResult(new ChatInboundBatch([]));

    public async Task<IReadOnlyList<ChatInboundMessage>> ThreadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        var team = Room(c, roomId);
        if (!ValidId(rootId))
            throw new ChatTransportException("teams.invalid_root");
        var baseUrl =
            $"{c.GraphBaseUrl}teams/{Uri.EscapeDataString(team)}/channels/{Uri.EscapeDataString(roomId)}/messages/{Uri.EscapeDataString(rootId)}";
        var rows = new List<ChatInboundMessage>();
        using (var root = await CallAsync(c, HttpMethod.Get, baseUrl, GraphScope, null, ct))
            if (GraphMessage(connection, root.RootElement, roomId, rootId, c) is { } first)
                rows.Add(first);
        var next = baseUrl + "/replies?$top=50";
        for (var page = 0; page < c.MaxPages && next.Length > 0; page++)
        {
            if (!next.StartsWith(c.GraphBaseUrl, StringComparison.Ordinal))
                throw new ChatTransportException("teams.invalid_page_link");
            using var doc = await CallAsync(c, HttpMethod.Get, next, GraphScope, null, ct);
            if (doc.RootElement.TryGetProperty("value", out var values))
                foreach (var node in values.EnumerateArray())
                    if (GraphMessage(connection, node, roomId, rootId, c) is { } m)
                        rows.Add(m);
            next = TeamsActivityMapper.Str(doc.RootElement, "@odata.nextLink");
        }
        if (next.Length > 0)
            throw new ChatTransportException("teams.thread_page_limit");
        return rows.Where(x => x.CreatedUtc <= anchor).OrderBy(x => x.CreatedUtc).ToArray();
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
        Room(c, request.RoomId);
        if (!ValidId(request.RootId))
            throw new ChatTransportException("teams.invalid_reply");
        var text = request.Text + "\n" + MarkerText(request.Marker);
        if (text.Length > c.MaxMessageChars + 200)
            throw new ChatTransportException("teams.invalid_reply");
        var url =
            $"{ServiceUrl(c)}v3/conversations/{request.RoomId};messageid={request.RootId}/activities";
        using var doc = await CallAsync(
            c,
            HttpMethod.Post,
            url,
            ConnectorScope,
            new
            {
                type = "message",
                text,
                textFormat = "plain",
                replyToId = request.RootId,
            },
            ct
        );
        var id = TeamsActivityMapper.Str(doc.RootElement, "id");
        return new ChatSendResult(id.Length == 0 ? null : id);
    }

    // ---- push path -------------------------------------------------------------------------------------------

    public async Task<ChatInboundVerdict> VerifyAsync(
        ChatConnectionInfo connection,
        ChatInboundRequest request,
        CancellationToken ct
    )
    {
        var c = Raw(connection);
        var appId = Environment.GetEnvironmentVariable(c.AppIdEnv) ?? "";
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(request.Body);
        }
        catch (JsonException)
        {
            return ChatInboundVerdict.Bad("teams.invalid_json");
        }
        using (doc)
        {
            var serviceUrl = TeamsActivityMapper.Str(doc.RootElement, "serviceUrl");
            var check = await TeamsTokenValidator.ValidateAsync(
                request.Header("Authorization"),
                appId,
                serviceUrl,
                time.GetUtcNow().UtcDateTime,
                cache,
                token => LoadKeysAsync(c, token),
                ct
            );
            if (!check.Valid)
                return ChatInboundVerdict.Reject(check.Reason);
            if (IsAllowedServiceUrl(c, check.ServiceUrl))
                cache.SetServiceUrl(c.Id, check.ServiceUrl.TrimEnd('/') + "/");
            return TeamsActivityMapper.Map(connection, c, doc.RootElement);
        }
    }

    public IEnumerable<string> SecretValues() =>
        options
            .Value.Connections.Select(c => c.SecretEnv)
            .Where(name => name.Length > 0)
            .Select(Environment.GetEnvironmentVariable)
            .Where(value => !string.IsNullOrEmpty(value))!;

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static string MarkerText(string marker) => "ref " + marker;

    private static string BotId(TeamsConnection c) =>
        "28:" + (Environment.GetEnvironmentVariable(c.AppIdEnv) ?? "");

    /// <summary>Returns the team of a served channel, or throws when the channel is not configured.</summary>
    private static string Room(TeamsConnection c, string channelId) =>
        c.Rooms.FirstOrDefault(r => r.ChannelId == channelId)?.TeamId
        ?? throw new ChatTransportException("teams.room_not_configured");

    private string ServiceUrl(TeamsConnection c) => cache.ServiceUrl(c.Id) ?? c.ServiceUrl;

    private static bool IsAllowedServiceUrl(TeamsConnection c, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == "https"
        && uri.UserInfo.Length == 0
        && (
            c.AllowCustomHosts
            || HostIs(url, "trafficmanager.net")
            || HostIs(url, "botframework.com")
            || HostIs(url, "teams.microsoft.com")
            || HostIs(url, "microsoft.us")
        );

    private TeamsConnection Raw(ChatConnectionInfo connection) =>
        options.Value.Connections.SingleOrDefault(x => x.Id == connection.Id)
        ?? throw new ChatTransportException("chat.connection_unavailable");

    private static ChatConnectionInfo ToInfo(TeamsConnection c) =>
        new(
            ChatChannelKind.Teams,
            c.Id,
            c.TenantId,
            BotId(c),
            c.MaxMessageChars,
            c.Rooms.Select(x => x.ChannelId).ToArray(),
            ChatTransport.Push
        );

    private ChatInboundMessage? GraphMessage(
        ChatConnectionInfo connection,
        JsonElement node,
        string roomId,
        string rootId,
        TeamsConnection c
    )
    {
        if (
            TeamsActivityMapper.Str(node, "messageType") is { Length: > 0 } type
            && type != "message"
        )
            return null;
        var id = TeamsActivityMapper.Str(node, "id");
        if (
            id.Length == 0
            || !DateTime.TryParse(
                TeamsActivityMapper.Str(node, "createdDateTime"),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal
                    | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var created
            )
        )
            return null;
        var from = node.TryGetProperty("from", out var f) ? f : default;
        var actor = "";
        if (from.ValueKind == JsonValueKind.Object)
        {
            if (from.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
                actor = TeamsActivityMapper.Str(user, "id");
            else if (
                from.TryGetProperty("application", out var app)
                && app.ValueKind == JsonValueKind.Object
                && TeamsActivityMapper.Str(app, "id")
                    == (Environment.GetEnvironmentVariable(c.AppIdEnv) ?? "-")
            )
                actor = connection.BotUserId;
        }
        if (actor.Length == 0)
            return null;
        var body = node.TryGetProperty("body", out var b) ? b : default;
        var content = TeamsActivityMapper.Str(body, "content");
        var text =
            TeamsActivityMapper.Str(body, "contentType") == "html"
                ? WebUtility.HtmlDecode(HtmlTags().Replace(content, ""))
                : content;
        return new ChatInboundMessage(
            ChatChannelKind.Teams,
            connection.Id,
            roomId,
            rootId,
            id,
            actor,
            text.Trim(),
            created,
            created,
            node.TryGetProperty("lastEditedDateTime", out var edited)
                && edited.ValueKind == JsonValueKind.String,
            false
        );
    }

    private async Task<string> TokenAsync(TeamsConnection c, string scope, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var key = c.Id + "|" + scope;
        if (cache.Get(key, now) is { } cached)
            return cached;
        var appId = Environment.GetEnvironmentVariable(c.AppIdEnv);
        var secret = Environment.GetEnvironmentVariable(c.SecretEnv);
        if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(secret))
            throw new ChatTransportException("teams.credentials_missing", 401);
        try
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                $"{c.LoginHost.TrimEnd('/')}/{c.AadTenantId}/oauth2/v2.0/token"
            )
            {
                Content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["grant_type"] = "client_credentials",
                        ["client_id"] = appId,
                        ["client_secret"] = secret,
                        ["scope"] = scope,
                    }
                ),
            };
            using var response = await factory.CreateClient(ClientName).SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
                throw new ChatTransportException(
                    "teams.token_exchange_failed",
                    response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                        ? 401
                        : (int)response.StatusCode
                );
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var token = TeamsActivityMapper.Str(doc.RootElement, "access_token");
            var lifetime =
                doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s)
                    ? s
                    : 0;
            if (token.Length == 0 || lifetime <= 0)
                throw new ChatTransportException("teams.token_exchange_failed", 401);
            cache.Set(key, token, now.AddSeconds(lifetime));
            return token;
        }
        catch (HttpRequestException)
        {
            throw new ChatTransportException("teams.network");
        }
        catch (JsonException)
        {
            throw new ChatTransportException("teams.invalid_json");
        }
    }

    private async Task<JsonDocument> CallAsync(
        TeamsConnection c,
        HttpMethod verb,
        string url,
        string scope,
        object? body,
        CancellationToken ct
    )
    {
        var token = await TokenAsync(c, scope, ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var message = new HttpRequestMessage(verb, url);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
                message.Content = new StringContent(
                    JsonSerializer.Serialize(body),
                    new UTF8Encoding(false),
                    "application/json"
                );
            using var response = await factory
                .CreateClient(ClientName)
                .SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new ChatTransportException(
                    "teams.rate_limited",
                    429,
                    response.Headers.RetryAfter?.Delta
                );
            // 401 drops the cached token so the next cycle re-authenticates; 403 covers a blocked/uninstalled app,
            // a missing RSC consent or a private channel and must not be retried blindly.
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                cache.Set(c.Id + "|" + scope, "", DateTime.MinValue);
                throw new ChatTransportException("teams.http_auth", 401);
            }
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new ChatTransportException("teams.forbidden", 403);
            if (!response.IsSuccessStatusCode)
                throw new ChatTransportException("teams.http_error", (int)response.StatusCode);
            var raw = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (raw.Length > 4_000_000)
                throw new ChatTransportException("teams.response_too_large");
            return JsonDocument.Parse(raw.Length == 0 ? "{}"u8.ToArray() : raw);
        }
        catch (HttpRequestException)
        {
            throw new ChatTransportException("teams.network");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatTransportException("teams.timeout");
        }
        catch (JsonException)
        {
            throw new ChatTransportException("teams.invalid_json");
        }
    }

    private async Task<IReadOnlyDictionary<string, JsonElement>> LoadKeysAsync(
        TeamsConnection c,
        CancellationToken ct
    )
    {
        var client = factory.CreateClient(ClientName);
        using var meta = JsonDocument.Parse(await client.GetStringAsync(KeySetMetadata, ct));
        var jwks = TeamsActivityMapper.Str(meta.RootElement, "jwks_uri");
        if (!c.AllowCustomHosts && !HostIs(jwks, "login.botframework.com"))
            throw new ChatTransportException("teams.invalid_key_set");
        using var set = JsonDocument.Parse(await client.GetStringAsync(jwks, ct));
        return set
            .RootElement.GetProperty("keys")
            .EnumerateArray()
            .Where(k => TeamsActivityMapper.Str(k, "kid").Length > 0)
            .ToDictionary(k => TeamsActivityMapper.Str(k, "kid"), k => k.Clone());
    }

    private static bool HostIs(string url, string suffix) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == "https"
        && uri.UserInfo.Length == 0
        && (
            uri.Host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)
        );

    [GeneratedRegex(@"\A[A-Za-z0-9:@._;=-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EnvName();

    [GeneratedRegex(@"<[^>]{0,2000}>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTags();
}
