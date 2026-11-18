using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Hrm.Api.Health;
using Hrm.Infrastructure.CodeSearch;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Api;

/// <summary>
/// Plan 018, phase 4: <c>/health/live</c> chỉ phản ánh tiến trình, <c>/health/ready</c> phản ánh phụ thuộc (503 khi phụ thuộc bắt buộc
/// lỗi hoặc treo quá thời hạn), Qdrant tuỳ chọn, và không rò thông điệp lỗi gốc ra endpoint ẩn danh.
/// </summary>
public class ReadinessHealthTests
{
    private sealed class DelegateCheck : IHealthCheck
    {
        private readonly Func<CancellationToken, Task<HealthCheckResult>> _check;

        public DelegateCheck(Func<CancellationToken, Task<HealthCheckResult>> check) =>
            _check = check;

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken ct = default
        ) => _check(ct);
    }

    /// <summary>App thật (Program) nhưng ba phụ thuộc được thay bằng check giả điều khiển được.</summary>
    private sealed class FakeDependenciesFactory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        private readonly Dictionary<
            string,
            Func<CancellationToken, Task<HealthCheckResult>>
        > _checks;
        private readonly TimeSpan _timeout;

        public FakeDependenciesFactory(
            Func<CancellationToken, Task<HealthCheckResult>>? postgres = null,
            Func<CancellationToken, Task<HealthCheckResult>>? rabbit = null,
            Func<CancellationToken, Task<HealthCheckResult>>? qdrant = null,
            TimeSpan? timeout = null
        )
        {
            var ok = (CancellationToken _) => Task.FromResult(HealthCheckResult.Healthy());
            _checks = new()
            {
                ["postgres"] = postgres ?? ok,
                ["rabbitmq"] = rabbit ?? ok,
                ["qdrant"] = qdrant ?? ok,
            };
            _timeout = timeout ?? TimeSpan.FromSeconds(1);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                services.Configure<HealthCheckServiceOptions>(o =>
                {
                    o.Registrations.Clear();
                    foreach (var (name, check) in _checks)
                    {
                        var failure =
                            name == "qdrant" ? HealthStatus.Degraded : HealthStatus.Unhealthy;
                        o.Registrations.Add(
                            new HealthCheckRegistration(
                                name,
                                _ => new DelegateCheck(check),
                                failure,
                                new[] { "ready" },
                                _timeout
                            )
                        );
                    }
                });
            });
        }
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(
        HttpClient client,
        string path
    )
    {
        var res = await client.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
        return (res.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Dictionary<string, (string Status, string? Description)> Checks(
        JsonElement body
    ) =>
        body.GetProperty("checks")
            .EnumerateArray()
            .ToDictionary(
                c => c.GetProperty("name").GetString()!,
                c =>
                    (
                        c.GetProperty("status").GetString()!,
                        c.TryGetProperty("description", out var d) ? d.GetString() : null
                    )
            );

    [Fact]
    public async Task Ready_KhiMoiPhuThuocKhoeMinh_200VaLietKeTungPhuThuoc()
    {
        using var factory = new FakeDependenciesFactory();

        var (status, body) = await GetAsync(factory.CreateClient(), "/health/ready");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
        var checks = Checks(body);
        Assert.Equal(new[] { "postgres", "qdrant", "rabbitmq" }, checks.Keys.OrderBy(k => k));
        Assert.All(checks.Values, c => Assert.Equal("Healthy", c.Status));
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("rabbitmq")]
    public async Task PhuThuocBatBuocLoi_ReadyTra503_NhungLiveVan200(string failing)
    {
        var down = (CancellationToken _) =>
            Task.FromResult(HealthCheckResult.Unhealthy(failing + " unreachable"));
        using var factory = new FakeDependenciesFactory(
            postgres: failing == "postgres" ? down : null,
            rabbit: failing == "rabbitmq" ? down : null
        );
        var client = factory.CreateClient();

        var ready = await GetAsync(client, "/health/ready");
        var live = await GetAsync(client, "/health/live");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.Status);
        Assert.Equal("Unhealthy", ready.Body.GetProperty("status").GetString());
        Assert.Equal("Unhealthy", Checks(ready.Body)[failing].Status);
        Assert.Equal(HttpStatusCode.OK, live.Status);
        Assert.Empty(live.Body.GetProperty("checks").EnumerateArray()); // live không chạy check phụ thuộc nào
    }

    [Fact]
    public async Task QdrantLoiNhungKhongBatBuoc_ReadyVan200VoiTrangThaiDegraded()
    {
        using var factory = new FakeDependenciesFactory(qdrant: _ =>
            Task.FromResult(new HealthCheckResult(HealthStatus.Degraded, "qdrant unreachable"))
        );

        var (status, body) = await GetAsync(factory.CreateClient(), "/health/ready");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Degraded", body.GetProperty("status").GetString());
        Assert.Equal("Degraded", Checks(body)["qdrant"].Status);
    }

    [Fact]
    public async Task PhuThuocTreo_BiCatBangThoiHanVaReadyTra503Nhanh()
    {
        using var factory = new FakeDependenciesFactory(
            rabbit: async ct =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return HealthCheckResult.Healthy();
            },
            timeout: TimeSpan.FromMilliseconds(300)
        );
        var client = factory.CreateClient();

        var sw = Stopwatch.StartNew();
        var (status, body) = await GetAsync(client, "/health/ready");
        sw.Stop();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"ready mất {sw.Elapsed}");
        var rabbit = Checks(body)["rabbitmq"];
        Assert.Equal("Unhealthy", rabbit.Status);
        Assert.Equal("timeout", rabbit.Description);
    }

    [Fact]
    public async Task ThongDiepLoiGocKhongRoRaEndpointAnDanh()
    {
        using var factory = new FakeDependenciesFactory(postgres: _ =>
            throw new InvalidOperationException("Host=db.internal;Password=hunter2 refused")
        );
        var client = factory.CreateClient();

        var res = await client.GetAsync("/health/ready");
        var text = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.DoesNotContain("hunter2", text);
        Assert.DoesNotContain("db.internal", text);
        Assert.Contains("check failed", text);
    }

    // ---- Đăng ký thật (không thay bằng giả): thời hạn, thẻ, mức độ nghiêm trọng của Qdrant ------------------------

    private static IReadOnlyDictionary<string, HealthCheckRegistration> RealRegistrations(
        Dictionary<string, string?> config
    )
    {
        using var factory =
            new WebApplicationFactory<AI_Tool_Management.Program>().WithWebHostBuilder(b =>
                b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config))
            );
        return factory
            .Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations.ToDictionary(r => r.Name);
    }

    [Fact]
    public void DangKyThat_MacDinh_TimeoutNganVaQdrantChiDegraded()
    {
        var regs = RealRegistrations(new());

        Assert.Equal(
            new[] { "laya", "postgres", "qdrant", "rabbitmq", "redis", "worker" },
            regs.Keys.Where(k => !k.StartsWith("ai-") && !k.StartsWith("worker-ai-"))
                .OrderBy(k => k)
        );
        // Mỗi provider trong AiCli:Providers có một check tuỳ chọn (lỗi chỉ Degraded).
        foreach (var cli in new[] { "ai-claude", "ai-codex", "ai-gemini", "worker-ai-claude" })
            Assert.Equal(HealthStatus.Degraded, regs[cli].FailureStatus);
        Assert.All(
            regs.Values,
            r =>
            {
                Assert.Equal(TimeSpan.FromSeconds(3), r.Timeout);
                Assert.Contains("ready", r.Tags);
            }
        );
        Assert.Equal(HealthStatus.Unhealthy, regs["postgres"].FailureStatus);
        Assert.Equal(HealthStatus.Unhealthy, regs["rabbitmq"].FailureStatus);
        Assert.Equal(HealthStatus.Degraded, regs["qdrant"].FailureStatus);
    }

    [Fact]
    public void DangKyThat_CauHinhDoiThoiHanVaBatBuocQdrant()
    {
        var regs = RealRegistrations(
            new() { ["Health:CheckTimeoutSeconds"] = "7", ["Health:RequireQdrant"] = "true" }
        );

        Assert.All(regs.Values, r => Assert.Equal(TimeSpan.FromSeconds(7), r.Timeout));
        Assert.Equal(HealthStatus.Unhealthy, regs["qdrant"].FailureStatus);
    }

    // ---- Từng check thật -------------------------------------------------------------------------------------------

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [Theory]
    [InlineData(HealthStatus.Degraded)]
    [InlineData(HealthStatus.Unhealthy)]
    public async Task QdrantCheck_KhongKetNoiDuoc_TraTheoFailureStatusCuaDangKy(
        HealthStatus failure
    )
    {
        var check = new QdrantHealthCheck(
            new NoHttp(),
            Options.Create(new QdrantOptions { Endpoint = "http://127.0.0.1:1" })
        );
        var context = new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("qdrant", check, failure, new[] { "ready" }),
        };

        var result = await check.CheckHealthAsync(context);

        Assert.Equal(failure, result.Status);
    }

    [Fact]
    public async Task QdrantCheck_ChuaCauHinh_LaHealthy()
    {
        var check = new QdrantHealthCheck(
            new NoHttp(),
            Options.Create(new QdrantOptions { Endpoint = "" })
        );

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }
}
