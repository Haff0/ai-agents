using System.Collections.Concurrent;
using System.Net;
using Hrm.Domain.Plans;
using Microsoft.EntityFrameworkCore;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 11: tạm dừng, tiếp tục, huỷ, thử lại, bỏ qua — đều idempotent và có kiểm quyền.</summary>
public sealed partial class PlanRunExecutorTests
{
    private string RunPath(Guid id, string suffix) =>
        $"/api/projects/{_project}/plan-runs/{id}{suffix}";

    private async Task SeedPausedAsync(
        Guid id,
        Action<List<PackageRun>> shape,
        string reason = "PackagesBlocked:910-02"
    )
    {
        await InDbAsync(async db =>
        {
            var run = await db.PlanRuns.SingleAsync(r => r.Id == id);
            run.Start(run.ApprovedSnapshotHash!, DateTime.UtcNow);
            var rows = await db
                .PackageRuns.Where(p => p.PlanRunId == id)
                .OrderBy(p => p.PackageId)
                .ToListAsync();
            shape(rows);
            run.Pause(reason, DateTime.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });
    }

    private static void RunAndEnd(
        PackageRun row,
        PackageRunState state = PackageRunState.Failed,
        int attempts = 1
    )
    {
        for (var i = 0; i < attempts; i++)
        {
            row.Start("T1", null, "b", DateTime.UtcNow);
            row.Finish(
                i == attempts - 1 ? state : PackageRunState.Failed,
                null,
                null,
                null,
                0m,
                DateTime.UtcNow
            );
        }
    }

    [Fact]
    public async Task Cancel_through_the_api_stops_the_run_and_is_idempotent()
    {
        var id = await ApprovedRunAsync();
        var started = new TaskCompletionSource();
        var executed = new ConcurrentQueue<string>();
        var engine = new SchedulerEngine(
            executed,
            async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        );
        var running = Executor().ExecuteAsync(TenantA, id, "w1", _ => engine, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var (status, body, _) = await _c.PostAsync(
            Bob,
            RunPath(id, "/cancel"),
            new { reason = "no longer needed" }
        );
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Cancelled", body.GetProperty("run").GetProperty("state").GetString());
        Assert.True(await running.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.All(await PackagesAsync(id), p => Assert.Equal(PackageRunState.Cancelled, p.State));
        Assert.Equal(HttpStatusCode.OK, (await _c.PostAsync(Bob, RunPath(id, "/cancel"))).Status);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, RunPath(id, "/resume"))).Status
        );
    }

    [Fact]
    public async Task Pause_then_resume_does_not_rerun_finished_packages()
    {
        var id = await ApprovedRunAsync();
        var started = new TaskCompletionSource();
        var firstLap = new ConcurrentQueue<string>();
        var engine = new SchedulerEngine(
            firstLap,
            async (package, ct) =>
            {
                if (package != "910-02")
                    return;
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        );
        var running = Executor().ExecuteAsync(TenantA, id, "w1", _ => engine, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var paused = await _c.PostAsync(Bob, RunPath(id, "/pause"), new { reason = "lunch" });
        Assert.Equal(HttpStatusCode.OK, paused.Status);
        Assert.Equal("Paused", paused.Body.GetProperty("run").GetProperty("state").GetString());
        Assert.True(await running.WaitAsync(TimeSpan.FromSeconds(20)));
        var rows = await PackagesAsync(id);
        Assert.Equal(PackageRunState.Accepted, rows[0].State);
        Assert.Equal(PackageRunState.Pending, rows[1].State);
        Assert.Equal(PackageRunState.Pending, rows[2].State);
        Assert.Equal(HttpStatusCode.OK, (await _c.PostAsync(Bob, RunPath(id, "/pause"))).Status);

        Assert.Equal(HttpStatusCode.OK, (await _c.PostAsync(Bob, RunPath(id, "/resume"))).Status);
        var secondLap = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(secondLap), default)
        );
        Assert.Equal(new[] { "910-02", "910-03" }, secondLap.ToArray());
        Assert.Equal(PlanRunState.Completed, (await RunAsync(id)).State);
    }

    [Fact]
    public async Task Skip_is_refused_while_other_packages_depend_on_the_package()
    {
        var id = await ApprovedRunAsync();
        await SeedPausedAsync(id, rows => RunAndEnd(rows[0]), "PackagesBlocked:910-01");

        var refused = await _c.PostAsync(Bob, RunPath(id, "/packages/910-01/skip"));
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Contains("depend", refused.Body.GetProperty("detail").GetString());

        var skipped = await _c.PostAsync(Bob, RunPath(id, "/packages/910-03/skip"));
        Assert.Equal(HttpStatusCode.OK, skipped.Status);
        Assert.Equal(PackageRunState.Skipped, (await PackagesAsync(id))[2].State);
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.PostAsync(Bob, RunPath(id, "/packages/910-03/skip"))).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.PostAsync(Bob, RunPath(id, "/packages/nope/skip"))).Status
        );
    }

    [Fact]
    public async Task Retry_requeues_the_package_and_its_blocked_dependents()
    {
        var id = await ApprovedRunAsync();
        await SeedPausedAsync(
            id,
            rows =>
            {
                RunAndEnd(rows[0], PackageRunState.Accepted);
                rows[0].MarkMerged();
                RunAndEnd(rows[1]);
                rows[2].Resolve(PackageRunState.Blocked, null, DateTime.UtcNow);
            }
        );

        var (status, body, _) = await _c.PostAsync(Bob, RunPath(id, "/packages/910-02/retry"));
        Assert.Equal(HttpStatusCode.OK, status);
        var states = body.GetProperty("packages")
            .EnumerateArray()
            .Select(p => p.GetProperty("state").GetString())
            .ToArray();
        Assert.Equal(new[] { "Accepted", "Pending", "Pending" }, states);
        Assert.Equal("Running", body.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.PostAsync(Bob, RunPath(id, "/packages/910-02/retry"))).Status
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, RunPath(id, "/packages/910-01/retry"))).Status
        );
    }

    [Fact]
    public async Task Retry_respects_the_attempt_limit_and_is_a_noop_for_waiting_packages()
    {
        var id = await ApprovedRunAsync();
        // Package chưa chạy: thử lại là không làm gì (idempotent), không phải lỗi.
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.PostAsync(Bob, RunPath(id, "/packages/910-01/retry"))).Status
        );
        await SeedPausedAsync(id, rows => RunAndEnd(rows[0], attempts: 3));
        var (status, body, _) = await _c.PostAsync(Bob, RunPath(id, "/packages/910-01/retry"));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("attempts", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Control_endpoints_require_the_run_permission_and_the_right_tenant()
    {
        var id = await ApprovedRunAsync();
        await _c.AddMemberAsync(Alice, _project, Carol, "Viewer");
        foreach (
            var suffix in new[]
            {
                "/pause",
                "/resume",
                "/cancel",
                "/packages/910-01/retry",
                "/packages/910-01/skip",
            }
        )
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await _c.PostAsync(Carol, RunPath(id, suffix))).Status
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await _c.PostAsync(Mallory, RunPath(id, suffix))).Status
            );
        }
        Assert.Equal(PlanRunState.Approved, (await RunAsync(id)).State);
    }
}
