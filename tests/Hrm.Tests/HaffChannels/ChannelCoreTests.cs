using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.HaffSupporterV1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.HaffChannels;

/// <summary>Phase 1-4 guarantees: the channel layer changes nothing for Rocket and fails closed for unknown channels.</summary>
public sealed class ChannelCoreTests
{
    [Fact]
    public void Only_enabled_channels_are_registered_and_rocket_declares_client_assigned_ids()
    {
        using var f = new HaffFixture();
        using var scope = f.Scope();
        var registry = scope.ServiceProvider.GetRequiredService<IChatChannelRegistry>();
        var rocket = Assert.IsAssignableFrom<IChatChannel>(registry.Find(ChatChannelKind.Rocket));
        Assert.Equal(ReplyCorrelation.ClientAssignedId, rocket.Capabilities.ReplyCorrelation);
        Assert.True(rocket.Capabilities.SupportsPull);
        Assert.False(rocket.Capabilities.SupportsPush);
        Assert.Equal("personal", Assert.Single(rocket.Connections).Id);
        Assert.Null(registry.Find(ChatChannelKind.Slack));
        Assert.Null(registry.Find(ChatChannelKind.Teams));
        Assert.Null(registry.Find("discord"));
    }

    [Fact]
    public async Task The_Rocket_adapter_converts_messages_without_losing_id_root_edit_or_system_flags()
    {
        using var f = new HaffFixture();
        using var scope = f.Scope();
        var rocket = scope
            .ServiceProvider.GetRequiredService<IChatChannelRegistry>()
            .Find(ChatChannelKind.Rocket)!;
        var info = rocket.Connections.Single();
        var message = f.Message("Hey Haff", id: "m9", root: "t9") with
        {
            Edited = true,
            System = true,
        };
        f.Rocket.Messages[0] = message;
        var batch = await rocket.ReadAsync(
            info,
            "room",
            "c",
            message.CreatedUtc.AddMinutes(-1),
            message.CreatedUtc.AddMinutes(1),
            default
        );
        var converted = Assert.Single(batch.Messages);
        Assert.Equal(ChatChannelKind.Rocket, converted.Channel);
        Assert.Equal("personal", converted.ConnectionId);
        Assert.Equal("m9", converted.MessageId);
        Assert.Equal("t9", converted.RootId);
        Assert.Equal("owner", converted.ActorId);
        Assert.True(converted.Edited);
        Assert.True(converted.System);
        Assert.Equal(message, converted.ToMessage());
        Assert.Equal("owner", await rocket.VerifyIdentityAsync(info, default));
    }

