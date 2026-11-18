using System.Reflection;
using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Audit;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Audit.AuditRig;

namespace Hrm.Tests.Audit;

/// <summary>Plan 025 phase 1: mô hình, ghi/đọc lại, làm sạch metadata, bất biến.</summary>
public class AuditLogTests
{
    private static AuditRecord Cancel(
        string target = "wr-1",
        Guid? tenant = null,
        AuditActor? actor = null,
        Dictionary<string, object?>? metadata = null
    ) =>
        new(
            AuditActions.WorkRequestCancel,
            AuditTargetTypes.WorkRequest,
            target,
            Metadata: metadata,
            TenantId: tenant,
            Actor: actor,
            CorrelationId: "corr-1"
        );

    [Fact]
    public async Task Append_roi_luu_doc_lai_dung_cac_truong()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope(TenantA, "alice"))
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            audit.Append(Cancel(metadata: new() { ["from"] = "Running", ["to"] = "Cancelling" }));

            Assert.Empty(await rig.ReadAsync()); // mới stage: chưa có gì trong DB cho tới khi SaveChanges của hành động chính
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }

        var e = Assert.Single(await rig.ReadAsync());
        Assert.Equal(TenantA, e.TenantId);
        Assert.Equal(AuditActorTypes.ApiKey, e.ActorType);
        Assert.Equal("alice", e.ActorId);
        Assert.Equal("workrequest.cancel", e.Action);
        Assert.Equal("workrequest", e.TargetType);
        Assert.Equal("wr-1", e.TargetId);
        Assert.Equal(AuditOutcome.Success, e.Outcome);
        Assert.Equal("corr-1", e.CorrelationId);
        Assert.Equal(rig.Time.GetUtcNow().UtcDateTime, e.OccurredUtc);
        Assert.True(e.Sequence > 0);
        using var meta = JsonDocument.Parse(e.MetadataJson!);
        Assert.Equal("Running", meta.RootElement.GetProperty("from").GetString());
        Assert.Equal("Cancelling", meta.RootElement.GetProperty("to").GetString());
    }

    [Fact]
    public async Task Metadata_giong_secret_bi_che_truoc_khi_luu()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope(TenantA, "alice"))
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            audit.Append(
                Cancel(
                    target: "Bearer abcdefghijklmnopqrstuvwx",
                    metadata: new()
                    {
                        ["apiKey"] = "plain-value-not-token-shaped",
                        ["X-Api-Key"] = "k-123",
                        ["note"] = "retry with password=hunter22 and sk-abcdefghijklmnopqrstu",
                        ["contact"] = "someone@example.com",
                        ["status"] = "ok",
                    }
                )
            );
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }

        var e = Assert.Single(await rig.ReadAsync());
        var all = e.MetadataJson + "|" + e.TargetId;
        Assert.DoesNotContain("plain-value-not-token-shaped", all);
        Assert.DoesNotContain("k-123", all);
        Assert.DoesNotContain("hunter22", all);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstu", all);
        Assert.DoesNotContain("someone@example.com", all);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwx", all);
        Assert.Contains("\"status\":\"ok\"", e.MetadataJson);
        Assert.Contains("[REDACTED]", e.MetadataJson);
    }

    [Fact]
    public async Task Dong_audit_da_ghi_khong_sua_duoc_va_khong_xoa_duoc_qua_DbContext()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope(TenantA, "alice"))
        {
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Append(Cancel());
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }

        using (var scope = rig.Scope(system: true)) // kể cả ngữ cảnh hệ thống (bỏ qua mọi bộ lọc tenant)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entry = await db.AuditEntries.SingleAsync();

            db.Entry(entry).Property(nameof(AuditEntry.Action)).CurrentValue = "workrequest.create";
            await Assert.ThrowsAsync<AuditImmutableException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            entry = await db.AuditEntries.SingleAsync();
            db.AuditEntries.Remove(entry);
            await Assert.ThrowsAsync<AuditImmutableException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
        }

        var stored = Assert.Single(await rig.ReadAsync());
        Assert.Equal("workrequest.cancel", stored.Action);
    }

    [Fact]
    public void Be_mat_ung_dung_khong_co_duong_sua_hoac_xoa()
    {
        // IAuditLog: chỉ thêm và truy vấn.
        var names = typeof(IAuditLog).GetMethods().Select(m => m.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "Append", "QueryAsync", "RecordAsync" }, names);

        // Thực thể bất biến: không setter công khai, không phương thức công khai đổi trạng thái.
        Assert.All(
            typeof(AuditEntry).GetProperties(),
            p => Assert.True(p.SetMethod is null || !p.SetMethod.IsPublic, p.Name)
        );
        var publicMethods = typeof(AuditEntry)
            .GetMethods(
                BindingFlags.Public
                    | BindingFlags.Instance
                    | BindingFlags.Static
                    | BindingFlags.DeclaredOnly
            )
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name);
        Assert.Equal(new[] { "Create" }, publicMethods);

        // Cổng đọc và các kiểu liên quan không có tên sửa/xoá.
        var forbidden = new[] { "Update", "Delete", "Remove", "Edit", "Purge" };
        foreach (var type in new[] { typeof(IAuditLog), typeof(EfAuditLog) })
            Assert.DoesNotContain(
                type.GetMethods(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
                ),
                m => forbidden.Any(f => m.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
            );
    }

    [Fact]
    public async Task Append_cua_tenant_khac_bi_bo_qua_khong_lam_hong_hanh_dong_chinh()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope(TenantA, "alice"))
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var work = new WorkRequest(
                Guid.NewGuid(),
                TenantA,
                Hrm.Domain.Tenancy.DefaultIds.ProjectId,
                "t",
                "d",
                null,
                null,
                null
            );
            db.WorkRequests.Add(work);
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Append(Cancel(tenant: TenantB));

            await db.SaveChangesAsync(); // không ném TenantIsolationException vì dòng khác tenant không được stage
            Assert.Equal(1, await db.WorkRequests.CountAsync());
        }

        Assert.Empty(await rig.ReadAsync());
    }

    [Fact]
    public async Task Query_chi_thay_audit_cua_tenant_goi()
    {
        await using var rig = new AuditRig();
        await SeedAsync(rig, TenantA, "alice", 3);
        await SeedAsync(rig, TenantB, "mallory", 2);

        using var scopeA = rig.Scope(TenantA, "admin-a");
        var page = await scopeA
            .ServiceProvider.GetRequiredService<IAuditLog>()
            .QueryAsync(new AuditQuery(Take: 100), default);
        Assert.Equal(3, page.Items.Count);
        Assert.All(page.Items, i => Assert.Equal("alice", i.ActorId));

        using var scopeNone = rig.Scope(); // chưa xác thực: fail-closed, không thấy gì
        Assert.Empty(
            (
                await scopeNone
                    .ServiceProvider.GetRequiredService<IAuditLog>()
                    .QueryAsync(new AuditQuery(), default)
            ).Items
        );
    }

    [Fact]
    public async Task RecordAsync_ghi_doc_lap_va_ghi_duoc_dong_khong_co_tenant()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope()) // request chưa xác thực: không tenant, không phải hệ thống
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // Thay đổi đang chờ của request KHÔNG được bị cuốn theo lần ghi audit độc lập.
            db.Employees.Add(
                new Hrm.Domain.Employees.Employee(Guid.NewGuid(), "E-1", "Pending change")
            );

            await scope
                .ServiceProvider.GetRequiredService<IAuditLog>()
                .RecordAsync(
                    new AuditRecord(
                        AuditActions.AuthDenied,
                        AuditTargetTypes.Endpoint,
                        Outcome: AuditOutcome.Denied,
                        TenantId: Guid.Empty,
                        Actor: AuditActor.Anonymous,
                        CorrelationId: "trace-1"
                    ),
                    default
                );

            var e = Assert.Single(await rig.ReadAsync());
            Assert.Equal(Guid.Empty, e.TenantId);
            Assert.Equal(AuditActorTypes.Anonymous, e.ActorType);
            Assert.Equal(AuditOutcome.Denied, e.Outcome);
            Assert.Equal("trace-1", e.CorrelationId);

            using var system = rig.Scope(system: true);
            Assert.Equal(
                0,
                await system
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .Employees.CountAsync()
            );
        }
    }

    [Fact]
    public async Task RecordAsync_loi_ghi_chi_log_canh_bao_khong_nem()
    {
        await using var rig = new AuditRig();
        using var scope = rig.Scope(TenantA, "alice");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audit = new EfAuditLog(db, scopes: new ThrowingScopeFactory());

        await audit.RecordAsync(Cancel(), default); // không ném

        Assert.Empty(await rig.ReadAsync());
    }

    [Fact]
    public async Task Doi_tac_Worker_va_he_thong_duoc_ghi_dung_loai_chu_the()
    {
        await using var rig = new AuditRig();
        using (var scope = rig.Scope(TenantA, "worker")) // UseMessageTenant đặt subject "worker": KHÔNG được nhận nhầm là Worker
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            audit.Append(Cancel("a", actor: AuditActor.Worker("host:1:abc")));
            audit.Append(Cancel("b", actor: AuditActor.System("lease-reaper")));
            audit.Append(Cancel("c")); // mặc định: người gọi hiện tại
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }

        var rows = await rig.ReadAsync();
        Assert.Equal(
            new[]
            {
                (AuditActorTypes.Worker, "host:1:abc"),
                (AuditActorTypes.System, "lease-reaper"),
                (AuditActorTypes.ApiKey, "worker"),
            },
            rows.Select(r => (r.ActorType, r.ActorId)).ToArray()
        );
    }

    [Fact]
    public void Chuoi_qua_dai_bi_cat_va_thieu_action_la_loi_lap_trinh()
    {
        var e = AuditEntry.Create(
            Guid.NewGuid(),
            DateTime.UtcNow,
            "apikey",
            new string('a', 500),
            "x.y",
            "t",
            new string('b', 500),
            AuditOutcome.Success,
            new string('c', 500)
        );
        Assert.Equal(AuditEntry.MaxActorIdLength, e.ActorId.Length);
        Assert.Equal(AuditEntry.MaxTargetIdLength, e.TargetId!.Length);
        Assert.Equal(AuditEntry.MaxCorrelationIdLength, e.CorrelationId!.Length);

        Assert.Throws<ArgumentException>(() =>
            AuditEntry.Create(
                Guid.NewGuid(),
                DateTime.UtcNow,
                "apikey",
                "a",
                " ",
                "t",
                null,
                AuditOutcome.Success
            )
        );
        Assert.Throws<ArgumentException>(() =>
            AuditEntry.Create(
                Guid.NewGuid(),
                DateTime.UtcNow,
                "apikey",
                "",
                "x.y",
                "t",
                null,
                AuditOutcome.Success
            )
        );
    }

    internal static async Task SeedAsync(
        AuditRig rig,
        Guid tenant,
        string actor,
        int count,
        string action = AuditActions.WorkRequestCreate
    )
    {
        using var scope = rig.Scope(tenant, actor);
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        for (var i = 0; i < count; i++)
        {
            audit.Append(new AuditRecord(action, AuditTargetTypes.WorkRequest, $"{actor}-{i}"));
            rig.Time.Advance(TimeSpan.FromSeconds(1));
        }
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("db down");
    }
}
