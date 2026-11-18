using System.Collections.Concurrent;
using System.Net;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Plans;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 9: thực thi bền vững — thứ tự, tiếp tục sau khi chết giữa chừng, hash, ngân sách, lease.</summary>
public sealed partial class PlanRunExecutorTests : IAsyncLifetime
{
    private const string ChainPlan = """
        # Chain
        - **Trạng thái:** approved

        ### Phase 1 — A
        - **Việc:** a
        - **File/Project đụng tới:** `Hrm.Domain/A/*`
        - **Kiểm chứng:** t
        - **Độ phức tạp ước tính:** 2
        ### Phase 2 — B
        - **Việc:** b
        - **File/Project đụng tới:** `Hrm.Domain/B/*`
        - **Kiểm chứng:** t
        - **Độ phức tạp ước tính:** 2
        ### Phase 3 — C
        - **Việc:** c
        - **File/Project đụng tới:** `Hrm.Domain/C/*`
        - **Kiểm chứng:** t
        - **Độ phức tạp ước tính:** 2
        """;

    private readonly HostFactory _factory = new();
    private TenancyClient _c = null!;
    private Guid _project;

    public async Task InitializeAsync()
    {
        _c = new TenancyClient(_factory);
        _project = await _c.CreateProjectAsync(Alice, "Exec", repoUrl: "https://example.com/r.git");
        await _c.AddMemberAsync(Alice, _project, Bob, "Maintainer");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    /// <summary>Engine giả dùng ĐÚNG PackageScheduler với executor giả, nên cổng ngân sách và kết quả khởi tạo là thật.</summary>
    private sealed class SchedulerEngine(
        ConcurrentQueue<string> executed,
        Func<string, CancellationToken, Task>? beforeFinish = null,
        HashSet<string>? failing = null
    ) : IPlanRunEngine
    {
        private sealed class Exec(
            ConcurrentQueue<string> executed,
            Func<string, CancellationToken, Task>? gate,
            HashSet<string>? failing
        ) : IPackageExecutor
        {
            public async Task<PackageOutcome> ExecuteAsync(
                PackageExecutionRequest r,
                CancellationToken ct
            )
            {
                executed.Enqueue(r.Package.Id);
                if (gate is not null)
                    await gate(r.Package.Id, ct);
                return new PackageOutcome(
                    r.Package.Id,
                    failing?.Contains(r.Package.Id) == true
                        ? PackageOutcomeStatus.Failed
                        : PackageOutcomeStatus.Accepted,
                    failing?.Contains(r.Package.Id) == true ? "boom" : null,
                    null,
                    r.Package.Tier,
                    1,
                    r.Package.Branch,
                    RepoPath: r.Package.RepoAlias is { } alias ? "/repo-" + alias : "/repo"
                );
            }
        }

        public async Task<PlanRunEngineResult> RunAsync(
            PlanRunEngineInput input,
            CancellationToken ct
        )
        {
            var graph = PackageGraph.Build(input.Packages);
            var scheduler = new PackageScheduler(
                new Exec(executed, beforeFinish, failing),
                NullLogger<PackageScheduler>.Instance
            );
            var scheduled = await scheduler.RunAsync(
                graph,
                new SchedulerRequest(
                    input.RunId,
                    input.RepoUrl,
                    _ => input.BaseBranch,
                    2,
                    OnEvent: input.Hooks.OnEvent,
                    InitialOutcomes: input.Hooks.InitialOutcomes,
                    PauseGate: input.Hooks.PauseGate,
                    ProjectId: input.ProjectId
                ),
                ct
            );
            var status =
                scheduled.PausedReason is not null ? DispatchStatus.Paused
                : scheduled.Cancelled ? DispatchStatus.Cancelled
                : scheduled.Outcomes.All(o => o.IsAccepted) ? DispatchStatus.Completed
                : DispatchStatus.Incomplete;
            return new PlanRunEngineResult(
                status,
                scheduled.PausedReason,
                scheduled.Outcomes,
                "/repo",
                []
            );
        }
    }

    private PlanRunExecutor Executor() =>
        new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PlanRunWorkerOptions { LeaseSeconds = 30, WatchSeconds = 1 }),
            TimeProvider.System,
            NullLogger<PlanRunExecutor>.Instance
        );

    private async Task<Guid> ApprovedRunAsync(decimal budget = 50m)
    {
        var (status, body, _) = await _c.PostAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs",
            new
            {
                source = "content",
                planId = "910-chain",
                content = ChainPlan,
                budgetUsd = budget,
                maxRuns = 50,
            }
        );
        Assert.Equal(HttpStatusCode.Created, status);
        var id = body.GetProperty("run").GetProperty("id").GetGuid();
        var hash = body.GetProperty("dag").GetProperty("hash").GetString();
        var approve = await _c.PostAsync(
            Bob,
            $"/api/projects/{_project}/plan-runs/{id}/approve",
            new { expectedHash = hash }
        );
        Assert.Equal(HttpStatusCode.OK, approve.Status);
        return id;
    }

    private async Task<T> InDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantA);
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<PlanRun> RunAsync(Guid id) =>
        InDbAsync(db => db.PlanRuns.AsNoTracking().SingleAsync(r => r.Id == id));

    private Task<List<PackageRun>> PackagesAsync(Guid id) =>
        InDbAsync(db =>
            db.PackageRuns.AsNoTracking()
                .Where(p => p.PlanRunId == id)
                .OrderBy(p => p.PackageId)
                .ToListAsync()
        );

    [Fact]
    public async Task Runs_in_dependency_order_records_progress_and_completes()
    {
        var id = await ApprovedRunAsync();
        var executed = new ConcurrentQueue<string>();
        var claimed = await Executor()
            .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default);

        Assert.True(claimed);
        Assert.Equal(new[] { "910-01", "910-02", "910-03" }, executed.ToArray());
        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.Completed, run.State);
        Assert.Null(run.LeaseOwner);
        Assert.All(
            await PackagesAsync(id),
            p =>
            {
                Assert.Equal(PackageRunState.Accepted, p.State);
                Assert.True(p.Merged);
                Assert.Equal(1, p.Attempts);
            }
        );
        var kinds = (
            await InDbAsync(db =>
                db.PlanRunEvents.OrderBy(e => e.Sequence).Select(e => e.Kind).ToListAsync()
            )
        );
        Assert.Equal("plan.created", kinds[0]);
        Assert.Contains("plan.started", kinds);
        Assert.Equal(3, kinds.Count(k => k == "package.started"));
        Assert.Equal(3, kinds.Count(k => k == "package.finished"));
        Assert.Equal("plan.completed", kinds[^1]);
    }

    [Fact]
    public async Task Restart_after_a_crash_resumes_without_rerunning_accepted_packages()
    {
        var id = await ApprovedRunAsync();
        // Dựng trạng thái "Worker chết": A đã Accepted và hợp nhất; B đang Running; lease đã hết hạn.
        await InDbAsync(async db =>
        {
            var run = await db.PlanRuns.SingleAsync(r => r.Id == id);
            run.Start(run.ApprovedSnapshotHash!, DateTime.UtcNow);
            run.TryAcquireLease(
                "dead-worker",
                TimeSpan.FromSeconds(1),
                DateTime.UtcNow.AddMinutes(-5)
            );
            var rows = await db
                .PackageRuns.Where(p => p.PlanRunId == id)
                .OrderBy(p => p.PackageId)
                .ToListAsync();
            rows[0].Start("T1", null, "b", DateTime.UtcNow);
            rows[0]
                .Finish(
                    PackageRunState.Accepted,
                    null,
                    "{\"repoPath\":\"/repo\"}",
                    null,
                    0m,
                    DateTime.UtcNow
                );
            rows[0].MarkMerged();
            rows[1].Start("T1", null, "b", DateTime.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });

        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(executed), default)
        );

        Assert.Equal(new[] { "910-02", "910-03" }, executed.ToArray());
        var rows = await PackagesAsync(id);
        Assert.All(rows, p => Assert.Equal(PackageRunState.Accepted, p.State));
        Assert.Equal(2, rows[1].Attempts); // lần chạy dở trước khi chết và lần chạy lại
        Assert.Equal(1, rows[0].Attempts); // package xong trước đó không chạy lại
        Assert.Equal(PlanRunState.Completed, (await RunAsync(id)).State);
        Assert.Contains(
            await InDbAsync(db => db.PlanRunEvents.Select(e => e.Kind).ToListAsync()),
            k => k == "package.recovered"
        );
    }

    [Fact]
    public async Task A_changed_snapshot_hash_refuses_to_run()
    {
        var id = await ApprovedRunAsync();
        await InDbAsync(async db =>
        {
            var run = await db.PlanRuns.SingleAsync(r => r.Id == id);
            db.Entry(run).Property(nameof(PlanRun.ApprovedSnapshotHash)).CurrentValue = new string(
                'a',
                64
            );
            await db.SaveChangesAsync();
            return 0;
        });
        var executed = new ConcurrentQueue<string>();
        var claimed = await Executor()
            .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default);

        Assert.False(claimed);
        Assert.Empty(executed);
        Assert.Equal(PlanRunState.Failed, (await RunAsync(id)).State);
    }

    [Fact]
    public async Task Exhausted_budget_pauses_before_starting_any_package()
    {
        var id = await ApprovedRunAsync(budget: 0.000001m);
        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default)
        );

        Assert.Empty(executed);
        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.Paused, run.State);
        Assert.Equal("BudgetExhausted", run.PauseReason);
        Assert.All(await PackagesAsync(id), p => Assert.Equal(PackageRunState.Pending, p.State));
        Assert.Null(run.LeaseOwner);
    }

    [Fact]
    public async Task Two_workers_never_run_the_same_plan_run()
    {
        var id = await ApprovedRunAsync();
        var executed = new ConcurrentQueue<string>();
        var release = new TaskCompletionSource();
        var engine = new SchedulerEngine(
            executed,
            async (_, ct) => await release.Task.WaitAsync(ct)
        );
        var first = Executor().ExecuteAsync(TenantA, id, "w1", _ => engine, default);
        await Task.Delay(300);
        var second = await Executor()
            .ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(executed), default);
        Assert.False(second);

        release.SetResult();
        Assert.True(await first);
        Assert.Equal(new[] { "910-01", "910-02", "910-03" }, executed.ToArray());
    }

    [Fact]
    public async Task Cancelling_from_outside_stops_the_running_package_and_cancels_the_rest()
    {
        var id = await ApprovedRunAsync();
        var executed = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource();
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
        await InDbAsync(async db =>
        {
            var run = await db.PlanRuns.SingleAsync(r => r.Id == id);
            run.Cancel(DateTime.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });

        Assert.True(await running.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(PlanRunState.Cancelled, (await RunAsync(id)).State);
        Assert.All(await PackagesAsync(id), p => Assert.Equal(PackageRunState.Cancelled, p.State));
        Assert.Equal(new[] { "910-01" }, executed.ToArray());
    }

    // ---------- Phase 10: tiến độ, SSE, thông báo

    private async Task<(HttpStatusCode Status, string Body)> SseAsync(
        string subject,
        Guid id,
        long? lastEventId = null
    )
    {
        using var http = _factory.CreateClient();
        using var req = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/projects/{_project}/plan-runs/{id}/events"
        );
        req.Headers.Add("X-Api-Key", KeyOf(subject));
        if (lastEventId is not null)
            req.Headers.Add("Last-Event-ID", lastEventId.Value.ToString());
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var body = await res.Content.ReadAsStringAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return (res.StatusCode, body);
    }

    private static List<(long Id, string Event)> Parse(string sse) =>
        sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(b => b.Contains("\nevent: ") || b.StartsWith("id: "))
            .Select(b =>
            {
                var lines = b.Split('\n');
                return (
                    long.Parse(lines.Single(l => l.StartsWith("id: "))[4..]),
                    lines.Single(l => l.StartsWith("event: "))[7..]
                );
            })
            .ToList();

    [Fact]
    public async Task Sse_streams_the_full_ordered_history_and_reconnects_without_loss_or_duplicates()
    {
        var id = await ApprovedRunAsync();
        await Executor().ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(new()), default);

        var (status, all) = await SseAsync(Alice, id);
        Assert.Equal(HttpStatusCode.OK, status);
        var events = Parse(all);
        Assert.Equal(
            Enumerable.Range(1, events.Count).Select(i => (long)i),
            events.Select(e => e.Id)
        );
        Assert.Equal("plan.created", events[0].Event);
        Assert.Equal("plan.completed", events[^1].Event);

        var (_, tail) = await SseAsync(Alice, id, lastEventId: 3);
        var resumed = Parse(tail);
        Assert.Equal(events.Skip(3), resumed);
        Assert.Empty(resumed.Select(e => e.Id).Intersect(new long[] { 1, 2, 3 }));

        // Sự kiện chỉ chứa trạng thái và con số: không đường dẫn repo, không văn bản mã hay log.
        Assert.DoesNotContain("/repo", all);
        Assert.DoesNotContain("diff --git", all);
    }

    [Fact]
    public async Task Sse_respects_tenant_and_role_isolation()
    {
        var id = await ApprovedRunAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await SseAsync(Mallory, id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SseAsync(Dave, id)).Status);
        await _c.AddMemberAsync(Alice, _project, Carol, "Viewer");
        await Executor().ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(new()), default);
        Assert.Equal(HttpStatusCode.OK, (await SseAsync(Carol, id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SseAsync(Alice, Guid.NewGuid())).Status);
    }

    private sealed class RecordingOutbox
        : Hrm.Application.Abstractions.Notifications.INotificationOutbox
    {
        public List<(
            Hrm.Domain.Notifications.NotificationEventType Type,
            string Correlation,
            Guid Work
        )> Sent { get; } = [];

        public Task EnqueueAsync(
            Hrm.Domain.Notifications.NotificationEventType type,
            Hrm.Domain.Tasks.WorkRequest request,
            string correlationId,
            CancellationToken ct
        )
        {
            Sent.Add((type, correlationId, request.Id));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Notifications_use_a_deterministic_correlation_id_per_run_and_kind()
    {
        var id = await ApprovedRunAsync();
        var outbox = new RecordingOutbox();
        await InDbAsync(async db =>
        {
            var run = await db.PlanRuns.AsNoTracking().SingleAsync(r => r.Id == id);
            for (var i = 0; i < 2; i++)
                await PlanRunNotifier.NotifyAsync(
                    db,
                    outbox,
                    run,
                    Hrm.Domain.Notifications.NotificationEventType.WorkRequestCompleted,
                    "completed",
                    default
                );
            return 0;
        });

        Assert.Equal(2, outbox.Sent.Count);
        Assert.Single(outbox.Sent.Select(s => s.Correlation).Distinct());
        Assert.Equal($"planrun-{id:N}-completed", outbox.Sent[0].Correlation);
        Assert.Equal(id, outbox.Sent[0].Work); // neo = PlanRun.Id
        Assert.Equal(1, await InDbAsync(db => db.WorkRequests.CountAsync(w => w.Id == id)));
    }
}
