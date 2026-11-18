using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Api;

public sealed class AdminDlqApiTests : IClassFixture<AdminDlqApiTests.Factory>
{
    private const string WorkKey = "work-key";
    private const string AdminKey = "admin-key";

    public sealed class Factory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        )
        {
            builder.ConfigureServices(s =>
            {
                var dbName = Guid.NewGuid().ToString();
                foreach (
                    var d in s.Where(x =>
                            x.ServiceType == typeof(DbContextOptions<AppDbContext>)
                            || x.ServiceType == typeof(DbContextOptions)
                        )
                        .ToList()
                )
                    s.Remove(d);
                s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
            });
            builder.ConfigureAppConfiguration(
                (_, cfg) =>
                    cfg.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Auth:ApiKeys:0:Name"] = "worker-client",
                            ["Auth:ApiKeys:0:KeyHash"] = Hash(WorkKey),
                            ["Auth:ApiKeys:0:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:0:Scopes:1"] = "work:write",
                            ["Auth:ApiKeys:1:Name"] = "ops",
                            ["Auth:ApiKeys:1:KeyHash"] = Hash(AdminKey),
                            ["Auth:ApiKeys:1:Scopes:0"] = "admin",
                            ["Outbox:Enabled"] = "false",
                        }
                    )
            );
        }
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    private readonly Factory _factory;

    public AdminDlqApiTests(Factory factory) => _factory = factory;

    private HttpClient Client(string? key)
    {
        var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }
        );
        if (key is not null)
            client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }

    private async Task<Guid> SeedFailedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            .SetSystem(); // seed/kiểm tra xuyên tenant
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning();
        w.MarkFailed("boom");
        db.WorkRequests.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    }

    private InMemoryDeadLetterQueue Dlq() =>
        _factory.Services.GetRequiredService<InMemoryDeadLetterQueue>();

    private static string BodyOf(Guid id) =>
        JsonSerializer.Serialize(
            new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "c", id, "t")
        );

    [Fact]
    public async Task Khong_co_key_tra_401() =>
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Client(null).GetAsync("/api/admin/dlq")).StatusCode
        );

    [Fact]
    public async Task Key_chi_co_scope_work_bi_chan_403()
    {
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await Client(WorkKey).GetAsync("/api/admin/dlq")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await Client(WorkKey).PostAsync("/api/admin/dlq/x/replay", null)).StatusCode
        );
    }

    [Fact]
    public async Task Admin_xem_duoc_ly_do_trong_DLQ()
    {
        var id = await SeedFailedAsync();
        var messageId = Guid.NewGuid().ToString();
        Dlq()
            .Add(
                messageId,
                BodyOf(id),
                "Gave up after 4 attempt(s): TimeoutException",
                "Exhausted",
                attempts: 3
            );

        var response = await Client(AdminKey).GetAsync("/api/admin/dlq?max=200");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains(messageId, json);
        Assert.Contains("TimeoutException", json);
        await Client(AdminKey).DeleteAsync($"/api/admin/dlq/{messageId}");
    }

    [Fact]
    public async Task Admin_phat_lai_message_dua_request_Failed_ve_Queued()
    {
        var id = await SeedFailedAsync();
        var messageId = Guid.NewGuid().ToString();
        Dlq().Add(messageId, BodyOf(id), "Permanent failure", "Permanent");

        var response = await Client(AdminKey).PostAsync($"/api/admin/dlq/{messageId}/replay", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            .SetSystem(); // seed/kiểm tra xuyên tenant
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(
            WorkRequestStatus.Queued,
            (await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id)).Status
        );

        // Phát lại lần nữa: message đã không còn trong DLQ.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Client(AdminKey).PostAsync($"/api/admin/dlq/{messageId}/replay", null)
            ).StatusCode
        );
    }

    [Fact]
    public async Task Phat_lai_request_khong_o_trang_thai_Failed_tra_409()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
                .SetSystem(); // seed/kiểm tra xuyên tenant
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var done = new WorkRequest(Guid.NewGuid(), "t", "d");
            done.MarkRunning();
            done.MarkCompleted("ok");
            db.WorkRequests.Add(done);
            await db.SaveChangesAsync();
            var messageId = Guid.NewGuid().ToString();
            Dlq().Add(messageId, BodyOf(done.Id), "r");

            var response = await Client(AdminKey)
                .PostAsync($"/api/admin/dlq/{messageId}/replay", null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var discard = await Client(AdminKey).DeleteAsync($"/api/admin/dlq/{messageId}");
            Assert.Equal(HttpStatusCode.NoContent, discard.StatusCode);
        }
    }
}
