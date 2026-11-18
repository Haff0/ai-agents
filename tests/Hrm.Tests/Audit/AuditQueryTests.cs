using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Audit.AuditRig;

namespace Hrm.Tests.Audit;

/// <summary>Plan 025 phase 3: truy vấn có lọc + phân trang theo con trỏ.</summary>
public class AuditQueryTests
{
    private static async Task<AuditRig> SeedAsync()
    {
        var rig = new AuditRig();
        using var scope = rig.Scope(TenantA, "alice");
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();

        void Add(
            string actor,
            string action,
            string type,
            string id,
            AuditOutcome outcome = AuditOutcome.Success
        )
        {
            audit.Append(
                new AuditRecord(
                    action,
                    type,
                    id,
                    outcome,
                    Actor: new AuditActor(AuditActorTypes.ApiKey, actor)
                )
            );
            rig.Time.Advance(TimeSpan.FromMinutes(1));
        }

        Add("alice", AuditActions.WorkRequestCreate, AuditTargetTypes.WorkRequest, "wr-1"); // t+0
        Add("alice", AuditActions.RunStarted, AuditTargetTypes.WorkRequest, "wr-1"); // t+1
        Add("bob", AuditActions.WorkRequestCreate, AuditTargetTypes.WorkRequest, "wr-2"); // t+2
        Add("alice", AuditActions.WorkRequestCancel, AuditTargetTypes.WorkRequest, "wr-1"); // t+3
        Add("alice", AuditActions.RunCancelled, AuditTargetTypes.WorkRequest, "wr-1"); // t+4
        Add("bob", AuditActions.AuthDenied, AuditTargetTypes.Project, "p-1", AuditOutcome.Denied); // t+5
        Add(
            "bob",
            AuditActions.RunFailed,
            AuditTargetTypes.WorkRequest,
            "wr-2",
            AuditOutcome.Failed
        ); // t+6

        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        return rig;
    }

    private static async Task<AuditPage> QueryAsync(AuditRig rig, AuditQuery query)
    {
        using var scope = rig.Scope(TenantA, "admin");
        return await scope
            .ServiceProvider.GetRequiredService<IAuditLog>()
            .QueryAsync(query, default);
    }

    [Fact]
    public async Task Mac_dinh_moi_nhat_truoc_va_asc_dao_nguoc_lai()
    {
        await using var rig = await SeedAsync();

        var desc = await QueryAsync(rig, new AuditQuery());
        Assert.Equal(7, desc.Items.Count);
        Assert.Equal("run.failed", desc.Items[0].Action);
        Assert.Equal("workrequest.create", desc.Items[^1].Action);
        Assert.Null(desc.NextCursor);

        var asc = await QueryAsync(rig, new AuditQuery(Ascending: true));
        Assert.Equal(desc.Items.Select(i => i.Id).Reverse(), asc.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Loc_theo_actor_action_doi_tuong_ket_qua_va_khoang_thoi_gian()
    {
        await using var rig = await SeedAsync();
        var start = rig.StartUtc;

        Assert.Equal(
            new[] { "wr-1", "wr-1", "wr-1", "wr-1" },
            (await QueryAsync(rig, new AuditQuery(ActorId: "alice"))).Items.Select(i => i.TargetId)
        );

        Assert.Equal(
            2,
            (await QueryAsync(rig, new AuditQuery(Action: "workrequest.create"))).Items.Count
        );
        Assert.Equal(
            2,
            (await QueryAsync(rig, new AuditQuery(Action: "run.*"))).Items.Count(i =>
                i.Action != "run.failed"
            )
        );
        Assert.Equal(3, (await QueryAsync(rig, new AuditQuery(Action: "run.*"))).Items.Count);

        var target = await QueryAsync(
            rig,
            new AuditQuery(TargetType: AuditTargetTypes.WorkRequest, TargetId: "wr-2")
        );
        Assert.Equal(
            new[] { "run.failed", "workrequest.create" },
            target.Items.Select(i => i.Action)
        );

        var denied = Assert.Single(
            (await QueryAsync(rig, new AuditQuery(Outcome: AuditOutcome.Denied))).Items
        );
        Assert.Equal("auth.denied", denied.Action);

        // [t+2, t+4): chỉ hai dòng (t+2 và t+3), cận trên không bao gồm.
        var range = await QueryAsync(
            rig,
            new AuditQuery(
                FromUtc: start.AddMinutes(2),
                ToUtc: start.AddMinutes(4),
                Ascending: true
            )
        );
        Assert.Equal(
            new[] { "workrequest.create", "workrequest.cancel" },
            range.Items.Select(i => i.Action)
        );
    }

    [Fact]
    public async Task Phan_trang_theo_con_tro_duyet_het_khong_trung_khong_sot()
    {
        await using var rig = await SeedAsync();
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;

        do
        {
            var page = await QueryAsync(rig, new AuditQuery(Take: 3, Cursor: cursor));
            Assert.True(page.Items.Count <= 3);
            seen.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null && pages < 10);

        Assert.Equal(3, pages); // 3 + 3 + 1
        Assert.Equal(7, seen.Count);
        Assert.Equal(7, seen.Distinct().Count());
        Assert.Equal((await QueryAsync(rig, new AuditQuery())).Items.Select(i => i.Id), seen);
    }

    [Fact]
    public async Task Con_tro_sai_bi_tu_choi_va_take_duoc_kep_trong_gioi_han()
    {
        await using var rig = await SeedAsync();

        foreach (var bad in new[] { "abc", "-1", "0", "1.5" })
            await Assert.ThrowsAsync<InvalidAuditCursorException>(() =>
                QueryAsync(rig, new AuditQuery(Cursor: bad))
            );

        Assert.Equal(7, (await QueryAsync(rig, new AuditQuery(Take: 100_000))).Items.Count);
        Assert.Equal(7, (await QueryAsync(rig, new AuditQuery(Take: 0))).Items.Count); // 0/âm = mặc định
    }
}
