using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class AdminAndPersistenceTests
{
    private const string Prefix = "/api/v1/integrations/rocket-chat";

    [Theory]
    [InlineData(null, 401)]
    [InlineData(HaffFixture.Bob, 403)]
    public async Task Administration_requires_auth_and_independent_admin_scope(
        string? actor,
        int status
    )
    {
        using var f = new HaffFixture();
        using var c = f.Client(actor);
        var response = await c.GetAsync(Prefix + "/health");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("errorCode", out _));
        Assert.True(body.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Cross_tenant_get_hides_binding_and_other_tenant_cannot_claim_configured_room()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using var c = f.Client(HaffFixture.Mallory);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await c.GetAsync(Prefix + "/bindings/" + id)).StatusCode
        );
        var created = await c.PostAsJsonAsync(
            Prefix + "/bindings",
            new
            {
                connectionId = "personal",
                roomId = "room2",
                roomKind = "c",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
    }

    [Fact]
    public async Task Admin_response_and_generated_spec_expose_metadata_without_secrets_or_content()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff confidential-content-should-not-be-an-admin-field");
        await f.CycleAsync(id);
        using var c = f.Client();
        var response = await c.GetAsync(Prefix + "/bindings/" + id + "/turns?limit=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("protectedText", text);
        Assert.DoesNotContain("confidential-content", text);
        Assert.DoesNotContain("ContentKey", text);
        using var doc = JsonDocument.Parse(text);
        Assert.Single(doc.RootElement.GetProperty("items").EnumerateArray());
        var schema = File.ReadAllText(Path.Combine(Root(), "documentation/api/openapi/v1.json"));
        Assert.Contains("/api/v1/integrations/rocket-chat/bindings", schema);
        Assert.Contains("RocketChat_Health", schema);
    }

    [Fact]
    public async Task Cursor_is_bound_to_identity_and_binding_path()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message(id: "m1", root: "one");
        f.Message(id: "m2", root: "two");
        await f.CycleAsync(id);
        using var alice = f.Client();
        var first = await alice.GetFromJsonAsync<JsonElement>(
            Prefix + "/bindings/" + id + "/turns?limit=1"
        );
        var token = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(token);
        var other = await alice.GetAsync(
            Prefix
                + "/bindings/"
                + Guid.NewGuid()
                + "/turns?limit=1&cursor="
                + Uri.EscapeDataString(token)
        );
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        using var mallory = f.Client(HaffFixture.Mallory);
        var crossed = await mallory.GetAsync(
            Prefix + "/bindings/" + id + "/turns?limit=1&cursor=" + Uri.EscapeDataString(token)
        );
        Assert.Equal(HttpStatusCode.BadRequest, crossed.StatusCode);
    }

    [Fact]
    public async Task Unknown_delivery_cannot_be_replayed_and_resolution_is_audited()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Rocket.TimeoutBeforeSend = true;
        await f.CycleAsync(id);
        var turn = Assert.Single(await f.TurnsAsync());
        var reply = Assert.Single(await f.RepliesAsync());
        using var c = f.Client();
        var path = Prefix + "/bindings/" + id + "/turns/" + turn.Id + "/resolve";
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await c.PostAsJsonAsync(path, new { action = "retry", replyId = reply.Id })).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await c.PostAsJsonAsync(path, new { action = "delivered", replyId = reply.Id })
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await c.PostAsJsonAsync(
                    path,
                    new
                    {
                        action = "delivered",
                        replyId = reply.Id,
                        evidence = "operator-ticket-1",
                    }
                )
            ).StatusCode
        );
        using var s = f.Scope();
        Assert.Contains(
            await s.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries.ToListAsync(),
            x => x.Action == "chat.resolve"
        );
        Assert.Equal(1, f.Rocket.SendCalls);
    }

    [Fact]
    public async Task Disconnect_revokes_grants_and_reconnect_is_paused_with_new_watermark()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        await f.CycleAsync(id);
        using (var s = f.Scope())
            await s
                .ServiceProvider.GetRequiredService<ChatAdminService>()
                .DisconnectAsync(id, default);
        Assert.Null(Assert.Single(await f.TurnsAsync()).ProtectedText);
        f.Clock.Advance(TimeSpan.FromSeconds(40));
        using var scope = f.Scope();
        var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
        var row = await service.ReconnectAsync(id, default);
        Assert.False(row.Disconnected);
        Assert.True(row.ReceivePaused);
        Assert.True(row.SendPaused);
        Assert.Empty(await service.GrantsAsync(id, default));
        Assert.Equal(f.Clock.GetUtcNow().UtcDateTime, row.CheckpointUtc);
    }

    [Theory]
    [InlineData("ChatBindings")]
    [InlineData("ChatGrants")]
    [InlineData("ChatConversations")]
    [InlineData("ChatTurns")]
    [InlineData("ChatReplies")]
    [InlineData("ChatTenantLeases")]
    public void PostgreSQL_queries_are_tenant_filtered_and_deployment_forces_RLS(string table)
    {
        var context = new AmbientTenantContext();
        context.SetTenant(HaffFixture.TenantA, "alice");
        using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql("Host=localhost;Database=offline;Username=offline")
                .Options,
            context
        );
        var sql = table switch
        {
            "ChatBindings" => db.Set<ChatBinding>().ToQueryString(),
            "ChatGrants" => db.Set<ChatGrant>().ToQueryString(),
            "ChatConversations" => db.Set<ChatConversation>().ToQueryString(),
            "ChatTurns" => db.Set<ChatTurn>().ToQueryString(),
            "ChatReplies" => db.Set<ChatReply>().ToQueryString(),
            _ => db.Set<ChatTenantLease>().ToQueryString(),
        };
        Assert.Contains("WHERE", sql);
        Assert.Contains("CurrentTenantId", sql);
        Assert.Contains("TenantId", sql);
        Assert.Contains((table, "TenantId"), RowLevelSecuritySql.Tables);
        var script = File.ReadAllText(Path.Combine(Root(), "deploy/rocket-chat-rls.sql"));
        Assert.Contains("ALTER TABLE \"" + table + "\" FORCE ROW LEVEL SECURITY;", script);
        var model = db.Model.GetEntityTypes().Single(x => x.GetTableName() == table);
        Assert.NotNull(model.GetQueryFilter());
        if (table is "ChatGrants" or "ChatTurns" or "ChatReplies" or "ChatConversations")
            Assert.Contains(
                model.GetForeignKeys(),
                fk => fk.Properties.Any(p => p.Name == "TenantId")
            );
    }

    private static string Root()
    {
        var p = new DirectoryInfo(AppContext.BaseDirectory);
        while (p is not null)
        {
            if (File.Exists(Path.Combine(p.FullName, "AI-Tool-Management.sln")))
                return p.FullName;
            p = p.Parent;
        }
        throw new DirectoryNotFoundException();
    }
}
