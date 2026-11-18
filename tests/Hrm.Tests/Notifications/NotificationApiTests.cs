using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Events;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Notifications;

/// <summary>Host API đầy đủ (DB in-memory) có cấu hình thông báo và resolver DNS giả.</summary>
public class NotificationApiFactory : TenancyApiFactory
{
    public static readonly string SecretKey = Convert.ToBase64String(
        Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()
    );
    public static readonly Guid TenantC = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    // Chủ thể có scope thông báo (tenant A): nora (đủ quyền), vic, mack, limiter; nick không có scope thông báo.
    public const string Nora = "nora";
    public const string Nick = "nick";
    public const string Vic = "vic";
    public const string Mack = "mack";
    public const string Limiter = "limiter";
    public const string Nelly = "nelly"; // tenant B
    public const string Cora = "cora"; // tenant C (chỉ tenant này dùng cho kiểm thử luồng end-to-end)

    public FakeHostResolver Resolver { get; } =
        new FakeHostResolver()
            .Set("hooks.example.com", "93.184.216.34")
            .Set("hooks.slack.com", "34.200.1.1")
            .Set("evil.example.com", "10.0.0.7")
            .Set("meta.example.com", "169.254.169.254");

    protected virtual int MaxSubscriptionsPerApiKey => 100;

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig()
    {
        var map = new Dictionary<string, string?>
        {
            ["Notifications:SecretKey"] = SecretKey,
            ["Notifications:MaxSubscriptionsPerApiKey"] = MaxSubscriptionsPerApiKey.ToString(),
            ["Notifications:PublicBaseUrl"] = "https://hrm.example.test",
        };

        var i = 6; // 0..5 do TenancyApiFactory dùng
        void Key(string name, Guid tenant, params string[] scopes)
        {
            map[$"Auth:ApiKeys:{i}:Name"] = name;
            map[$"Auth:ApiKeys:{i}:KeyHash"] = Convert
                .ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(KeyOf(name))
                    )
                )
                .ToLowerInvariant();
            map[$"Auth:ApiKeys:{i}:TenantId"] = tenant.ToString();
            for (var j = 0; j < scopes.Length; j++)
                map[$"Auth:ApiKeys:{i}:Scopes:{j}"] = scopes[j];
            i++;
        }

        var notif = new[] { "notification:read", "notification:write" };
        var work = new[] { "work:read", "work:write", "project:read", "project:write" };
        Key(Nora, TenantA, work.Concat(notif).ToArray());
        Key(Nick, TenantA, work);
        Key(Vic, TenantA, new[] { "work:read", "project:read" }.Concat(notif).ToArray());
        Key(Mack, TenantA, new[] { "work:read", "project:read" }.Concat(notif).ToArray());
        Key(Limiter, TenantA, work.Concat(notif).ToArray());
        Key(Nelly, TenantB, new[] { "work:read", "work:write" }.Concat(notif).ToArray());
        Key(Cora, TenantC, work.Concat(notif).ToArray());
        return map;
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(s =>
        {
            foreach (var d in s.Where(x => x.ServiceType == typeof(IHostResolver)).ToList())
                s.Remove(d);
            s.AddSingleton<IHostResolver>(Resolver);
        });
    }
}

public sealed class NotificationApiTests : IClassFixture<NotificationApiFactory>
{
    private const string Route = "/api/notification-subscriptions";

    private readonly NotificationApiFactory _factory;
    private readonly TenancyClient _c;

    public NotificationApiTests(NotificationApiFactory factory)
    {
        _factory = factory;
        _c = new TenancyClient(factory);
    }

    private static object Webhook(
        string url = "https://hooks.example.com/in",
        string[]? events = null,
        Guid? project = null,
        string? name = null
    ) =>
        new
        {
            kind = "Webhook",
            url,
            eventTypes = events,
            projectId = project,
            name,
        };

    private async Task<Guid> OwnedProjectAsync(string subject, string name)
    {
        var (status, body, _) = await _c.PostAsync(subject, "/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("id").GetGuid();
    }

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    [Fact]
    public async Task Tao_webhook_tra_secret_dung_mot_lan_va_khong_lo_url_hay_secret_o_noi_khac()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "hooks-1");
        var url = "https://hooks.example.com/in/TOKEN-abc123";

