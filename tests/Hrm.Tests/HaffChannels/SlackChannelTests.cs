using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Chat.Slack;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.HaffSupporterV1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.HaffChannels;

public sealed class SlackChannelTests
{
    private static readonly ChatConnectionInfo Info = new(
        ChatChannelKind.Slack,
        "slack-main",
        Guid.NewGuid(),
        "U0BOT",
        3500,
        ["C0ROOM"],
        ChatTransport.Push
    );

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static string Message(
        string text = "Hey Haff, giúp mình",
        string ts = "1700000000.000100",
        string? thread = null,
        string? subtype = null,
        string? botId = null,
        string channelType = "channel",
        string user = "U0USER"
    ) =>
        JsonSerializer.Serialize(
            new
            {
                type = "event_callback",
                team_id = "T0TEAM",
                @event = new
                {
                    type = "message",
                    channel = "C0ROOM",
                    channel_type = channelType,
                    user,
                    text,
                    ts,
                    thread_ts = thread,
                    subtype,
                    bot_id = botId,
                },
            }
        );

    [Fact]
    public void Signature_follows_the_documented_v0_scheme_and_is_compared_in_constant_time()
    {
        const string secret = "test-only-signing-secret";
        const string stamp = "1700000000";
        var body = Encoding.UTF8.GetBytes("{\"a\":1}");
        var mac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes("v0:" + stamp + ":{\"a\":1}")
        );
        var good = "v0=" + Convert.ToHexString(mac).ToLowerInvariant();
        Assert.True(SlackChannelAdapter.SignatureMatches(secret, stamp, body, good));
        Assert.False(SlackChannelAdapter.SignatureMatches(secret, stamp, body, good[..^1] + "0"));
        Assert.False(SlackChannelAdapter.SignatureMatches(secret, "1700000001", body, good));
        Assert.False(SlackChannelAdapter.SignatureMatches("another-secret", stamp, body, good));
        Assert.False(SlackChannelAdapter.SignatureMatches(secret, stamp, body, ""));
    }

    [Fact]
    public void Mapper_keeps_the_thread_root_and_uses_the_message_as_its_own_root_in_the_room()
    {
        using var doc = JsonDocument.Parse(Message(thread: "1700000000.000001"));
        var inThread = Assert.Single(SlackEventMapper.FromCallback(Info, doc.RootElement));
        Assert.Equal("1700000000.000001", inThread.RootId);
        Assert.Equal("1700000000.000100", inThread.MessageId);
        using var top = JsonDocument.Parse(Message());
        var room = Assert.Single(SlackEventMapper.FromCallback(Info, top.RootElement));
        Assert.Equal(room.MessageId, room.RootId);
        Assert.Equal("C0ROOM", room.RoomId);
        Assert.Equal(ChatChannelKind.Slack, room.Channel);
    }

    [Theory]
    [InlineData("message_changed", null, "channel")]
    [InlineData("message_deleted", null, "channel")]
    [InlineData("bot_message", null, "channel")]
    [InlineData(null, "B0OTHER", "channel")]
    [InlineData(null, null, "im")]
    [InlineData(null, null, "mpim")]
    public void Edits_deletes_bots_and_direct_messages_never_become_input(
        string? subtype,
        string? botId,
        string channelType
    )
    {
        using var doc = JsonDocument.Parse(
            Message(subtype: subtype, botId: botId, channelType: channelType)
        );
        Assert.Empty(SlackEventMapper.FromCallback(Info, doc.RootElement));
    }

    [Fact]
    public void The_bots_own_user_id_is_never_input()
    {
        using var doc = JsonDocument.Parse(Message(user: "U0BOT"));
        Assert.Empty(SlackEventMapper.FromCallback(Info, doc.RootElement));
    }

    [Fact]
    public void Inbound_entities_are_decoded_so_a_quoted_trigger_stays_inactive()
    {
        using var doc = JsonDocument.Parse(Message(text: "&gt; Hey Haff help"));
        var message = Assert.Single(SlackEventMapper.FromCallback(Info, doc.RootElement));
        Assert.Equal("> Hey Haff help", message.Text);
        Assert.Null(Hrm.Application.Features.Chat.HaffTrigger.Parse(message.Text));
    }

    [Fact]
    public void Formatter_escapes_control_characters_and_defuses_broadcasts()
    {
        var text = new SlackFormatter().Format("a & b <!channel> <@U1> @here @everyone");
        Assert.Contains("&amp;", text);
        Assert.False(text.Contains('<'));
        Assert.False(text.Contains('>'));
        Assert.False(text.Contains("@here", StringComparison.Ordinal));
        Assert.False(text.Contains("@everyone", StringComparison.Ordinal));
        Assert.Equal("a & b <!channel>", SlackFormatter.Unescape("a &amp; b &lt;!channel&gt;"));
    }

    [Fact]
    public void Timestamps_round_trip_with_microsecond_precision()
    {
        var parsed = SlackEventMapper.ParseTs("1700000000.000100");
        Assert.NotNull(parsed);
        Assert.Equal("1700000000.000100", SlackEventMapper.FormatTs(parsed.Value));
        Assert.Null(SlackEventMapper.ParseTs("not-a-ts"));
        Assert.Null(SlackEventMapper.ParseTs("1.2.3"));
    }

    // ---- end to end through the gateway, the orchestrator and the fake Slack API -----------------------------

    private static async Task<Guid> BindingAsync(HaffFixture f)
    {
        using var scope = f.Scope();
        var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
        var b = await service.CreateAsync(
            "slack-main",
            "C0ROOM",
            "c",
            null,
            default,
            ChatChannelKind.Slack
        );
        await service.GrantAsync(
            b.Id,
            "U0USER",
            HaffFixtureSubjects.Alice,
            true,
            false,
            false,
            default
        );
        await service.ControlAsync(b.Id, false, false, default);
        return b.Id;
    }

    private static ChatInboundRequest Signed(
        HaffFixture f,
        string body,
        TimeSpan? age = null,
        string? signature = null
    )
    {
        var at = f.Clock.GetUtcNow() - (age ?? TimeSpan.Zero);
        var stamp = at.ToUnixTimeSeconds()
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(HaffFixture.SlackSigningSecret),
            Encoding.UTF8.GetBytes($"v0:{stamp}:{body}")
        );
        return new ChatInboundRequest(
            new Dictionary<string, string>
            {
                ["X-Slack-Request-Timestamp"] = stamp,
                ["X-Slack-Signature"] =
                    signature ?? "v0=" + Convert.ToHexString(mac).ToLowerInvariant(),
            },
            Encoding.UTF8.GetBytes(body),
            f.Clock.GetUtcNow()
        );
    }

    private static async Task<ChatInboundResult> PostAsync(
        HaffFixture f,
        ChatInboundRequest request
    )
    {
        using var scope = f.Scope();
        return await scope
            .ServiceProvider.GetRequiredService<IChatInboundGateway>()
            .AcceptAsync(ChatChannelKind.Slack, "slack-main", request, default);
    }

    private static string Event(
        HaffFixture f,
        string text = "Hey Haff, giúp mình",
        string? ts = null
    )
    {
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        return Message(
            text: text,
            ts: ts ?? SlackEventMapper.FormatTs(f.Clock.GetUtcNow().UtcDateTime)
        );
    }

    [Fact]
    public async Task A_signed_event_creates_one_turn_and_a_redelivery_creates_no_second()
    {
        using var f = new HaffFixture(slack: true);
        await BindingAsync(f);
        var body = Event(f);
        Assert.Equal(200, (await PostAsync(f, Signed(f, body))).StatusCode);
        Assert.Equal(200, (await PostAsync(f, Signed(f, body))).StatusCode);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal("U0USER", turn.ActorId);
        Assert.Equal(turn.MessageId, turn.RootId);
        Assert.Equal(ChatTurnStatus.Pending, turn.Status);
        Assert.NotNull(turn.ProtectedText);
        Assert.DoesNotContain("giúp mình", turn.ProtectedText);
    }

    [Fact]
    public async Task Bad_missing_stale_and_foreign_team_deliveries_are_rejected_and_audited()
    {
        using var f = new HaffFixture(slack: true);
        await BindingAsync(f);
        var body = Event(f);
        Assert.Equal(401, (await PostAsync(f, Signed(f, body, signature: "v0=00"))).StatusCode);
        Assert.Equal(
            401,
            (await PostAsync(f, Signed(f, body, age: TimeSpan.FromMinutes(10)))).StatusCode
        );
        var foreign = body.Replace("T0TEAM", "T0OTHER");
        Assert.Equal(401, (await PostAsync(f, Signed(f, foreign))).StatusCode);
        var unsigned = new ChatInboundRequest(
            new Dictionary<string, string>(),
            Encoding.UTF8.GetBytes(body),
            f.Clock.GetUtcNow()
        );
        Assert.Equal(401, (await PostAsync(f, unsigned)).StatusCode);
        Assert.Empty(await f.TurnsAsync());
        using var scope = f.Scope();
        var rejected = (
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .AuditEntries.ToListAsync()
        ).Count(x => x.Action == "chat.event_rejected");
        Assert.Equal(4, rejected);
    }

    [Fact]
    public async Task Url_verification_is_answered_only_when_correctly_signed()
    {
        using var f = new HaffFixture(slack: true);
        var body = JsonSerializer.Serialize(
            new { type = "url_verification", challenge = "abc123" }
        );
        var ok = await PostAsync(f, Signed(f, body));
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("abc123", ok.Body);
        Assert.Equal(401, (await PostAsync(f, Signed(f, body, signature: "v0=00"))).StatusCode);
    }

    [Fact]
    public async Task Events_for_unknown_rooms_ungranted_users_bots_and_edits_start_nothing()
    {
        using var f = new HaffFixture(slack: true);
        await BindingAsync(f);
        string Other(string json, string from, string to) => json.Replace(from, to);
        var body = Event(f);
        await PostAsync(f, Signed(f, Other(body, "C0ROOM", "C0ELSE")));
        await PostAsync(f, Signed(f, Other(body, "\"U0USER\"", "\"U0STRANGER\"")));
        await PostAsync(f, Signed(f, Other(body, "\"U0USER\"", "\"U0BOT\"")));
        await PostAsync(f, Signed(f, Event(f, "no trigger here")));
        Assert.Empty(await f.TurnsAsync());
    }

    [Fact]
    public async Task A_pushed_question_is_answered_in_the_same_thread_with_a_reconciliation_marker()
    {
        using var f = new HaffFixture(slack: true);
        f.SlackApi.Now = () => f.Clock.GetUtcNow().UtcDateTime;
        var binding = await BindingAsync(f);
        var body = Event(f);
        using (var doc = JsonDocument.Parse(body))
        {
            var ev = doc.RootElement.GetProperty("event");
            f.SlackApi.Messages.Add(
                new FakeSlackMessage(
                    "C0ROOM",
                    ev.GetProperty("ts").GetString()!,
                    ev.GetProperty("ts").GetString()!,
                    "U0USER",
                    "Hey Haff, giúp mình"
                )
            );
        }
        await PostAsync(f, Signed(f, body));
        await f.CycleAsync(binding);
        Assert.Equal(1, f.Responder.Calls);
        var reply = Assert.Single(await f.RepliesAsync());
        Assert.Equal(ChatDeliveryStatus.Delivered, reply.Status);
        Assert.False(string.IsNullOrEmpty(reply.RocketId));
        var posted = Assert.Single(f.SlackApi.PostBodies);
        using var sent = JsonDocument.Parse(posted);
        var root = sent.RootElement;
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal(turn.RootId, root.GetProperty("thread_ts").GetString());
        Assert.Equal("none", root.GetProperty("parse").GetString());
        Assert.False(root.GetProperty("unfurl_links").GetBoolean());
        Assert.False(root.GetProperty("reply_broadcast").GetBoolean());
        Assert.Contains("_ref haff", root.GetProperty("text").GetString());
        Assert.All(f.SlackApi.Authorization, a => Assert.StartsWith("Bearer ", a));
        // The token must not appear anywhere a user or log could see it.
        Assert.DoesNotContain("xoxb-test-only-token", posted);
        Assert.Empty(f.Rocket.Sent);
    }

    [Fact]
    public async Task A_lost_response_after_Slack_accepted_the_message_is_proven_delivered_by_its_marker()
    {
        using var f = new HaffFixture(slack: true);
        f.SlackApi.Now = () => f.Clock.GetUtcNow().UtcDateTime;
        var binding = await BindingAsync(f);
        var body = Event(f);
        await PostAsync(f, Signed(f, body));
        f.SlackApi.LoseResponseAfterPost = true;
        await f.CycleAsync(binding);
        Assert.Equal(ChatDeliveryStatus.Unknown, Assert.Single(await f.RepliesAsync()).Status);
        f.SlackApi.LoseResponseAfterPost = false;
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.CycleAsync(binding);
        var reply = Assert.Single(await f.RepliesAsync());
        Assert.Equal(ChatDeliveryStatus.Delivered, reply.Status);
        Assert.Equal(f.SlackApi.Messages.Single(x => x.IsBot).Ts, reply.RocketId);
        Assert.Equal(1, f.SlackApi.PostCalls);
    }

    [Fact]
    public async Task Rate_limit_and_authorisation_errors_follow_the_channel_rules()
    {
        using var f = new HaffFixture(slack: true);
        f.SlackApi.Now = () => f.Clock.GetUtcNow().UtcDateTime;
        var binding = await BindingAsync(f);
        await PostAsync(f, Signed(f, Event(f)));
        f.SlackApi.RejectPost = 429;
        f.SlackApi.RetryAfter = TimeSpan.FromSeconds(30);
        await f.CycleAsync(binding);
        var limited = Assert.Single(await f.RepliesAsync());
        Assert.Equal(ChatDeliveryStatus.Pending, limited.Status);
        Assert.Equal("slack.rate_limited", limited.ErrorCode);
        f.SlackApi.RejectPost = null;
        f.SlackApi.RejectPostError = "invalid_auth";
        f.Clock.Advance(TimeSpan.FromMinutes(2));
        await f.CycleAsync(binding);
        using var scope = f.Scope();
        var row = await scope
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatBinding>()
            .AsNoTracking()
            .SingleAsync();
        Assert.True(row.ReceivePaused && row.SendPaused);
        Assert.Equal("slack.auth_failed", row.LastError);
    }

    [Fact]
    public async Task Health_is_split_by_channel_and_pausing_one_channel_leaves_the_other()
    {
        using var f = new HaffFixture(slack: true);
        var slack = await BindingAsync(f);
        var rocket = await f.BindingAsync();
        using (var scope = f.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
            var health = await service.HealthAsync(default);
            Assert.Contains(
                health.Channels!,
                x => x.Channel == "slack" && x.Registered && x.Bindings == 1
            );
            Assert.Contains(
                health.Channels!,
                x => x.Channel == "rocket" && x.Registered && x.Bindings == 1
            );
            Assert.Equal(1, await service.ControlChannelAsync("slack", true, true, default));
        }
        using var check = f.Scope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True((await db.Set<ChatBinding>().SingleAsync(x => x.Id == slack)).SendPaused);
        Assert.False((await db.Set<ChatBinding>().SingleAsync(x => x.Id == rocket)).SendPaused);
    }

    [Fact]
    public async Task One_person_can_use_Rocket_and_Slack_and_revoking_one_leaves_the_other()
    {
        using var f = new HaffFixture(slack: true);
        var slack = await BindingAsync(f);
        await f.BindingAsync();
        using var scope = f.Scope();
        var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
        var grants = await service.SubjectGrantsAsync(HaffFixtureSubjects.Alice, default);
        Assert.Contains(grants, x => x.Channel == "slack" && x.ActorId == "U0USER");
        Assert.Contains(grants, x => x.Channel == "rocket" && x.ActorId == "owner");
        await service.RevokeAsync(slack, "U0USER", default);
        var after = await service.SubjectGrantsAsync(HaffFixtureSubjects.Alice, default);
        Assert.DoesNotContain(after, x => x.Channel == "slack");
        Assert.Contains(after, x => x.Channel == "rocket");
    }
}

/// <summary>The fixture's well-known subjects, exposed for the channel tests.</summary>
internal static class HaffFixtureSubjects
{
    public const string Alice = Hrm.Tests.Tenancy.TenancyApiFactory.Alice;
}
