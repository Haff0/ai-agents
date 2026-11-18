using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Chat.Teams;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffChannels;

public sealed class TeamsChannelTests
{
    private const string AppId = "11111111-2222-3333-4444-555555555555";
    private const string AadTenant = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const string ServiceUrl = "https://smba.trafficmanager.net/teams/";
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly ChatConnectionInfo Info = new(
        ChatChannelKind.Teams,
        "teams-main",
        Guid.NewGuid(),
        "28:" + AppId,
        3500,
        ["19:chan@thread.tacv2"],
        ChatTransport.Push
    );

    private static TeamsConnection Config() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            Id = "teams-main",
            AadTenantId = AadTenant,
            AppIdEnv = "HAFF_TEST_TEAMS_APP_ID",
            SecretEnv = "HAFF_TEST_TEAMS_SECRET",
            Rooms = [new TeamsRoom { TeamId = "team-1", ChannelId = "19:chan@thread.tacv2" }],
            CapabilitiesVerified = true,
            CapabilityEvidence = "test-only-fake-not-live",
        };

    // ---- JWT -------------------------------------------------------------------------------------------------

    private static string B64(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Token(
        RSA key,
        string kid = "kid-1",
        string issuer = TeamsTokenValidator.Issuer,
        string audience = AppId,
        string serviceUrl = ServiceUrl,
        DateTime? expires = null,
        DateTime? notBefore = null,
        string alg = "RS256"
    )
    {
        var header = B64(
            Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(
                    new
                    {
                        alg,
                        typ = "JWT",
                        kid,
                    }
                )
            )
        );
        var payload = B64(
            Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(
                    new Dictionary<string, object>
                    {
                        ["iss"] = issuer,
                        ["aud"] = audience,
                        ["serviceurl"] = serviceUrl,
                        ["exp"] = new DateTimeOffset(
                            expires ?? Now.AddHours(1)
                        ).ToUnixTimeSeconds(),
                        ["nbf"] = new DateTimeOffset(
                            notBefore ?? Now.AddMinutes(-1)
                        ).ToUnixTimeSeconds(),
                    }
                )
            )
        );
        var signature = key.SignData(
            Encoding.ASCII.GetBytes(header + "." + payload),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        return $"{header}.{payload}.{B64(signature)}";
    }

    private static Func<CancellationToken, Task<IReadOnlyDictionary<string, JsonElement>>> Keys(
        RSA key,
        string kid = "kid-1"
    )
    {
        var p = key.ExportParameters(false);
        var jwk = JsonDocument
            .Parse(
                JsonSerializer.Serialize(
                    new
                    {
                        kty = "RSA",
                        kid,
                        n = B64(p.Modulus!),
                        e = B64(p.Exponent!),
                    }
                )
            )
            .RootElement.Clone();
        return _ =>
            Task.FromResult<IReadOnlyDictionary<string, JsonElement>>(
                new Dictionary<string, JsonElement> { [kid] = jwk }
            );
    }

    private static Task<TeamsTokenValidator.Result> Validate(
        string token,
        RSA key,
        string serviceUrl = ServiceUrl,
        string appId = AppId,
        string prefix = "Bearer "
    ) =>
        TeamsTokenValidator.ValidateAsync(
            prefix + token,
            appId,
            serviceUrl,
            Now,
            new TeamsTokenCache(),
            Keys(key),
            default
        );

    [Fact]
    public async Task A_correct_connector_token_is_accepted()
    {
        using var key = RSA.Create(2048);
        var result = await Validate(Token(key), key);
        Assert.True(result.Valid, result.Reason);
        Assert.Equal(ServiceUrl, result.ServiceUrl);
    }

    [Fact]
    public async Task Wrong_issuer_audience_expiry_signature_algorithm_and_service_url_are_all_refused()
    {
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        Assert.Equal(
            "teams.token_issuer",
            (await Validate(Token(key, issuer: "https://evil.example"), key)).Reason
        );
        Assert.Equal(
            "teams.token_audience",
            (await Validate(Token(key, audience: "someone-else"), key)).Reason
        );
        Assert.Equal(
            "teams.token_expired",
            (await Validate(Token(key, expires: Now.AddMinutes(-6)), key)).Reason
        );
        Assert.Equal(
            "teams.token_not_yet_valid",
            (await Validate(Token(key, notBefore: Now.AddMinutes(6)), key)).Reason
        );
        Assert.Equal("teams.token_signature", (await Validate(Token(other), key)).Reason);
        Assert.Equal("teams.token_alg", (await Validate(Token(key, alg: "none"), key)).Reason);
        Assert.Equal(
            "teams.token_service_url",
            (await Validate(Token(key), key, serviceUrl: "https://attacker.example/")).Reason
        );
        Assert.Equal(
            "teams.token_unknown_key",
            (await Validate(Token(key, kid: "other-kid"), key)).Reason
        );
        Assert.Equal(
            "teams.token_missing",
            (await Validate(Token(key), key, prefix: "Basic ")).Reason
        );
        Assert.Equal("teams.token_malformed", (await Validate("a.b", key)).Reason);
    }

    [Fact]
    public async Task Expiry_allows_the_documented_five_minute_clock_skew_only()
    {
        using var key = RSA.Create(2048);
        Assert.True((await Validate(Token(key, expires: Now.AddMinutes(-4)), key)).Valid);
        Assert.False((await Validate(Token(key, expires: Now.AddMinutes(-6)), key)).Valid);
    }

    // ---- activities ------------------------------------------------------------------------------------------

    private static JsonElement Activity(
        string text = "<at>Haff</at> Hey Haff, giúp mình",
        string type = "message",
        string conversationType = "channel",
        string tenant = AadTenant,
        string conversationId = "19:chan@thread.tacv2;messageid=1700000000001",
        string mentionedId = "28:" + AppId,
        string? aad = "user-aad-1"
    ) =>
        JsonDocument
            .Parse(
                JsonSerializer.Serialize(
                    new
                    {
                        type,
                        id = "1700000000099",
                        channelId = "msteams",
                        serviceUrl = ServiceUrl,
                        timestamp = "2026-11-01T12:00:00Z",
                        text,
                        from = new { id = "29:user", aadObjectId = aad },
                        recipient = new { id = "28:" + AppId },
                        conversation = new
                        {
                            id = conversationId,
                            conversationType,
                            tenantId = tenant,
                        },
                        channelData = new
                        {
                            tenant = new { id = tenant },
                            channel = new { id = "19:chan@thread.tacv2" },
                        },
                        entities = new[]
                        {
                            new
                            {
                                type = "mention",
                                text = "<at>Haff</at>",
                                mentioned = new { id = mentionedId, name = "Haff" },
                            },
                        },
                    }
                )
            )
            .RootElement.Clone();

    [Fact]
    public void A_channel_message_becomes_a_clean_inbound_message_in_its_thread()
    {
        var verdict = TeamsActivityMapper.Map(Info, Config(), Activity());
        Assert.Equal(ChatInboundStatus.Accepted, verdict.Status);
        var message = Assert.Single(verdict.Messages!);
        Assert.Equal("19:chan@thread.tacv2", message.RoomId);
        Assert.Equal("1700000000001", message.RootId);
        Assert.Equal("1700000000099", message.MessageId);
        Assert.Equal("user-aad-1", message.ActorId);
        Assert.Equal("Hey Haff, giúp mình", message.Text);
        Assert.Equal("giúp mình", Hrm.Application.Features.Chat.HaffTrigger.Parse(message.Text));
    }

    [Fact]
    public void Only_the_mention_of_this_bot_is_removed()
    {
        var other = Activity(
            text: "<at>Haff</at> Hey Haff <at>Dana</at> review",
            mentionedId: "28:someone-else"
        );
        Assert.Contains("<at>Haff</at>", TeamsActivityMapper.StripBotMention(other, "28:" + AppId));
        var own = Activity(text: "<at>Haff</at> Hey Haff <at>Dana</at> review");
        Assert.Equal(
            "Hey Haff <at>Dana</at> review",
            TeamsActivityMapper.StripBotMention(own, "28:" + AppId)
        );
    }

    [Fact]
    public void A_user_from_another_AAD_tenant_is_rejected_not_served()
    {
        var verdict = TeamsActivityMapper.Map(
            Info,
            Config(),
            Activity(tenant: "99999999-9999-9999-9999-999999999999")
        );
        Assert.Equal(ChatInboundStatus.Unauthorized, verdict.Status);
        Assert.Equal("teams.tenant_mismatch", verdict.Reason);
    }

    [Theory]
    [InlineData("messageUpdate", "channel")]
    [InlineData("messageDelete", "channel")]
    [InlineData("conversationUpdate", "channel")]
    [InlineData("message", "personal")]
    [InlineData("message", "groupChat")]
    public void Edits_deletes_installs_and_non_channel_chats_never_start_a_turn(
        string type,
        string kind
    )
    {
        var verdict = TeamsActivityMapper.Map(
            Info,
            Config(),
            Activity(type: type, conversationType: kind)
        );
        Assert.Equal(ChatInboundStatus.Ignored, verdict.Status);
    }

    [Fact]
    public void A_new_top_level_message_is_its_own_thread_root()
    {
        var verdict = TeamsActivityMapper.Map(
            Info,
            Config(),
            Activity(conversationId: "19:chan@thread.tacv2")
        );
        var message = Assert.Single(verdict.Messages!);
        Assert.Equal(message.MessageId, message.RootId);
    }

    [Fact]
    public void Formatter_breaks_every_tag_so_model_output_cannot_become_markup()
    {
        var text = new TeamsFormatter().Format("<at>everyone</at> <script>x</script> <b>hi</b>");
        Assert.False(text.Contains("<at>", StringComparison.Ordinal));
        Assert.False(text.Contains("<script>", StringComparison.Ordinal));
        Assert.False(text.Contains("<b>", StringComparison.Ordinal));
        Assert.Contains("everyone", text);
    }

    // ---- adapter over a fake connector ------------------------------------------------------------------------

    private sealed class FakeConnector : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body)> Calls { get; } = [];
        public int TokenCalls { get; private set; }
        public HttpStatusCode SendStatus { get; set; } = HttpStatusCode.OK;
        public string SendBody { get; set; } = "{\"id\":\"1700000000555\"}";

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            Calls.Add((request.Method.Method, url, body));
            if (url.Contains("/oauth2/v2.0/token"))
            {
                TokenCalls++;
                return Task.FromResult(Json("{\"access_token\":\"tok-1\",\"expires_in\":3600}"));
            }
            if (url.Contains("/pagedmembers"))
                return Task.FromResult(
                    Json("{\"members\":[{\"id\":\"29:a\",\"aadObjectId\":\"user-aad-1\"}]}")
                );
            if (url.EndsWith("/activities", StringComparison.Ordinal))
                return Task.FromResult(
                    new HttpResponseMessage(SendStatus)
                    {
                        Content = new StringContent(SendBody, Encoding.UTF8, "application/json"),
                    }
                );
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static (TeamsChannelAdapter Adapter, FakeConnector Connector) Adapter()
    {
        Environment.SetEnvironmentVariable("HAFF_TEST_TEAMS_APP_ID", AppId);
        Environment.SetEnvironmentVariable("HAFF_TEST_TEAMS_SECRET", "test-only-teams-secret");
        var connector = new FakeConnector();
        var options = Options.Create(
            new TeamsChatOptions { Enabled = true, Connections = [Config()] }
        );
        return (
            new TeamsChannelAdapter(
                new Factory(connector),
                options,
                new TeamsTokenCache(),
                new FixedTime(Now)
            ),
            connector
        );
    }

    [Fact]
    public async Task Replies_go_into_the_thread_as_plain_text_with_a_marker_and_return_the_server_id()
    {
        var (adapter, connector) = Adapter();
        var info = adapter.Connections.Single();
        var result = await adapter.SendAsync(
            info,
            new ChatSendRequest("19:chan@thread.tacv2", "1700000000001", "", "haffabc", "xin chào"),
            default
        );
        Assert.Equal("1700000000555", result.ExternalId);
        var send = connector.Calls.Single(x =>
            x.Url.EndsWith("/activities", StringComparison.Ordinal)
        );
        Assert.Contains("19:chan@thread.tacv2;messageid=1700000000001/activities", send.Url);
        using var body = JsonDocument.Parse(send.Body);
        Assert.Equal("plain", body.RootElement.GetProperty("textFormat").GetString());
        Assert.Equal("1700000000001", body.RootElement.GetProperty("replyToId").GetString());
        Assert.Contains("ref haffabc", body.RootElement.GetProperty("text").GetString());
        Assert.DoesNotContain("test-only-teams-secret", send.Body);
    }

    [Fact]
    public async Task The_app_token_is_cached_between_calls()
    {
        var (adapter, connector) = Adapter();
        var info = adapter.Connections.Single();
        await adapter.MembersAsync(info, "19:chan@thread.tacv2", "c", default);
        await adapter.MembersAsync(info, "19:chan@thread.tacv2", "c", default);
        Assert.Equal(1, connector.TokenCalls);
    }

    [Fact]
    public async Task Members_include_the_bot_and_use_AAD_object_ids()
    {
        var (adapter, _) = Adapter();
        var members = await adapter.MembersAsync(
            adapter.Connections.Single(),
            "19:chan@thread.tacv2",
            "c",
            default
        );
        Assert.Contains("user-aad-1", members);
        Assert.Contains("28:" + AppId, members);
    }

    [Fact]
    public async Task Rooms_that_are_not_configured_and_blocked_apps_are_refused_without_retrying_blindly()
    {
        var (adapter, connector) = Adapter();
        var info = adapter.Connections.Single();
        await Assert.ThrowsAsync<ChatTransportException>(() =>
            adapter.SendAsync(
                info,
                new ChatSendRequest("19:other@thread.tacv2", "1", "", "m", "x"),
                default
            )
        );
        connector.SendStatus = HttpStatusCode.Forbidden;
        var blocked = await Assert.ThrowsAsync<ChatTransportException>(() =>
            adapter.SendAsync(
                info,
                new ChatSendRequest("19:chan@thread.tacv2", "1", "", "m", "x"),
                default
            )
        );
        Assert.Equal(403, blocked.Status);
        connector.SendStatus = HttpStatusCode.TooManyRequests;
        var limited = await Assert.ThrowsAsync<ChatTransportException>(() =>
            adapter.SendAsync(
                info,
                new ChatSendRequest("19:chan@thread.tacv2", "1", "", "m", "x"),
                default
            )
        );
        Assert.Equal(429, limited.Status);
    }

    [Fact]
    public void Capabilities_say_push_only_and_server_assigned_ids()
    {
        var (adapter, _) = Adapter();
        Assert.False(adapter.Capabilities.SupportsPull);
        Assert.True(adapter.Capabilities.SupportsPush);
        Assert.Equal(ReplyCorrelation.MarkerLookup, adapter.Capabilities.ReplyCorrelation);
    }

    [Fact]
    public void An_unverified_or_malformed_connection_is_refused_before_any_traffic()
    {
        var c = Config();
        c.CapabilitiesVerified = false;
        Assert.Equal(
            "teams.capabilities_unverified",
            Assert.Throws<ChatTransportException>(() => TeamsChannelAdapter.Profile(c)).Code
        );
        c = Config();
        c.AadTenantId = "not-a-guid";
        Assert.Equal(
            "teams.invalid_connection",
            Assert.Throws<ChatTransportException>(() => TeamsChannelAdapter.Profile(c)).Code
        );
        c = Config();
        c.ServiceUrl = "https://attacker.example/";
        Assert.Equal(
            "teams.invalid_connection",
            Assert.Throws<ChatTransportException>(() => TeamsChannelAdapter.Profile(c)).Code
        );
        TeamsChannelAdapter.Profile(Config());
    }
}