        var (status, body, res) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(url, project: project, name: "ci")
        );
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString());

        var id = body.GetProperty("id").GetGuid();
        var secret = body.GetProperty("secret").GetString()!;
        Assert.StartsWith("whsec_", secret);
        Assert.True(secret.Length >= 40);
        Assert.Equal("hooks.example.com", body.GetProperty("urlHost").GetString());
        Assert.Equal("Webhook", body.GetProperty("kind").GetString());
        Assert.Equal(
            new[] { "WorkRequestCancelled", "WorkRequestCompleted", "WorkRequestFailed" },
            body.GetProperty("eventTypes")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .OrderBy(x => x, StringComparer.Ordinal)
        );
        Assert.False(body.TryGetProperty("url", out _)); // URL đầy đủ không bao giờ được trả lại

        // Đọc lại: không có secret, không có URL đầy đủ.
        var (getStatus, got, getRes) = await _c.GetAsync(
            NotificationApiFactory.Nora,
            $"{Route}/{id}"
        );
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.False(got.TryGetProperty("secret", out _));
        Assert.False(got.TryGetProperty("url", out _));
        var raw = await getRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TOKEN-abc123", raw);
        Assert.DoesNotContain(secret, raw);

        var (listStatus, list, listRes) = await _c.GetAsync(NotificationApiFactory.Nora, Route);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.DoesNotContain(secret, await listRes.Content.ReadAsStringAsync());

        // Trong DB: URL và secret chỉ ở dạng mã hoá, và giải mã ra đúng giá trị đã đăng ký.
        var row = await WithDbAsync(db =>
            db.NotificationSubscriptions.AsNoTracking().SingleAsync(x => x.Id == id)
        );
        Assert.DoesNotContain("TOKEN-abc123", row.UrlProtected);
        Assert.DoesNotContain(secret, row.SecretProtected!);
        var protector = _factory.Services.GetRequiredService<INotificationSecretProtector>();
        Assert.Equal(url, protector.Unprotect(row.UrlProtected, NotificationSecretPurposes.Url));
        Assert.Equal(
            secret,
            protector.Unprotect(row.SecretProtected!, NotificationSecretPurposes.Secret)
        );
    }

    [Fact]
    public async Task Slack_khong_co_secret_va_url_incoming_webhook_duoc_ma_hoa()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "hooks-slack");
        var (status, body, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            new
            {
                kind = "Slack",
                url = "https://hooks.slack.com/services/T000/B000/SECRETTOKEN",
                eventTypes = new[] { "WorkRequestFailed" },
                projectId = project,
            }
        );

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("secret").ValueKind);
        Assert.Equal("hooks.slack.com", body.GetProperty("urlHost").GetString());

        var id = body.GetProperty("id").GetGuid();
        var row = await WithDbAsync(db =>
            db.NotificationSubscriptions.AsNoTracking().SingleAsync(x => x.Id == id)
        );
        Assert.Null(row.SecretProtected);
        Assert.DoesNotContain("SECRETTOKEN", row.UrlProtected);
    }

    [Theory]
    [InlineData("http://hooks.example.com/in", "https")]
    [InlineData("https://127.0.0.1/in", "private")]
    [InlineData("https://169.254.169.254/latest/meta-data/", "private")]
    [InlineData("https://[::1]/in", "private")]
    [InlineData("https://localhost/in", "internal")]
    [InlineData("https://user:pw@hooks.example.com/in", "credentials")]
    [InlineData("https://evil.example.com/in", "resolves")] // DNS trả 10.0.0.7
    [InlineData("https://meta.example.com/in", "resolves")] // DNS trả 169.254.169.254
    public async Task Url_http_hoac_noi_bo_hoac_phan_giai_ve_noi_bo_bi_tu_choi_400(
        string url,
        string reason
    )
    {
        var project = await OwnedProjectAsync(
            NotificationApiFactory.Nora,
            "reject-" + Guid.NewGuid().ToString("N")[..6]
        );
        var before = await WithDbAsync(db => db.NotificationSubscriptions.CountAsync());

        var (status, body, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(url, project: project)
        );

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(
            reason,
            body.GetProperty("detail").GetString(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal(before, await WithDbAsync(db => db.NotificationSubscriptions.CountAsync()));
    }

    [Fact]
    public async Task Loai_su_kien_la_bi_tu_choi_va_trung_lap_duoc_gop()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "events-1");

        var (bad, badBody, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(events: new[] { "WorkRequestCompleted", "Nope" }, project: project)
        );
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Contains("Nope", badBody.GetProperty("detail").GetString());

        var (numeric, _, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(events: new[] { "0" }, project: project)
        );
        Assert.Equal(HttpStatusCode.BadRequest, numeric);

        var (ok, body, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(
                events: new[] { "workrequestfailed", "WorkRequestFailed", "ApprovalRequired" },
                project: project
            )
        );
        Assert.Equal(HttpStatusCode.Created, ok);
        Assert.Equal(
            new[] { "ApprovalRequired", "WorkRequestFailed" },
            body.GetProperty("eventTypes")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .OrderBy(x => x, StringComparer.Ordinal)
        );
    }

    [Fact]
    public async Task Tenant_khac_khong_thay_khong_xoa_duoc_subscription_va_khong_thay_trong_danh_sach()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "iso-1");
        var (_, created, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(project: project)
        );
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(NotificationApiFactory.Nelly, $"{Route}/{id}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.DeleteAsync(NotificationApiFactory.Nelly, $"{Route}/{id}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(NotificationApiFactory.Nelly, $"{Route}/{id}/deliveries")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await _c.PostAsync(
                    NotificationApiFactory.Nelly,
                    $"{Route}/{id}/deliveries/{Guid.NewGuid()}/redeliver"
                )
            ).Status
        );

        var (listStatus, list, _) = await _c.GetAsync(NotificationApiFactory.Nelly, Route);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.DoesNotContain(list.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);

        // Tenant B không dùng được projectId của tenant A để đăng ký.
        var (cross, _, _) = await _c.PostAsync(
            NotificationApiFactory.Nelly,
            Route,
            Webhook(project: project)
        );
        Assert.Equal(HttpStatusCode.NotFound, cross);

        // Dữ liệu của A nguyên vẹn.
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(NotificationApiFactory.Nora, $"{Route}/{id}")).Status
        );
    }

    [Fact]
    public async Task Key_khong_co_scope_thong_bao_bi_403_tren_moi_endpoint()
    {
        var id = Guid.NewGuid();
        foreach (
            var (method, path) in new[]
            {
                (HttpMethod.Get, Route),
                (HttpMethod.Post, Route),
                (HttpMethod.Get, $"{Route}/{id}"),
                (HttpMethod.Delete, $"{Route}/{id}"),
                (HttpMethod.Get, $"{Route}/{id}/deliveries"),
                (HttpMethod.Post, $"{Route}/{id}/deliveries/{id}/redeliver"),
            }
        )
        {
            var (status, _, _) = await _c.SendAsync(
                NotificationApiFactory.Nick,
                method,
                path,
                method == HttpMethod.Post ? Webhook() : null
            );
            Assert.True(status == HttpStatusCode.Forbidden, $"{method} {path} => {(int)status}");
        }
    }

    [Fact]
    public async Task Vai_tro_trong_project_quyet_dinh_ai_doc_va_ai_tao_xoa()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "roles-1");
        await _c.AddMemberAsync(
            NotificationApiFactory.Nora,
            project,
            NotificationApiFactory.Vic,
            "Viewer"
        );
        await _c.AddMemberAsync(
            NotificationApiFactory.Nora,
            project,
            NotificationApiFactory.Mack,
            "Maintainer"
        );

        // Maintainer tạo được; viewer thì không (nhưng đọc được).
        var (created, body, _) = await _c.PostAsync(
            NotificationApiFactory.Mack,
            Route,
            Webhook(project: project)
        );
        Assert.Equal(HttpStatusCode.Created, created);
        var id = body.GetProperty("id").GetGuid();

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(NotificationApiFactory.Vic, Route, Webhook(project: project))
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(NotificationApiFactory.Vic, $"{Route}/{id}")).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.DeleteAsync(NotificationApiFactory.Vic, $"{Route}/{id}")).Status
        );

        // Người cùng tenant nhưng không có vai trò gì trong project: như không tồn tại (không lộ sự tồn tại).
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(NotificationApiFactory.Limiter, $"{Route}/{id}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.DeleteAsync(NotificationApiFactory.Limiter, $"{Route}/{id}")).Status
        );
        var (_, strangerList, _) = await _c.GetAsync(NotificationApiFactory.Limiter, Route);
        Assert.DoesNotContain(
            strangerList.EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == id
        );

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _c.DeleteAsync(NotificationApiFactory.Mack, $"{Route}/{id}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(NotificationApiFactory.Vic, $"{Route}/{id}")).Status
        );
    }

    [Fact]
    public async Task Subscription_ca_tenant_can_quyen_maintainer_tren_moi_project()
    {
        // Tenant B: Mallory (key sẵn có của TenancyApiFactory) tạo một project mà Nelly không có vai trò gì.
        var (st, p, _) = await _c.PostAsync(
            TenancyApiFactory.Mallory,
            "/api/projects",
            new { name = "b-private" }
        );
        Assert.Equal(HttpStatusCode.Created, st);
        Assert.NotEqual(Guid.Empty, p.GetProperty("id").GetGuid());

        var (denied, body, _) = await _c.PostAsync(
            NotificationApiFactory.Nelly,
            Route,
            Webhook(project: null)
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied);
        Assert.Contains("every project", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Nhat_ky_gui_loc_theo_trang_thai_va_gui_lai_dead_letter()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "deliveries-1");
        var (_, created, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(project: project)
        );
        var id = created.GetProperty("id").GetGuid();

        Guid dead = Guid.NewGuid(),
            delivered = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            var d1 = NotificationDelivery.Create(
                dead,
                TenancyApiFactory.TenantA,
                id,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "WorkRequestFailed",
                "{}",
                now.AddMinutes(-2)
            );
            d1.Claim(now, TimeSpan.FromSeconds(30));
            d1.MarkDeadLetter(now, "Receiver rejected the notification with 400.", 400);
            var d2 = NotificationDelivery.Create(
                delivered,
                TenancyApiFactory.TenantA,
                id,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "WorkRequestCompleted",
                "{}",
                now.AddMinutes(-1)
            );
            d2.Claim(now, TimeSpan.FromSeconds(30));
            d2.MarkDelivered(now, 200);
            db.NotificationDeliveries.AddRange(d1, d2);
            await db.SaveChangesAsync();
            return 0;
        });

        var (s1, all, _) = await _c.GetAsync(
            NotificationApiFactory.Nora,
            $"{Route}/{id}/deliveries"
        );
        Assert.Equal(HttpStatusCode.OK, s1);
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.Equal(delivered, all.GetProperty("items")[0].GetProperty("id").GetGuid()); // mới nhất trước

        var (_, onlyDead, _) = await _c.GetAsync(
            NotificationApiFactory.Nora,
            $"{Route}/{id}/deliveries?status=DeadLetter"
        );
        var item = Assert.Single(onlyDead.GetProperty("items").EnumerateArray());
        Assert.Equal("DeadLetter", item.GetProperty("status").GetString());
        Assert.Equal(400, item.GetProperty("lastStatusCode").GetInt32());

        // Chỉ DeadLetter mới gửi lại được; sau khi gửi lại hàng về Pending và đếm lại số lần thử.
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _c.PostAsync(
                    NotificationApiFactory.Nora,
                    $"{Route}/{id}/deliveries/{delivered}/redeliver"
                )
            ).Status
        );
        var (redo, redone, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            $"{Route}/{id}/deliveries/{dead}/redeliver"
        );
        Assert.Equal(HttpStatusCode.OK, redo);
        Assert.Equal("Pending", redone.GetProperty("status").GetString());
        Assert.Equal(0, redone.GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task Xoa_subscription_xoa_ca_nhat_ky_gui_cua_no()
    {
        var project = await OwnedProjectAsync(NotificationApiFactory.Nora, "delete-1");
        var (_, created, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            Route,
            Webhook(project: project)
        );
        var id = created.GetProperty("id").GetGuid();
        await WithDbAsync(async db =>
        {
            db.NotificationDeliveries.Add(
                NotificationDelivery.Create(
                    Guid.NewGuid(),
                    TenancyApiFactory.TenantA,
                    id,
                    Guid.NewGuid(),
                    null,
                    "WorkRequestFailed",
                    "{}",
                    DateTime.UtcNow
                )
            );
            await db.SaveChangesAsync();
            return 0;
        });

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _c.DeleteAsync(NotificationApiFactory.Nora, $"{Route}/{id}")).Status
        );

        Assert.Equal(
            0,
            await WithDbAsync(db =>
                db.NotificationDeliveries.CountAsync(x => x.SubscriptionId == id)
            )
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(NotificationApiFactory.Nora, $"{Route}/{id}")).Status
        );
    }

    [Fact]
    public async Task Huy_request_dang_cho_qua_API_ghi_dung_mot_thong_bao_chi_gom_id_trang_thai_lien_ket()
    {
        // Tenant C chỉ dùng ở đây: subscription ca tenant (không projectId).
        var (st, sub, _) = await _c.PostAsync(
            NotificationApiFactory.Cora,
            Route,
            Webhook("https://hooks.example.com/e2e", events: new[] { "WorkRequestCancelled" })
        );
        Assert.Equal(HttpStatusCode.Created, st);
        var subscriptionId = sub.GetProperty("id").GetGuid();

        var (createStatus, wr, _) = await _c.PostAsync(
            NotificationApiFactory.Cora,
            "/api/work-requests",
            new
            {
                title = "Add health endpoint",
                description = "SENSITIVE-DESCRIPTION diff --git a/secret",
            }
        );
        Assert.Equal(HttpStatusCode.Created, createStatus);
        var requestId = wr.GetProperty("id").GetGuid();

        var (cancelStatus, _, _) = await _c.PostAsync(
            NotificationApiFactory.Cora,
            $"/api/work-requests/{requestId}/cancel"
        );
        Assert.Equal(HttpStatusCode.Accepted, cancelStatus);

        var rows = await WithDbAsync(db =>
            db.NotificationDeliveries.AsNoTracking()
                .Where(x => x.SubscriptionId == subscriptionId)
                .ToListAsync()
        );
        var row = Assert.Single(rows);
        Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
        Assert.Equal("WorkRequestCancelled", row.EventType);
        Assert.Equal(requestId, row.WorkRequestId);
        Assert.DoesNotContain("SENSITIVE-DESCRIPTION", row.Payload);
        Assert.DoesNotContain("diff --git", row.Payload);

        var evt = NotificationEvent.FromJson(row.Payload)!;
        Assert.Equal(row.EventId, evt.EventId);
        Assert.Equal(NotificationEvent.CurrentSchemaVersion, evt.SchemaVersion);
        Assert.Equal(TenantCUnderTest, evt.TenantId);
        Assert.Equal("Cancelled", evt.WorkRequest.Status);
        Assert.Equal("Add health endpoint", evt.WorkRequest.Title);
        Assert.Equal(
            $"https://hrm.example.test/api/work-requests/{requestId:D}",
            evt.WorkRequest.Link
        );
    }

    private static Guid TenantCUnderTest => NotificationApiFactory.TenantC;
}

