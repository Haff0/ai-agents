using System.Net;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

public sealed class TenantQueueApiFactory : TenancyApiFactory
{
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
        new Dictionary<string, string?> { ["Tenancy:Limits:MaxQueuedPerTenant"] = "3" };
}

/// <summary>Plan 015 phase 5 qua API: vượt hạn mức → 429 QuotaExceeded, không ảnh hưởng project/tenant khác.</summary>
public sealed class QuotaApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyClient _c;

    public QuotaApiTests(TenancyApiFactory factory) => _c = new TenancyClient(factory);

    private static object Body(string title = "t") => new { title, description = "d" };

    [Fact]
    public async Task DailyLimit_Returns429WithRetryAfterAndCode_AndOtherProjectsUnaffected()
    {
        var limited = await _c.CreateProjectAsync(
            Alice,
            "quota-daily",
            new { quota = new { maxRequestsPerDay = 2 } }
        );
        var free = await _c.CreateProjectAsync(Alice, "quota-daily-free");

        Assert.Equal(
            HttpStatusCode.Created,
            (await _c.PostAsync(Alice, $"/api/projects/{limited}/work-requests", Body("1"))).Status
        );
        Assert.Equal(
            HttpStatusCode.Created,
            (
                await _c.PostAsync(
                    Alice,
                    $"/api/projects/{limited}/work-requests",
                    Body("2"),
                    ("Idempotency-Key", "daily-k2")
                )
            ).Status
        );

        var blocked = await _c.PostAsync(
            Alice,
            $"/api/projects/{limited}/work-requests",
            Body("3")
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("QuotaExceeded", blocked.Body.GetProperty("code").GetString());
        Assert.True(blocked.Response.Headers.TryGetValues("Retry-After", out var retry));
        Assert.True(int.Parse(retry!.Single()) > 0);

        // Gửi lại bằng Idempotency-Key đã có thì trả về request cũ, không tính thêm.
        var again = await _c.PostAsync(
            Alice,
            $"/api/projects/{limited}/work-requests",
            Body("2"),
            ("Idempotency-Key", "daily-k2")
        );
        Assert.Equal(HttpStatusCode.Created, again.Status);

        // Project khác của cùng tenant, và tenant khác, không bị ảnh hưởng.
        Assert.Equal(
            HttpStatusCode.Created,
            (await _c.PostAsync(Alice, $"/api/projects/{free}/work-requests", Body())).Status
        );
        Assert.Equal(
            HttpStatusCode.Created,
            (await _c.PostAsync(Mallory, "/api/work-requests", Body())).Status
        );
    }

    [Fact]
    public async Task ProjectQueueLimit_BlocksCreateAndRetry()
    {
        var project = await _c.CreateProjectAsync(
            Alice,
            "quota-queue",
            new { quota = new { maxQueuedRequests = 1 } }
        );

        var first = await _c.PostAsync(
            Alice,
            $"/api/projects/{project}/work-requests",
            Body("first")
        );
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var firstId = first.Body.GetProperty("id").GetGuid();

        var second = await _c.PostAsync(
            Alice,
            $"/api/projects/{project}/work-requests",
            Body("second")
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, second.Status);

        // Huỷ request đầu → hết chỗ chờ → tạo được request mới; retry (Requeue) của request đã huỷ lại bị chặn khi hàng đợi đầy.
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await _c.PostAsync(Alice, $"/api/work-requests/{firstId}/cancel")).Status
        );
        var third = await _c.PostAsync(
            Alice,
            $"/api/projects/{project}/work-requests",
            Body("third")
        );
        Assert.Equal(HttpStatusCode.Created, third.Status);

        var retry = await _c.PostAsync(Alice, $"/api/work-requests/{firstId}/retry");
        Assert.Equal(HttpStatusCode.TooManyRequests, retry.Status);
        var retryNew = await _c.PostAsync(
            Alice,
            $"/api/work-requests/{firstId}/retry?mode=NewRequest"
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, retryNew.Status);
    }
}

public sealed class TenantQueueApiTests : IClassFixture<TenantQueueApiFactory>
{
    private readonly TenancyClient _c;

    public TenantQueueApiTests(TenantQueueApiFactory factory) => _c = new TenancyClient(factory);

    [Fact]
    public async Task OneTenantFillingItsQueue_DoesNotBlockAnotherTenant()
    {
        // Mallory (tenant B) gửi dồn tới trần 3 request chờ của tenant.
        for (var i = 0; i < 3; i++)
            Assert.Equal(
                HttpStatusCode.Created,
                (
                    await _c.PostAsync(
                        Mallory,
                        "/api/work-requests",
                        new { title = $"m{i}", description = "d" }
                    )
                ).Status
            );
        var blocked = await _c.PostAsync(
            Mallory,
            "/api/work-requests",
            new { title = "m-over", description = "d" }
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("QuotaExceeded", blocked.Body.GetProperty("code").GetString());

        // Tenant A vẫn gửi được.
        Assert.Equal(
            HttpStatusCode.Created,
            (
                await _c.PostAsync(
                    Alice,
                    "/api/work-requests",
                    new { title = "a1", description = "d" }
                )
            ).Status
        );
    }
}
