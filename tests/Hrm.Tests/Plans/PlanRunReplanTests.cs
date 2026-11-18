using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Hrm.Domain.Plans;
using Microsoft.EntityFrameworkCore;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 12: chia lại khi bị chặn — giữ package đã xong, cần duyệt lại, có giới hạn số lần.</summary>
public sealed partial class PlanRunExecutorTests
{
    private async Task SeedBlockedAsync(Guid id, int attemptsOf02 = 3)
    {
        await SeedPausedAsync(
            id,
            rows =>
            {
                RunAndEnd(rows[0], PackageRunState.Accepted);
                rows[0].MarkMerged();
                RunAndEnd(rows[1], PackageRunState.Failed, attemptsOf02);
                rows[2].Resolve(PackageRunState.Blocked, null, DateTime.UtcNow);
            }
        );
    }

    private static string Hash(JsonElement detail) =>
        detail.GetProperty("dag").GetProperty("hash").GetString()!;

    [Fact]
    public async Task Replan_keeps_accepted_packages_revises_the_broken_one_and_waits_for_approval()
    {
        var id = await ApprovedRunAsync();
        var v1 = (await _c.GetAsync(Alice, RunPath(id, ""))).Body;
        await SeedBlockedAsync(id);

        var (status, body, _) = await _c.PostAsync(Bob, RunPath(id, "/replan"));
        Assert.Equal(HttpStatusCode.OK, status);
        var run = body.GetProperty("run");
        Assert.Equal("AwaitingApproval", run.GetProperty("state").GetString());
        Assert.Equal(2, run.GetProperty("dagVersion").GetInt32());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("approvedSnapshotHash").ValueKind);

        var oldPackages = v1.GetProperty("dag").GetProperty("packages").EnumerateArray().ToList();
        var newPackages = body.GetProperty("dag").GetProperty("packages").EnumerateArray().ToList();
        Assert.Equal(oldPackages[0].GetRawText(), newPackages[0].GetRawText()); // đã Accepted: nguyên vẹn
        Assert.Equal(oldPackages[2].GetRawText(), newPackages[2].GetRawText()); // chỉ bị chặn vì phụ thuộc: không đổi
        Assert.NotEqual(oldPackages[1].GetRawText(), newPackages[1].GetRawText());
        Assert.Equal("T2", newPackages[1].GetProperty("tier").GetString()); // T1 -> T2: tăng một bậc
        Assert.Contains("Ghi chú lần chạy trước", newPackages[1].GetProperty("body").GetString());