/// <summary>Cùng host nhưng mỗi API key chỉ được tạo tối đa 3 subscription.</summary>
public sealed class LimitedNotificationApiFactory : NotificationApiFactory
{
    protected override int MaxSubscriptionsPerApiKey => 3;
}

public sealed class NotificationLimitTests : IClassFixture<LimitedNotificationApiFactory>
{
    private readonly TenancyClient _c;

    public NotificationLimitTests(LimitedNotificationApiFactory factory) =>
        _c = new TenancyClient(factory);

    private async Task<Guid> ProjectAsync(string subject, string name)
    {
        var (status, body, _) = await _c.PostAsync(subject, "/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Gioi_han_so_subscription_moi_api_key()
    {
        const string route = "/api/notification-subscriptions";
        var project = await ProjectAsync(NotificationApiFactory.Limiter, "limit-1");
        for (var n = 0; n < 3; n++)
        {
            var (s, _, _) = await _c.PostAsync(
                NotificationApiFactory.Limiter,
                route,
                new { url = $"https://hooks.example.com/{n}", projectId = project }
            );
            Assert.Equal(HttpStatusCode.Created, s);
        }

        var (status, body, _) = await _c.PostAsync(
            NotificationApiFactory.Limiter,
            route,
            new { url = "https://hooks.example.com/4", projectId = project }
        );
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("SubscriptionLimitExceeded", body.GetProperty("code").GetString());

        // Giới hạn tính theo từng key: key khác cùng tenant vẫn tạo được.
        var other = await ProjectAsync(NotificationApiFactory.Nora, "limit-2");
        var (ok, _, _) = await _c.PostAsync(
            NotificationApiFactory.Nora,
            route,
            new { url = "https://hooks.example.com/ok", projectId = other }
        );
        Assert.Equal(HttpStatusCode.Created, ok);

        // Xoá bớt thì tạo lại được.
        var (_, list, _) = await _c.GetAsync(NotificationApiFactory.Limiter, route);
        var first = list.EnumerateArray().First().GetProperty("id").GetGuid();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _c.DeleteAsync(NotificationApiFactory.Limiter, $"{route}/{first}")).Status
        );
        var (again, _, _) = await _c.PostAsync(
            NotificationApiFactory.Limiter,
            route,
            new { url = "https://hooks.example.com/again", projectId = project }
        );
        Assert.Equal(HttpStatusCode.Created, again);
    }
}
