using System.Text.Json;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Retention;
using Hrm.Tests.Messaging;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Retention;

public class RetentionDomainTests
{
    [Fact]
    public void Purge_xoa_noi_dung_giu_metadata_va_doi_Version()
    {
        var w = new WorkRequest(Guid.NewGuid(), "tiêu đề", "mô tả nhạy cảm");
        w.MarkRunning();
        w.MarkCompleted("tóm tắt");
        var (updated, version, created) = (w.UpdatedUtc, w.Version, w.CreatedUtc);
        var now = DateTime.UtcNow.AddDays(200);

        Assert.True(w.Purge(now));

        Assert.Equal(string.Empty, w.Description);
        Assert.Null(w.Summary);
        Assert.Equal(now, w.PurgedAt);
        Assert.Equal(("tiêu đề", WorkRequestStatus.Completed), (w.Title, w.Status));
        Assert.Equal((updated, created), (w.UpdatedUtc, w.CreatedUtc));
        Assert.NotEqual(version, w.Version); // retry đang giữ bản cũ sẽ bị token đồng thời từ chối
    }

    [Fact]
    public void Purge_la_idempotent_giu_moc_PurgedAt_dau_tien()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.RequestCancel(); // Queued -> Cancelled
        var first = DateTime.UtcNow;
        Assert.True(w.Purge(first));
        var version = w.Version;

        Assert.False(w.Purge(first.AddDays(1)));

        Assert.Equal(first, w.PurgedAt);
        Assert.Equal(version, w.Version);
    }

    [Theory]
    [InlineData(WorkRequestStatus.Queued)]
    [InlineData(WorkRequestStatus.Running)]
    [InlineData(WorkRequestStatus.Cancelling)]
    public void Purge_request_chua_ket_thuc_bi_tu_choi(WorkRequestStatus status)
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        if (status != WorkRequestStatus.Queued)
            w.MarkRunning();
        if (status == WorkRequestStatus.Cancelling)
            w.RequestCancel();

        Assert.Throws<InvalidOperationException>(() => w.Purge(DateTime.UtcNow));

        Assert.Null(w.PurgedAt);
        Assert.Equal("d", w.Description);
    }

    [Fact]
    public void Request_da_don_khong_requeue_duoc()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning();
        w.MarkFailed("x");
        w.Purge(DateTime.UtcNow);

        Assert.Throws<InvalidOperationException>(() => w.Requeue());
    }

    [Fact]
    public void AgentRun_PurgeContent_giu_metadata_va_khong_dung_toi_run_dang_chay()
    {
        var running = AgentRun.Start(Guid.NewGuid(), "claude", "sonnet", "T2", "WP-1", "Rule");
        Assert.Throws<InvalidOperationException>(() => running.PurgeContent(DateTime.UtcNow));

        var done = AgentRun.Start(Guid.NewGuid(), "claude", "sonnet", "T2", "WP-1", "Rule");
        done.Fail("lỗi", "{\"a\":1}");
        var ended = done.EndedUtc;
        var now = DateTime.UtcNow;

        Assert.True(done.PurgeContent(now));
        Assert.False(done.PurgeContent(now.AddDays(1)));

        Assert.Null(done.ResultJson);
        Assert.Null(done.ErrorMessage);
        Assert.Equal(now, done.PurgedAt);
        Assert.Equal(
            ("claude", "sonnet", "T2", "WP-1", "Rule", AgentRunStatus.Failed),
            (done.Cli, done.Model, done.Tier, done.PackageId, done.RoutingSource, done.Status)
        );
        Assert.Equal(ended, done.EndedUtc);
    }
}

public class RetentionOptionsTests
{
    private static RetentionOptions Bind(Dictionary<string, string?> values)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var options = new RetentionOptions();
        config.GetSection(RetentionOptions.SectionName).Bind(options);
        return options;
    }

    [Fact]
    public void Mac_dinh_hop_le_va_khop_bang_trong_tai_lieu()
    {
        var o = new RetentionOptions();

        Assert.Empty(o.Validate());
        Assert.Equal(
            (30, 180, 30, 365),
            (o.RunLogDays, o.CompletedRequestDays, o.ArtifactDays, o.HardDeleteDays)
        );
        Assert.True(o.Enabled);
        Assert.False(o.DryRun);
    }

    [Fact]
    public void Doc_tu_cau_hinh()
    {
        var o = Bind(
            new()
            {
                ["Retention:RunLogDays"] = "7",
                ["Retention:CompletedRequestDays"] = "0",
                ["Retention:DryRun"] = "true",
                ["Retention:BatchSize"] = "10",
            }
        );

        Assert.Equal(7, o.RunLogDays);
        Assert.Null(o.CompletedRequest); // 0 = giữ vĩnh viễn
        Assert.Equal(TimeSpan.FromDays(7), o.RunLog);
        Assert.True(o.DryRun);
        Assert.Equal(10, o.BatchSize);
    }

    [Theory]
    [InlineData("Retention:RunLogDays", "-1", "RunLogDays")]
    [InlineData("Retention:CompletedRequestDays", "-30", "CompletedRequestDays")]
    [InlineData("Retention:ArtifactDays", "-1", "ArtifactDays")]
    [InlineData("Retention:HardDeleteDays", "-5", "HardDeleteDays")]
    [InlineData("Retention:RunLogDays", "999999", "RunLogDays")]
    [InlineData("Retention:BatchSize", "0", "BatchSize")]
    [InlineData("Retention:BatchSize", "100000", "BatchSize")]
    [InlineData("Retention:IntervalMinutes", "0", "IntervalMinutes")]
    [InlineData("Retention:BatchPauseMilliseconds", "-1", "BatchPauseMilliseconds")]
    public void Gia_tri_sai_bi_bao_loi(string key, string value, string expectedInMessage)
    {
        var errors = Bind(new() { [key] = value }).Validate();

        var error = Assert.Single(errors);
        Assert.Contains(expectedInMessage, error);
    }

    [Fact]
    public async Task Cau_hinh_am_bi_tu_choi_ngay_khi_khoi_dong_host()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Retention:RunLogDays"] = "-7" }
        );
        builder.Services.AddRetention(builder.Configuration);
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("RunLogDays", ex.Message);
    }

    [Fact]
    public async Task Cau_hinh_hop_le_khoi_dong_binh_thuong()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Retention:RunLogDays"] = "7" }
        );
        builder.Services.AddRetention(builder.Configuration);
        using var host = builder.Build();

        await host.StartAsync();
        await host.StopAsync();

        Assert.Equal(
            7,
            host.Services.GetRequiredService<IOptions<RetentionOptions>>().Value.RunLogDays
        );
    }
}

public class RetentionLifecycleGuardTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    private static async Task<Guid> SeedPurgedAsync(string name, WorkRequestStatus status)
    {
        await using var db = NewDb(name);
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning();
        if (status == WorkRequestStatus.Failed)
            w.MarkFailed("x");
        else
            w.MarkCompleted("ok");
        w.Purge(DateTime.UtcNow);
        db.WorkRequests.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    }

    [Theory]
    [InlineData(RetryMode.Requeue)]
    [InlineData(RetryMode.NewRequest)]
    public async Task Retry_request_da_don_bi_Conflict_va_khong_phat_su_kien(RetryMode mode)
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedPurgedAsync(name, WorkRequestStatus.Failed);
        await using var db = NewDb(name);
        var handler = new RetryWorkRequestHandler(new WorkRepository(db), new EfEventOutbox(db));

        var result = await handler.HandleAsync(id, mode, "corr", default);

        Assert.Equal(LifecycleOutcome.Conflict, result.Outcome);
        Assert.Contains("Retention", result.Error);
        await using var check = NewDb(name);
        Assert.Empty(await check.Set<OutboxMessage>().ToListAsync());
        Assert.Equal(1, await check.WorkRequests.CountAsync());
    }

    [Fact]
    public async Task Replay_DLQ_cua_request_da_don_khong_phat_lai_va_message_van_o_DLQ()
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedPurgedAsync(name, WorkRequestStatus.Failed);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add(
            "m1",
            JsonSerializer.Serialize(
                new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "c", id, "t")
            ),
            "r"
        );
        await using var db = NewDb(name);
        var handler = new DeadLetterAdminHandler(
            dlq,
            new WorkRepository(db),
            new EfEventOutbox(db)
        );

        var result = await handler.ReplayAsync("m1", "c", default);

        Assert.Equal(ReplayOutcome.NotReplayable, result.Outcome);
        Assert.Contains("Retention", result.Detail);
        Assert.Equal(1, dlq.Count);
    }
}

[Collection("Retention")]
public class RetentionCleanupServiceTests
{
    private static (
        ServiceProvider Provider,
        RetentionCleanupService Service,
        string DbName,
        ManualTimeProvider Time
    ) Build(RetentionOptions options)
    {
        var dbName = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        // Giống DI thật: ITenantContext theo scope, mặc định RỖNG (fail-closed) cho tới khi có ai SetSystem/SetTenant.
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton(Options.Create(options));
        services.AddScoped<IRetentionCleaner, RetentionCleaner>();
        services.AddSingleton<IEnumerable<IRetentionTarget>>(Array.Empty<IRetentionTarget>());
        services.AddSingleton<RetentionCleanupService>(sp => new RetentionCleanupService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            NullLogger<RetentionCleanupService>.Instance
        ));
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<RetentionCleanupService>(), dbName, time);
    }

    [Fact]
    public async Task Job_chay_o_che_do_he_thong_nen_don_duoc_du_lieu_cua_moi_tenant()
    {
        var options = new RetentionOptions { BatchPauseMilliseconds = 0 };
        var (provider, service, dbName, time) = Build(options);
        await using var _ = provider;
        var tenantA = Guid.NewGuid();
        await using (
            var seed = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
            )
        )
        {
            var w = new WorkRequest(
                Guid.NewGuid(),
                tenantA,
                Guid.NewGuid(),
                "t",
                "d",
                null,
                null,
                null
            );
            w.MarkRunning();
            w.MarkCompleted("ok");
            seed.WorkRequests.Add(w);
            await seed.SaveChangesAsync();
        }
        time.Advance(TimeSpan.FromDays(200));

        var report = await service.RunOnceAsync(default);

        Assert.NotNull(report);
        Assert.Equal(RetentionRunState.Completed, report!.State);
        Assert.Equal(1, report.RequestContentsPurged);
    }

    [Fact]
    public async Task Loi_trong_mot_luot_chi_duoc_log_khong_nem_ra_host()
    {
        var options = new RetentionOptions { RunLogDays = -1 }; // cleaner ném InvalidOperationException
        var (provider, service, _, _) = Build(options);
        await using var _ = provider;

        var report = await service.RunOnceAsync(default);

        Assert.Null(report);
    }

    [Fact]
    public async Task Khi_tat_Enabled_dich_vu_ket_thuc_ngay_khong_giu_timer()
    {
        var options = new RetentionOptions { Enabled = false };
        var (provider, service, _, _) = Build(options);
        await using var _ = provider;

        await service.StartAsync(default);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(default);

        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
    }
}
