using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Hrm.Tests.Audit.AuditRig;

namespace Hrm.Tests.Audit;

/// <summary>Plan 025 phase 4: thời hạn giữ riêng của audit và job dọn không đụng dữ liệu còn trong hạn.</summary>
public class AuditRetentionTests
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Tạo mỗi dòng ở thời điểm <paramref name="ageDays"/> ngày trước "bây giờ" của rig.</summary>
    private static async Task SeedAgedAsync(
        AuditRig rig,
        params (string Target, double AgeDays)[] rows
    )
    {
        var now = rig.Time.GetUtcNow();
        using var scope = rig.Scope(TenantA, "alice");
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        foreach (var (target, age) in rows)
        {
            // ManualTimeProvider chỉ tiến/lùi bằng Advance: đặt mốc rồi trả về "bây giờ".
            var delta = -TimeSpan.FromDays(age);
            rig.Time.Advance(delta);
            audit.Append(
                new AuditRecord(
                    AuditActions.WorkRequestCreate,
                    AuditTargetTypes.WorkRequest,
                    target
                )
            );
            rig.Time.Advance(-delta);
        }
        Assert.Equal(now, rig.Time.GetUtcNow());
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
    }

    private static async Task<string[]> RemainingAsync(AuditRig rig) =>
        (await rig.ReadAsync()).Select(e => e.TargetId!).OrderBy(x => x).ToArray();

    [Fact]
    public void Mac_dinh_giu_365_ngay_dai_hon_du_lieu_run()
    {
        var options = new AuditOptions();

        Assert.Equal(TimeSpan.FromDays(365), options.Retention);
        Assert.True(options.Retention > new OutboxOptions().Retention); // Outbox/Inbox: 7 ngày
        Assert.True(
            options.Retention
                > TimeSpan.FromHours(
                    new Hrm.Application.Abstractions.Workspace.WorkspaceOptions().RetentionHours
                )
        );
    }

    [Fact]
    public void Gia_tri_cau_hinh_duoc_nang_len_san_hoac_tat_han()
    {
        Assert.Equal(
            TimeSpan.FromDays(AuditOptions.MinRetentionDays),
            new AuditOptions { RetentionDays = 1 }.Retention
        );
        Assert.Equal(TimeSpan.FromDays(90), new AuditOptions { RetentionDays = 90 }.Retention);
        Assert.Null(new AuditOptions { RetentionDays = 0 }.Retention);
        Assert.Null(new AuditOptions { RetentionDays = -5 }.Retention);
    }

    [Fact]
    public async Task Don_dep_chi_xoa_dong_qua_han_va_khong_dung_dong_con_trong_han()
    {
        await using var rig = new AuditRig();
        await SeedAgedAsync(
            rig,
            ("old-400d", 400),
            ("old-366d", 366),
            ("edge-365d-minus-1h", 365 - 1.0 / 24),
            ("recent-30d", 30),
            ("fresh", 0)
        );

        var removed = await rig
            .Services.GetRequiredService<IAuditRetention>()
            .PurgeExpiredAsync(default);

        Assert.Equal(2, removed);
        Assert.Equal(
            new[] { "edge-365d-minus-1h", "fresh", "recent-30d" },
            await RemainingAsync(rig)
        );

        // Chạy lại là no-op: không còn gì quá hạn.
        Assert.Equal(
            0,
            await rig.Services.GetRequiredService<IAuditRetention>().PurgeExpiredAsync(default)
        );
        Assert.Equal(3, (await RemainingAsync(rig)).Length);
    }

    [Fact]
    public async Task Het_han_theo_thoi_gian_troi_qua_va_dong_con_hang_ngay_van_con()
    {
        await using var rig = new AuditRig();
        await SeedAgedAsync(rig, ("a", 0));
        var retention = rig.Services.GetRequiredService<IAuditRetention>();

        rig.Time.Advance(364 * Day);
        Assert.Equal(0, await retention.PurgeExpiredAsync(default));
        Assert.Single(await rig.ReadAsync());

        rig.Time.Advance(2 * Day);
        Assert.Equal(1, await retention.PurgeExpiredAsync(default));
        Assert.Empty(await rig.ReadAsync());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Retention_tat_thi_khong_xoa_gi(string days)
    {
        await using var rig = new AuditRig(new() { ["Audit:RetentionDays"] = days });
        await SeedAgedAsync(rig, ("ancient", 2000));

        Assert.Equal(
            0,
            await rig.Services.GetRequiredService<IAuditRetention>().PurgeExpiredAsync(default)
        );
        Assert.Single(await rig.ReadAsync());
    }

    [Fact]
    public async Task Cau_hinh_thap_hon_san_van_giu_it_nhat_30_ngay()
    {
        await using var rig = new AuditRig(new() { ["Audit:RetentionDays"] = "1" });
        await SeedAgedAsync(rig, ("old-31d", 31), ("young-29d", 29));

        await rig.Services.GetRequiredService<IAuditRetention>().PurgeExpiredAsync(default);

        Assert.Equal(new[] { "young-29d" }, await RemainingAsync(rig));
    }

    [Fact]
    public async Task Job_nen_nuot_loi_va_tat_han_khi_giu_vo_han()
    {
        var failing = new AuditRetentionService(
            new ThrowingRetention(),
            new AuditOptions(),
            NullLogger<AuditRetentionService>.Instance
        );
        Assert.Equal(0, await failing.PurgeOnceAsync(default)); // không ném

        var disabled = new ThrowingRetention();
        var service = new AuditRetentionService(
            disabled,
            new AuditOptions { RetentionDays = 0 },
            NullLogger<AuditRetentionService>.Instance
        );
        await service.StartAsync(default);
        await service.StopAsync(default);
        Assert.Equal(0, disabled.Calls);
    }

    private sealed class ThrowingRetention : IAuditRetention
    {
        public int Calls { get; private set; }

        public Task<int> PurgeExpiredAsync(CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("db down");
        }
    }
}