        // Không chạy gì trước khi duyệt; phiên bản cũ vẫn xem được và hash khác nhau.
        var executed = new ConcurrentQueue<string>();
        Assert.False(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default)
        );
        Assert.Empty(executed);
        var (_, old, _) = await _c.GetAsync(Alice, RunPath(id, "?dagVersion=1"));
        Assert.Equal(Hash(v1), Hash(old));
        Assert.NotEqual(Hash(old), Hash(body));
        var events = await InDbAsync(db => db.PlanRunEvents.Select(e => e.Kind).ToListAsync());
        Assert.Contains("plan.replan.proposed", events);
    }

    [Fact]
    public async Task Approving_the_replan_resets_unfinished_packages_and_runs_only_those()
    {
        var id = await ApprovedRunAsync();
        await SeedBlockedAsync(id);
        var proposal = (await _c.PostAsync(Bob, RunPath(id, "/replan"))).Body;

        // Người tạo vẫn không tự duyệt được; hash cũ bị từ chối.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(
                    Alice,
                    RunPath(id, "/approve"),
                    new { expectedHash = Hash(proposal) }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _c.PostAsync(
                    Bob,
                    RunPath(id, "/approve"),
                    new { expectedHash = new string('0', 64) }
                )
            ).Status
        );
        var approved = await _c.PostAsync(
            Bob,
            RunPath(id, "/approve"),
            new { expectedHash = Hash(proposal) }
        );
        Assert.Equal(HttpStatusCode.OK, approved.Status);

        var rows = await PackagesAsync(id);
        Assert.Equal(PackageRunState.Accepted, rows[0].State);
        Assert.Equal(PackageRunState.Pending, rows[1].State);
        Assert.Equal(0, rows[1].Attempts); // định nghĩa đổi: bắt đầu lại từ 0 lượt
        Assert.Equal(PackageRunState.Pending, rows[2].State);

        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default)
        );
        Assert.Equal(new[] { "910-02", "910-03" }, executed.ToArray());
        Assert.Equal(PlanRunState.Completed, (await RunAsync(id)).State);
    }

    [Fact]
    public async Task Replan_requires_a_broken_package_a_paused_run_and_respects_the_limit()
    {
        var id = await ApprovedRunAsync();
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, RunPath(id, "/replan"))).Status
        ); // chưa Paused

        await SeedPausedAsync(id, rows => RunAndEnd(rows[0], PackageRunState.Accepted)); // không gì hỏng
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, RunPath(id, "/replan"))).Status
        );

        await InDbAsync(async db =>
        {
            var rows = await db
                .PackageRuns.Where(p => p.PlanRunId == id)
                .OrderBy(p => p.PackageId)
                .ToListAsync();
            RunAndEnd(rows[1], PackageRunState.Failed, 3);
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Equal(HttpStatusCode.OK, (await _c.PostAsync(Bob, RunPath(id, "/replan"))).Status);

        // Hết số lần chia lại cho phép (mặc định 2): mô phỏng bằng cách đưa về Paused rồi chia lại nữa.
        for (var i = 0; i < 3; i++)
        {
            await InDbAsync(async db =>
            {
                var run = await db.PlanRuns.SingleAsync(r => r.Id == id);
                var current = await db
                    .PackageRuns.Where(p => p.PlanRunId == id && p.PackageId == "910-02")
                    .SingleAsync();
                if (current.State == PackageRunState.Pending)
                {
                    current.Start("T1", null, "b", DateTime.UtcNow);
                    current.Finish(PackageRunState.Failed, null, null, null, 0m, DateTime.UtcNow);
                }
                if (run.State == PlanRunState.AwaitingApproval)
                    db.Entry(run).Property(nameof(PlanRun.State)).CurrentValue =
                        PlanRunState.Paused;
                await db.SaveChangesAsync();
                return 0;
            });
            var next = await _c.PostAsync(Bob, RunPath(id, "/replan"));
            if (next.Status == HttpStatusCode.Conflict)
            {
                Assert.Contains("limit", next.Body.GetProperty("detail").GetString());
                return;
            }
        }
        Assert.Fail("The replan limit was never enforced.");
    }

    [Fact]
    public async Task Packages_that_already_finished_cannot_be_edited_after_a_replan()
    {
        var id = await ApprovedRunAsync();
        await SeedBlockedAsync(id);
        var proposal = (await _c.PostAsync(Bob, RunPath(id, "/replan"))).Body;
        var packages = proposal
            .GetProperty("dag")
            .GetProperty("packages")
            .EnumerateArray()
            .ToList();
        var edited = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            packages[0].GetRawText()
        )!;
        edited["title"] = "Tampered";

        var tamper = await _c.PutAsync(
            Alice,
            RunPath(id, "/dag"),
            new
            {
                expectedVersion = 2,
                packages = new object[]
                {
                    edited,
                    JsonSerializer.Deserialize<JsonElement>(packages[1].GetRawText()),
                    JsonSerializer.Deserialize<JsonElement>(packages[2].GetRawText()),
                },
            }
        );
        Assert.Equal((HttpStatusCode)422, tamper.Status);

        var allowed = await _c.PutAsync(
            Alice,
            RunPath(id, "/dag"),
            new
            {
                expectedVersion = 2,
                packages = packages
                    .Select(p => JsonSerializer.Deserialize<JsonElement>(p.GetRawText()))
                    .ToArray(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, allowed.Status);
        Assert.Equal(3, allowed.Body.GetProperty("run").GetProperty("dagVersion").GetInt32());
    }

    [Fact]
    public async Task The_worker_proposes_a_replan_by_itself_when_a_package_exhausts_its_attempts()
    {
        var id = await ApprovedRunAsync();
        await InDbAsync(async db =>
        {
            var rows = await db
                .PackageRuns.Where(p => p.PlanRunId == id)
                .OrderBy(p => p.PackageId)
                .ToListAsync();
            RunAndEnd(rows[0], PackageRunState.Accepted);
            rows[0].MarkMerged();
            RunAndEnd(rows[1], PackageRunState.Failed, 2);
            rows[1].Requeue(); // đã dùng 2/3 lượt; lượt thứ ba sẽ thất bại
            await db.SaveChangesAsync();
            return 0;
        });

        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(
                    TenantA,
                    id,
                    "w1",
                    _ => new SchedulerEngine(executed, null, ["910-02"]),
                    default
                )
        );

        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.AwaitingApproval, run.State); // đề xuất chia lại, KHÔNG tự chạy tiếp
        Assert.Equal(2, run.DagVersion);
        Assert.Equal(1, run.ReplanCount);
        Assert.Null(run.LeaseOwner);
        Assert.Equal(new[] { "910-02" }, executed.ToArray());
    }
}
