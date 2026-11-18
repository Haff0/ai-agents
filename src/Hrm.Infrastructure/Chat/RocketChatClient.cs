using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat;

/// <summary>Candidate Rocket7.10 profile. No traffic until operator verifies the actual server capabilities.</summary>
public sealed class RocketChatClient(
    IHttpClientFactory factory,
    Hrm.Application.Abstractions.Notifications.IHostResolver resolver
) : IRocketChatClient
{
    public const string ClientName = "haff-rocket";
    private const string VersionedApiRoot = "api/v1/";
    private const string UnversionedApiRoot = "api/";
    private const int RequestTimeoutSeconds = 30;
    private const int MaxResponseBytes = 2_000_000;
    private const int ReadBufferBytes = 8192;
    private static readonly Regex Identifier = new(
        @"\A[A-Za-z0-9_-]{1,128}\z",
        RegexOptions.NonBacktracking
    );

    public static bool ValidId(string? value) => value is not null && Identifier.IsMatch(value);

    public async Task VerifyIdentityAsync(RocketConnection c, CancellationToken ct)
    {
        // Rocket 8.x publishes the server version at /api/info; /api/v1/info answers 404 there.
        using var info = await CallAsync(c, "info", null, ct, UnversionedApiRoot);
        if (String(info.RootElement, "version") != c.VerifiedVersion)
            throw new ChatTransportException("rocket.version_changed", 403);
        using var doc = await CallAsync(c, "me", null, ct);
        if (String(doc.RootElement, "_id") != c.UserId)
            throw new ChatTransportException("rocket.identity_mismatch", 403);
    }

    public async Task<IReadOnlyList<string>> MembersAsync(
        RocketConnection c,
        string roomId,
        string kind,
        CancellationToken ct
    )
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; page < c.MaxPages; page++)
        {
            using var doc = await CallAsync(
                c,
                Kind(kind)
                    + ".members?roomId="
                    + Escape(roomId)
                    + "&count=100&offset="
                    + page * 100,
                null,
                ct
            );
            var rows = doc.RootElement.GetProperty("members");
            foreach (var member in rows.EnumerateArray())
            {
                var id = String(member, "_id");
                if (!ValidId(id))
                    throw new ChatTransportException("rocket.invalid_member");
                result.Add(id);
            }
            if (
                rows.GetArrayLength() < 100
                && result.Count >= doc.RootElement.GetProperty("total").GetInt32()
            )
                return result.ToArray();
        }
        throw new ChatTransportException("rocket.members_page_limit");
    }

    public async Task<RocketBatch> ReadAsync(
        RocketConnection c,
        string roomId,
        string kind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    )
    {
        // Rocket 8.x ignores the `query` parameter of {channels,groups}.messages, so those endpoints cannot be
        // windowed by _updatedAt. chat.syncMessages returns every message of the room updated after lastUpdate,
        // thread replies included, so one bounded call replaces room-history plus per-thread enumeration.
        _ = Kind(kind);
        using var doc = await CallAsync(
            c,
            "chat.syncMessages?roomId="
                + Escape(roomId)
                + "&lastUpdate="
                + Escape(since.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")),
            null,
            ct
        );
        var messages = new Dictionary<string, RocketMessage>(StringComparer.Ordinal);
        foreach (
            var node in doc
                .RootElement.GetProperty("result")
                .GetProperty("updated")
                .EnumerateArray()
        )
        {
            var row = Message(node);
            if (row.RoomId != roomId)
                throw new ChatTransportException("rocket.invalid_message_page");
            // Outside the window: older than the overlap start (millisecond rounding) or newer than this cycle's
            // upper bound. The latter is read by the next cycle because the checkpoint advances only to `until`.
            if (row.UpdatedUtc < since || row.UpdatedUtc > until)
                continue;
            messages[row.Id] = row;
            if (messages.Count > 5000)
                throw new ChatTransportException("rocket.batch_limit");
        }
        return new RocketBatch(
            messages
                .Values.OrderBy(x => x.CreatedUtc)
                .ThenBy(x => x.Id, StringComparer.Ordinal)
                .ToArray()
        );
    }

    public async Task<IReadOnlyList<RocketMessage>> ThreadAsync(
        RocketConnection c,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    )
    {
        var result = new List<RocketMessage>();
        var root = await FindAsync(c, rootId, ct);
        if (root is null || root.RoomId != roomId || root.RootId != rootId)
            throw new ChatTransportException("rocket.root_unavailable");
        result.Add(root);
        // Rocket 8.9 rejects `query` on chat.getThreadMessages (400 "must NOT have additional properties"), so the
        // anchor is applied here: newest first, offset paging, stop once enough replies at or before the anchor are in.
        var atOrBeforeAnchor = 0;
        for (var page = 0; page < c.MaxPages; page++)
        {
            using var doc = await CallAsync(
                c,
                "chat.getThreadMessages?tmid="
                    + Escape(rootId)
                    + "&count=100&offset="
                    + page * 100
                    + "&sort="
                    + Escape("{\"ts\":-1,\"_id\":-1}"),
                null,
                ct
            );
            var rows = doc.RootElement.GetProperty("messages");
            foreach (var node in rows.EnumerateArray())
            {
                var row = Message(node);
                if (row.RoomId != roomId || row.RootId != rootId)
                    throw new ChatTransportException("rocket.thread_mismatch");
                if (row.CreatedUtc > anchor)
                    continue;
                result.Add(row);
                atOrBeforeAnchor++;
            }
            if (rows.GetArrayLength() < 100 || atOrBeforeAnchor >= 100)
                break;
        }
        return result;
    }

    public async Task<RocketMessage?> FindAsync(RocketConnection c, string id, CancellationToken ct)
    {
        try
        {
            using var doc = await CallAsync(c, "chat.getMessage?msgId=" + Escape(id), null, ct);
            return Message(doc.RootElement.GetProperty("message"));
        }
        catch (ChatTransportException ex)
            when (ex.Status == 404 || ex.Code == "rocket.message_not_found")
        {
            return null;
        }
    }

    public async Task SendAsync(
        RocketConnection c,
        string roomId,
        string rootId,
        string id,
        string text,
        CancellationToken ct
    )
    {
        if (!ValidId(id) || text.Length > c.MaxMessageChars)
            throw new ChatTransportException("rocket.invalid_reply");
        using var doc = await CallAsync(
            c,
            "chat.sendMessage",
            new
            {
                message = new
                {
                    _id = id,
                    rid = roomId,
                    tmid = rootId,
                    msg = text,
                },
            },
            ct
        );
        var sent = Message(doc.RootElement.GetProperty("message"));
        if (
            sent.Id != id
            || sent.RoomId != roomId
            || sent.RootId != rootId
            || sent.ActorId != c.UserId
            || sent.Text != text
        )
            throw new ChatTransportException("rocket.send_mismatch");
    }

    private async Task<JsonDocument> CallAsync(
        RocketConnection c,
        string endpoint,
        object? body,
        CancellationToken ct,
        string apiRoot = VersionedApiRoot
    )
    {
        using var request = await BuildRequestAsync(c, endpoint, body, apiRoot, ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            using var response = await factory
                .CreateClient(ClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            ThrowForHttpStatus(response);
            var bytes = await ReadBoundedAsync(response, timeout.Token);
            return ParseOrThrow(response, bytes);
        }
        catch (HttpRequestException)
        {
            throw new ChatTransportException("rocket.network");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatTransportException("rocket.timeout");
        }
        catch (JsonException)
        {
            throw new ChatTransportException("rocket.invalid_json");
        }
    }

    private async Task<HttpRequestMessage> BuildRequestAsync(
        RocketConnection c,
        string endpoint,
        object? body,
        string apiRoot,
        CancellationToken ct
    )
    {
        RequireProfile(c);
        var token = Environment.GetEnvironmentVariable(c.TokenEnv);
        if (string.IsNullOrWhiteSpace(token))
            throw new ChatTransportException("rocket.token_missing", 401);
        var uri = new Uri(new Uri(c.BaseUrl.TrimEnd('/') + "/"), apiRoot + endpoint);
        if (!c.AllowPrivateHost)
            await RequirePublicResolutionAsync(uri, ct);
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, uri);
        request.Headers.Add("X-User-Id", c.UserId);
        request.Headers.Add("X-Auth-Token", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task RequirePublicResolutionAsync(Uri uri, CancellationToken ct)
    {
        var addresses = await resolver.ResolveAsync(uri.IdnHost, ct);
        if (
            addresses.Count == 0
            || addresses.Any(ip =>
                !Hrm.Application.Abstractions.Notifications.IpAddressClassifier.IsPublic(ip)
            )
        )
            throw new ChatTransportException("rocket.private_resolution_not_allowed");
    }

    /// <summary>Rocket answers API-level failures with 400 and a JSON body, so only other non-success codes stop here.</summary>
    private static void ThrowForHttpStatus(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.BadRequest)
            return;
        var retry =
            response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow);
        throw new ChatTransportException(
            "rocket.http_" + (int)response.StatusCode,
            (int)response.StatusCode,
            retry
        );
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpResponseMessage response,
        CancellationToken ct
    )
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var bytes = new byte[ReadBufferBytes];
        int read;
        while ((read = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new ChatTransportException("rocket.response_limit");
            buffer.Write(bytes, 0, read);
        }
        return buffer.ToArray();
    }

    private static JsonDocument ParseOrThrow(HttpResponseMessage response, byte[] bytes)
    {
        var doc = JsonDocument.Parse(bytes);
        if (
            doc.RootElement.TryGetProperty("success", out var success)
            && success.ValueKind == JsonValueKind.False
        )
        {
            var notFound =
                String(doc.RootElement, "errorType")
                is "error-message-not-found"
                    or "error-invalid-message";
            doc.Dispose();
            throw new ChatTransportException(
                notFound ? "rocket.message_not_found" : "rocket.api_failure",
                (int)response.StatusCode
            );
        }
        if (!response.IsSuccessStatusCode)
        {
            doc.Dispose();
            throw new ChatTransportException("rocket.http_400", 400);
        }
        return doc;
    }

    public static void RequireProfile(RocketConnection c)
    {
        if (
            !c.CapabilitiesVerified
            || string.IsNullOrWhiteSpace(c.VerifiedVersion)
            || string.IsNullOrWhiteSpace(c.CapabilityEvidence)
        )
            throw new ChatTransportException("rocket.capabilities_unverified");
        if (
            !Uri.TryCreate(c.BaseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
            || uri.GetLeftPart(UriPartial.Authority) != c.AllowedOrigin
            || !ValidId(c.UserId)
            || !Regex.IsMatch(c.TokenEnv, @"\A[A-Z][A-Z0-9_]{0,127}\z")
        )
            throw new ChatTransportException("rocket.invalid_connection");
        if (
            !c.AllowPrivateHost
            && (
                uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || !uri.Host.Contains('.')
                || new[] { ".local", ".internal", ".lan", ".corp", ".home.arpa" }.Any(s =>
                    uri.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase)
                )
                || (
                    IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)
                    && !Hrm.Application.Abstractions.Notifications.IpAddressClassifier.IsPublic(ip)
                )
            )
        )
            throw new ChatTransportException("rocket.private_host_not_allowed");
    }

    private static RocketMessage Message(JsonElement node)
    {
        var id = String(node, "_id");
        var room = String(node, "rid");
        var actor = String(node.GetProperty("u"), "_id");
        var root = String(node, "tmid");
        if (root.Length == 0)
            root = id;
        if (!ValidId(id) || !ValidId(room) || !ValidId(root) || !ValidId(actor))
            throw new ChatTransportException("rocket.invalid_message");
        return new RocketMessage(
            id,
            room,
            root,
            actor,
            String(node, "msg"),
            node.GetProperty("ts").GetDateTime().ToUniversalTime(),
            node.GetProperty("_updatedAt").GetDateTime().ToUniversalTime(),
            node.TryGetProperty("editedAt", out _),
            String(node, "t").Length > 0
        );
    }

    private static string String(JsonElement node, string key) =>
        node.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";

    private static string Kind(string kind) =>
        kind switch
        {
            "c" => "channels",
            "p" => "groups",
            _ => throw new ChatTransportException("rocket.dm_disabled"),
        };

    private static string Escape(string text) => Uri.EscapeDataString(text);
}