    [Fact]
    public async Task A_binding_for_a_channel_without_an_adapter_never_runs_and_says_why()
    {
        using var f = new HaffFixture();
        Guid id;
        using (var scope = f.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = f.Clock.GetUtcNow().UtcDateTime;
            var binding = new ChatBinding
            {
                TenantId = Hrm.Tests.Tenancy.TenancyApiFactory.TenantA,
                Channel = ChatChannelKind.Teams,
                ConnectionId = "teams-main",
                RoomId = "19:x@thread.tacv2",
                ReceivePaused = false,
                SendPaused = false,
                CreatedUtc = now,
                AcceptAfterUtc = now,
                CheckpointUtc = now,
                NextPollUtc = now,
            };
            db.Add(binding);
            await db.SaveChangesAsync();
            id = binding.Id;
        }
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(await f.CycleAsync(id, expectSuccess: false));
        using var check = f.Scope();
        var row = await check
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatBinding>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == id);
        Assert.Equal("chat.channel_unavailable", row.LastError);
        Assert.Equal(0, f.Rocket.Reads);
        Assert.Equal(0, f.Responder.Calls);
    }

    [Fact]
    public async Task Creating_a_binding_for_an_unavailable_channel_or_room_is_refused()
    {
        using var f = new HaffFixture();
        using var scope = f.Scope();
        var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
        var channel = await Assert.ThrowsAsync<ChatAdminException>(() =>
            service.CreateAsync("slack-main", "C0ROOM", "c", null, default, ChatChannelKind.Slack)
        );
        Assert.Equal(400, channel.Status);
        Assert.Equal("chat.channel_unavailable", channel.Message);
        var room = await Assert.ThrowsAsync<ChatAdminException>(() =>
            service.CreateAsync("personal", "not-configured", "c", null, default)
        );
        Assert.Equal("chat.room_not_configured", room.Message);
    }

    [Fact]
    public async Task Rocket_bindings_default_to_the_rocket_channel_and_show_it()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using var scope = f.Scope();
        var info = await scope
            .ServiceProvider.GetRequiredService<ChatAdminService>()
            .GetAsync(id, default);
        Assert.Equal(ChatChannelKind.Rocket, info.Channel);
        Assert.Equal(ChatChannelKind.Rocket, new ChatBinding().Channel);
    }

    [Fact]
    public void Binding_uniqueness_includes_the_channel_and_reply_ids_may_be_empty_until_delivery()
    {
        using var f = new HaffFixture();
        using var scope = f.Scope();
        var model = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model;
        var binding = model.FindEntityType(typeof(ChatBinding))!;
        var unique = binding
            .GetIndexes()
            .Single(i =>
                i.IsUnique
                && i.Properties.Select(p => p.Name)
                    .SequenceEqual([
                        nameof(ChatBinding.Channel),
                        nameof(ChatBinding.ConnectionId),
                        nameof(ChatBinding.RoomId),
                    ])
            );
        Assert.NotNull(unique);
        var reply = model
            .FindEntityType(typeof(ChatReply))!
            .GetIndexes()
            .Single(i =>
                i.IsUnique
                && i.Properties.Select(p => p.Name)
                    .SequenceEqual([nameof(ChatReply.BindingId), nameof(ChatReply.RocketId)])
            );
        Assert.NotNull(reply.GetFilter());
        Assert.Contains("RocketId", reply.GetFilter());
        Assert.Equal(
            "rocket",
            binding.FindProperty(nameof(ChatBinding.Channel))!.GetDefaultValue()
        );
    }

    [Fact]
    public async Task The_Rocket_alias_route_announces_its_retirement_and_the_neutral_route_does_not()
    {
        using var f = new HaffFixture();
        using var client = f.Client();
        var old = await client.GetAsync("/api/v1/integrations/rocket-chat/health");
        Assert.True(old.IsSuccessStatusCode);
        Assert.True(old.Headers.Contains("Deprecation"));
        var neutral = await client.GetAsync("/api/v1/integrations/chat/health");
        Assert.True(neutral.IsSuccessStatusCode);
        Assert.False(neutral.Headers.Contains("Deprecation"));
        var body = await neutral.Content.ReadAsStringAsync();
        Assert.Contains("\"channels\"", body);
        Assert.DoesNotContain("HAFF_TEST_ONLY_TOKEN", body);
    }

    [Fact]
    public async Task The_neutral_list_filters_by_channel_and_the_alias_stays_on_rocket()
    {
        using var f = new HaffFixture();
        await f.BindingAsync();
        using var client = f.Client();
        var rocket = await client.GetStringAsync(
            "/api/v1/integrations/chat/bindings?channel=rocket"
        );
        Assert.Contains("\"channel\":\"rocket\"", rocket);
        var slack = await client.GetStringAsync("/api/v1/integrations/chat/bindings?channel=slack");
        Assert.DoesNotContain("\"connectionId\":\"personal\"", slack);
        var alias = await client.GetStringAsync(
            "/api/v1/integrations/rocket-chat/bindings?channel=slack"
        );
        Assert.Contains("\"connectionId\":\"personal\"", alias);
    }

    [Fact]
    public async Task The_push_endpoint_is_anonymous_but_serves_nothing_for_disabled_channels()
    {
        using var f = new HaffFixture();
        using var client = f.Client(subject: null);
        var response = await client.PostAsync(
            "/api/integrations/chat-events/slack/slack-main",
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        );
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        var unknown = await client.PostAsync(
            "/api/integrations/chat-events/discord/x",
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        );
        Assert.Equal(System.Net.HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_push_endpoint_rejects_oversized_bodies_before_reading_them_all()
    {
        using var f = new HaffFixture(slack: true);
        using var client = f.Client(subject: null);
        var big = new StringContent(
            new string('x', 300 * 1024),
            System.Text.Encoding.UTF8,
            "application/json"
        );
        var response = await client.PostAsync(
            "/api/integrations/chat-events/slack/slack-main",
            big
        );
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Secrets_held_by_an_adapter_are_redacted_from_model_input()
    {
        using var f = new HaffFixture(slack: true);
        using var scope = f.Scope();
        var safety = scope.ServiceProvider.GetRequiredService<ChatSafety>();
        var cleaned = safety.Clean(
            "token xoxb-test-only-token-0001 and test-only-signing-secret leaked"
        );
        Assert.DoesNotContain("xoxb-test-only-token-0001", cleaned);
        Assert.DoesNotContain("test-only-signing-secret", cleaned);
        await Task.CompletedTask;
    }
}
