using System.Text;
using System.Text.Json;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Messaging;

public class DeadLetterAdminTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    private static string BodyOf(Guid workRequestId) =>
        JsonSerializer.Serialize(
            new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "c", workRequestId, "t")
        );

    private static async Task<Guid> SeedAsync(string dbName, WorkRequestStatus status)
    {
        await using var db = NewDb(dbName);
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        if (status != WorkRequestStatus.Queued)
            w.MarkRunning();
        if (status == WorkRequestStatus.Completed)
            w.MarkCompleted("ok");
        if (status == WorkRequestStatus.Failed)
            w.MarkFailed("boom");
        db.WorkRequests.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    }

    private static (DeadLetterAdminHandler Handler, AppDbContext Db) Handler(
        string dbName,
        InMemoryDeadLetterQueue dlq
    )
    {
        var db = NewDb(dbName);
        return (new DeadLetterAdminHandler(dlq, new WorkRepository(db), new EfEventOutbox(db)), db);
    }

    [Fact]
    public async Task Replay_dua_request_Failed_ve_Queued_phat_su_kien_moi_va_xoa_khoi_DLQ()
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedAsync(name, WorkRequestStatus.Failed);
        var dlq = new InMemoryDeadLetterQueue();
        var originalEventId = Guid.NewGuid().ToString();
        dlq.Add(
            originalEventId,
            BodyOf(id),
            "Gave up after 4 attempt(s)",
            "Exhausted",
            attempts: 3
        );
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        var result = await handler.ReplayAsync(originalEventId, "corr-replay", default);

        Assert.Equal(ReplayOutcome.Replayed, result.Outcome);
        Assert.Equal(id, result.WorkRequestId);
        Assert.Equal(0, dlq.Count);

        await using var check = NewDb(name);
        Assert.Equal(
            WorkRequestStatus.Queued,
            (await check.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id)).Status
        );
        var row = Assert.Single(await check.Set<OutboxMessage>().AsNoTracking().ToListAsync());
        Assert.Equal("workrequest.created", row.RoutingKey);
        Assert.Equal("corr-replay", row.CorrelationId);
        Assert.NotEqual(originalEventId, row.Id.ToString()); // EventId mới: Inbox không coi là bản trùng
    }

    [Fact]
    public async Task Replay_hai_lan_lan_hai_khong_tim_thay()
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedAsync(name, WorkRequestStatus.Failed);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("m1", BodyOf(id), "r");
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        Assert.Equal(
            ReplayOutcome.Replayed,
            (await handler.ReplayAsync("m1", "c", default)).Outcome
        );
        Assert.Equal(
            ReplayOutcome.NotFound,
            (await handler.ReplayAsync("m1", "c", default)).Outcome
        );
    }

    [Fact]
    public async Task Request_khong_con_Failed_thi_khong_phat_lai_va_message_van_o_DLQ()
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedAsync(name, WorkRequestStatus.Completed);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("m1", BodyOf(id), "r");
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        var result = await handler.ReplayAsync("m1", "c", default);

        Assert.Equal(ReplayOutcome.NotReplayable, result.Outcome);
        Assert.Contains("Completed", result.Detail);
        Assert.Equal(1, dlq.Count);
        await using var check = NewDb(name);
        Assert.Empty(await check.Set<OutboxMessage>().ToListAsync());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"Title\":\"x\"}")]
    [InlineData("{\"WorkRequestId\":\"not-a-guid\"}")]
    public async Task Message_khong_co_WorkRequestId_hop_le_khong_phat_lai_duoc(string body)
    {
        var name = Guid.NewGuid().ToString();
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("m1", body, "Unreadable message", "Unreadable");
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        var result = await handler.ReplayAsync("m1", "c", default);

        Assert.Equal(ReplayOutcome.NotReplayable, result.Outcome);
        Assert.Equal(1, dlq.Count);
    }

    [Fact]
    public async Task ReplayAll_dem_so_phat_lai_va_so_bo_qua()
    {
        var name = Guid.NewGuid().ToString();
        var failed1 = await SeedAsync(name, WorkRequestStatus.Failed);
        var failed2 = await SeedAsync(name, WorkRequestStatus.Failed);
        var done = await SeedAsync(name, WorkRequestStatus.Completed);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("a", BodyOf(failed1), "r");
        dlq.Add("b", BodyOf(done), "r");
        dlq.Add("c", BodyOf(failed2), "r");
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        var all = await handler.ReplayAllAsync(50, "c", default);

        Assert.Equal(2, all.Replayed);
        Assert.Equal(1, all.Skipped);
        Assert.Equal(1, dlq.Count); // chỉ message của request Completed còn lại
    }

    [Fact]
    public async Task Discard_loai_message_khoi_DLQ_khong_dong_den_request()
    {
        var name = Guid.NewGuid().ToString();
        var id = await SeedAsync(name, WorkRequestStatus.Failed);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("m1", BodyOf(id), "r");
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        Assert.True(await handler.DiscardAsync("m1", default));
        Assert.False(await handler.DiscardAsync("m1", default));
        Assert.Equal(0, dlq.Count);
        await using var check = NewDb(name);
        Assert.Equal(
            WorkRequestStatus.Failed,
            (await check.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id)).Status
        );
    }

    [Fact]
    public async Task List_tra_ly_do_va_so_lan_thu_ma_khong_lam_mat_message()
    {
        var name = Guid.NewGuid().ToString();
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add(
            "m1",
            BodyOf(Guid.NewGuid()),
            "Gave up after 4 attempt(s): TimeoutException",
            "Exhausted",
            attempts: 3
        );
        var (handler, db) = Handler(name, dlq);
        await using var _ = db;

        var entries = await handler.ListAsync(10, default);

        var e = Assert.Single(entries);
        Assert.Equal("Exhausted", e.Kind);
        Assert.Equal(3, e.Attempts);
        Assert.Contains("TimeoutException", e.Reason);
        Assert.NotNull(e.WorkRequestId);
        Assert.NotNull(e.DeadLetteredUtc);
        Assert.Equal(1, dlq.Count);
    }

    private static (DeadLetterAdminHandler Handler, AppDbContext Db) HandlerFor(
        string dbName,
        InMemoryDeadLetterQueue dlq,
        Guid tenantId
    )
    {
        var db = NewDb(dbName);
        var ctx = new Hrm.Application.Abstractions.Tenancy.AmbientTenantContext();
        ctx.SetTenant(tenantId, "ops", new[] { "admin" });
        return (
            new DeadLetterAdminHandler(dlq, new WorkRepository(db), new EfEventOutbox(db), ctx),
            db
        );
    }

    private static async Task<Guid> SeedTenantRequestAsync(string dbName, Guid tenantId)
    {
        await using var db = NewDb(dbName);
        var w = new WorkRequest(
            Guid.NewGuid(),
            tenantId,
            Guid.NewGuid(),
            "t",
            "d",
            null,
            null,
            null
        );
        w.MarkRunning();
        w.MarkFailed("boom");
        db.WorkRequests.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    }

    private static string TenantBodyOf(Guid workRequestId, Guid tenantId) =>
        JsonSerializer.Serialize(
            new WorkRequestCreatedEvent(
                Guid.NewGuid(),
                DateTime.UtcNow,
                "c",
                workRequestId,
                "t",
                tenantId,
                Guid.NewGuid()
            )
        );

    [Fact]
    public async Task Tenant_chi_thay_va_phat_lai_message_DLQ_cua_chinh_minh()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var name = Guid.NewGuid().ToString();
        var idA = await SeedTenantRequestAsync(name, tenantA);
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("msg-a", TenantBodyOf(idA, tenantA), "r");

        // Tenant B: không thấy, không phát lại, không loại bỏ được (và không biết là có tồn tại).
        var (b, dbB) = HandlerFor(name, dlq, tenantB);
        await using (dbB)
        {
            Assert.Empty(await b.ListAsync(50, default));
            Assert.Equal(
                ReplayOutcome.NotFound,
                (await b.ReplayAsync("msg-a", "c", default)).Outcome
            );
            Assert.False(await b.DiscardAsync("msg-a", default));
            Assert.Equal(0, (await b.ReplayAllAsync(50, "c", default)).Replayed);
            Assert.Equal(1, dlq.Count);
        }

        // Tenant A: thấy và phát lại được.
        var (a, dbA) = HandlerFor(name, dlq, tenantA);
        await using (dbA)
        {
            Assert.Single(await a.ListAsync(50, default));
            var result = await a.ReplayAsync("msg-a", "c", default);
            Assert.Equal(ReplayOutcome.Replayed, result.Outcome);
        }

        await using var check = NewDb(name);
        var evt = Assert.Single(await check.Set<OutboxMessage>().AsNoTracking().ToListAsync());
        Assert.Contains(tenantA.ToString(), evt.Payload); // sự kiện mới mang đúng TenantId để Worker dựng context
    }

    [Fact]
    public async Task Message_khong_ro_tenant_chi_thuoc_tenant_mac_dinh()
    {
        var name = Guid.NewGuid().ToString();
        var dlq = new InMemoryDeadLetterQueue();
        dlq.Add("legacy", "not json", "Unreadable message", "Unreadable"); // không xác định được tenant

        var (other, dbOther) = HandlerFor(name, dlq, Guid.NewGuid());
        await using (dbOther)
            Assert.Empty(await other.ListAsync(50, default));

        var (def, dbDef) = HandlerFor(name, dlq, Hrm.Domain.Tenancy.DefaultIds.TenantId);
        await using (dbDef)
            Assert.Single(await def.ListAsync(50, default));
    }

    [Fact]
    public void Mapper_doc_header_dang_byte_array_nhu_RabbitMQ_tra_ve()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitTopology.DeadReasonHeader] = Encoding.UTF8.GetBytes("lý do có dấu"),
            [RabbitTopology.DeadKindHeader] = Encoding.UTF8.GetBytes("Permanent"),
            [RabbitTopology.AttemptHeader] = 2,
            [RabbitTopology.OriginalRoutingKeyHeader] = Encoding.UTF8.GetBytes(
                "workrequest.created"
            ),
            [RabbitTopology.DeadUtcHeader] = Encoding.UTF8.GetBytes("2026-10-10T01:02:03.0000000Z"),
        };

        var entry = DeadLetterEntryMapper.From(
            "id-1",
            "corr",
            "WorkRequestCreatedEvent",
            headers,
            new string('x', 900)
        );

        Assert.Equal("lý do có dấu", entry.Reason);
        Assert.Equal("Permanent", entry.Kind);
        Assert.Equal(2, entry.Attempts);
        Assert.Equal("workrequest.created", entry.OriginalRoutingKey);
        Assert.Equal(new DateTime(2026, 10, 10, 1, 2, 3, DateTimeKind.Utc), entry.DeadLetteredUtc);
        Assert.Equal(500, entry.BodyPreview.Length);
        Assert.Null(entry.WorkRequestId);
    }
}
