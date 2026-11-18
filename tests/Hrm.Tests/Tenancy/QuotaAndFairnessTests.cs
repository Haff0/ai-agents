using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Tenancy;

/// <summary>Plan 015 phase 5: hạn mức, giới hạn đồng thời và công bằng giữa tenant.</summary>
public class QuotaAndFairnessTests
{
    private sealed class Clock : TimeProvider
    {
        // 15:30 UTC của hôm nay: các request tạo trong test (CreatedUtc = giờ thật) luôn rơi vào "ngày hiện tại" của đồng hồ giả.
        public DateTimeOffset Now { get; set; } =
            new(DateTime.UtcNow.Date.AddHours(15.5), TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Một "tiến trình" (API/Worker): context + DbContext + repo dùng chung một DB in-memory.</summary>
    private sealed class Node
    {
        public AmbientTenantContext Ctx { get; } = new();
        public AppDbContext Db { get; }
        public WorkRepository Repo { get; }
        public WorkRequestQueries Queries { get; }
        public ProjectRepository Projects { get; }
        public ProjectSettingsService Settings { get; }
        public ProjectPolicyProvider Policies { get; }

        public Node(string dbName, TenancyOptions options)
        {
            Db = TenancyPersistenceTests.NewDb(dbName, Ctx);
            Repo = new WorkRepository(Db);
            Queries = new WorkRequestQueries(Db);
            Projects = new ProjectRepository(
                Db,
                Ctx,
                new TenantProvisioner(Db, new TenantProvisioningCache())
            );
            Settings = new ProjectSettingsService(Options.Create(options));
            Policies = new ProjectPolicyProvider(Projects, Settings);
        }

        public ProjectQuota Quota(TenancyOptions options, TimeProvider? time = null) =>
            new(Queries, Settings, Options.Create(options), time);

        public RunAdmission Admission(TenancyOptions options, TimeProvider? time = null) =>
            new(Queries, Policies, Options.Create(options), time);
    }

    private static async Task<(Node Node, Project Project)> NodeWithProjectAsync(
        string dbName,
        TenancyOptions options,
        Guid tenant,
        ProjectSettings? settings = null,
        string name = "p"
    )
    {
        var node = new Node(dbName, options);
        node.Ctx.SetTenant(tenant, "owner");
        var project = Project.Create(
            Guid.NewGuid(),
            tenant,
            name,
            settingsJson: settings is null ? null : ProjectSettingsCodec.Serialize(settings)
        );
        await node.Projects.AddAsync(project, null, default); // đồng thời tạo tenant + project mặc định
        return (node, project);
    }

    private static async Task<WorkRequest> AddAsync(
        Node node,
        Guid tenant,
        Guid project,
        WorkRequestStatus target = WorkRequestStatus.Queued
    )
    {
        var w = new WorkRequest(Guid.NewGuid(), tenant, project, "t", "d", null, null, null);
        if (target == WorkRequestStatus.Running)
            w.MarkRunning();
        await node.Repo.AddAsync(w, default);
        return w;
    }

    // ---- Hạn mức lúc nhận request ----
    [Fact]
    public async Task DailyLimit_BlocksFurtherRequests_WithRetryAfterUntilMidnight()
    {
        var options = new TenancyOptions();
        var tenant = Guid.NewGuid();
        var (node, project) = await NodeWithProjectAsync(
            Guid.NewGuid().ToString(),
            options,
            tenant,
            new ProjectSettings { Quota = new QuotaSettings { MaxRequestsPerDay = 2 } }
        );
        var clock = new Clock();
        var quota = node.Quota(options, clock);

        await quota.EnsureCanCreateAsync(project, default);
        await AddAsync(node, tenant, project.Id);
        await quota.EnsureCanCreateAsync(project, default);
        await AddAsync(node, tenant, project.Id);

        var ex = await Assert.ThrowsAsync<QuotaExceededException>(() =>
            quota.EnsureCanCreateAsync(project, default)
        );
        Assert.Equal(TimeSpan.FromHours(8.5), ex.RetryAfter); // 15:30 → 00:00 hôm sau
        Assert.Contains("per day", ex.Message);

        // Qua ngày mới: đếm lại từ 0 (các request cũ có CreatedUtc là "bây giờ" thực, nên dời đồng hồ về tương lai).
        clock.Now = DateTimeOffset.UtcNow.AddDays(2);
        await quota.EnsureCanCreateAsync(project, default);
    }

    [Fact]
    public async Task QueueLimits_ProjectAndTenant()
    {
        var options = new TenancyOptions { Limits = { MaxQueuedPerTenant = 3 } };
        var tenant = Guid.NewGuid();
        var (node, limited) = await NodeWithProjectAsync(
            Guid.NewGuid().ToString(),
            options,
            tenant,
            new ProjectSettings { Quota = new QuotaSettings { MaxQueuedRequests = 1 } },
            "limited"
        );
        var other = Project.Create(Guid.NewGuid(), tenant, "other");
        await node.Projects.AddAsync(other, null, default);
        var quota = node.Quota(options);

        await quota.EnsureCanCreateAsync(limited, default);
        await AddAsync(node, tenant, limited.Id);
        await Assert.ThrowsAsync<QuotaExceededException>(() =>
            quota.EnsureCanCreateAsync(limited, default)
        );
        await Assert.ThrowsAsync<QuotaExceededException>(() =>
            quota.EnsureCanQueueAsync(limited, default)
        );

        // Project khác vẫn còn chỗ, tới khi tenant chạm trần 3 request chờ.
        await quota.EnsureCanCreateAsync(other, default);
        await AddAsync(node, tenant, other.Id);
        await AddAsync(node, tenant, other.Id);
        var ex = await Assert.ThrowsAsync<QuotaExceededException>(() =>
            quota.EnsureCanCreateAsync(other, default)
        );
        Assert.Contains("tenant", ex.Message);
    }

    [Fact]
    public async Task OtherTenantsUsageNeverCountsAgainstMyQuota()
    {
        var options = new TenancyOptions
        {
            Limits = { MaxQueuedPerTenant = 1, MaxRequestsPerDayPerProject = 1 },
        };
        var db = Guid.NewGuid().ToString();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        var (nodeA, projectA) = await NodeWithProjectAsync(db, options, tenantA);
        var (nodeB, projectB) = await NodeWithProjectAsync(db, options, tenantB);

        await AddAsync(nodeA, tenantA, projectA.Id);
        await Assert.ThrowsAsync<QuotaExceededException>(() =>
            nodeA.Quota(options).EnsureCanCreateAsync(projectA, default)
        );
        await nodeB.Quota(options).EnsureCanCreateAsync(projectB, default); // B không bị A ảnh hưởng
    }

    // ---- Giới hạn run đồng thời ----
    [Fact]
    public async Task Admission_EnforcesProjectAndTenantConcurrency_AndIgnoresStaleRuns()
    {
        var options = new TenancyOptions
        {
            Limits = { MaxConcurrentRunsPerTenant = 3, StaleRunMinutes = 60 },
        };
        var tenant = Guid.NewGuid();
        var (node, p1) = await NodeWithProjectAsync(
            Guid.NewGuid().ToString(),
            options,
            tenant,
            new ProjectSettings { Quota = new QuotaSettings { MaxConcurrentRuns = 1 } },
            "p1"
        );
        var p2 = Project.Create(Guid.NewGuid(), tenant, "p2");
        await node.Projects.AddAsync(p2, null, default);
        var admission = node.Admission(options);

        var first = await AddAsync(node, tenant, p1.Id);
        Assert.True((await admission.TryAdmitAsync(first, default)).Admitted);
        var running1 = await AddAsync(node, tenant, p1.Id, WorkRequestStatus.Running);

        // p1 đã đủ 1 run đồng thời.
        var second = await AddAsync(node, tenant, p1.Id);
        var denied = await admission.TryAdmitAsync(second, default);
        Assert.False(denied.Admitted);
        Assert.Contains("project concurrency", denied.Reason);

        // p2 không giới hạn riêng nhưng tenant tối đa 3.
        await AddAsync(node, tenant, p2.Id, WorkRequestStatus.Running);
        await AddAsync(node, tenant, p2.Id, WorkRequestStatus.Running);
        var third = await AddAsync(node, tenant, p2.Id);
        var tenantDenied = await admission.TryAdmitAsync(third, default);
        Assert.False(tenantDenied.Admitted);
        Assert.Contains("tenant concurrency", tenantDenied.Reason);

        // Run "Running" quá lâu (worker chết) thôi giữ chỗ.
        var future = new Clock { Now = DateTimeOffset.UtcNow.AddHours(3) };
        Assert.True((await node.Admission(options, future).TryAdmitAsync(third, default)).Admitted);
        Assert.NotNull(running1);
    }

    [Fact]
    public async Task RunHandler_DoesNotRunOrChangeStatus_WhenNotAdmitted()
    {
        var options = new TenancyOptions();
        var tenant = Guid.NewGuid();
        var (node, project) = await NodeWithProjectAsync(
            Guid.NewGuid().ToString(),
            options,
            tenant,
            new ProjectSettings { Quota = new QuotaSettings { MaxConcurrentRuns = 1 } }
        );
        await AddAsync(node, tenant, project.Id, WorkRequestStatus.Running);
        var waiting = await AddAsync(node, tenant, project.Id);

        var executed = false;
        var handler = new RunWorkRequestHandler(
            node.Repo,
            new RunCancellationRegistry(),
            admission: node.Admission(options)
        );
        var status = await handler.HandleAsync(
            waiting.Id,
            (_, _) =>
            {
                executed = true;
                return Task.CompletedTask;
            },
            CancellationToken.None
        );

        Assert.Equal(WorkRequestStatus.Queued, status);
        Assert.False(executed);
        Assert.Equal(
            WorkRequestStatus.Queued,
            (await node.Repo.GetAsync(waiting.Id, default))!.Status
        );
    }

    [Fact]
    public async Task CorruptProjectSettings_AreNotDeferredForever()
    {
        var options = new TenancyOptions();
        var tenant = Guid.NewGuid();
        var node = new Node(Guid.NewGuid().ToString(), options);
        node.Ctx.SetTenant(tenant, "owner");
        var broken = Project.Create(Guid.NewGuid(), tenant, "broken", settingsJson: "{ nope");
        await node.Projects.AddAsync(broken, null, default);
        var w = await AddAsync(node, tenant, broken.Id);

        // Admit để executor kết thúc request với lý do cấu hình hỏng thay vì hoãn mãi.
        Assert.True((await node.Admission(options).TryAdmitAsync(w, default)).Admitted);
    }

    // ---- Công bằng giữa tenant (mô phỏng vòng lặp của Worker) ----
    private sealed record SimResult(
        Dictionary<Guid, int> StartTick,
        Dictionary<Guid, int> FinishTick,
        Dictionary<Guid, int> MaxConcurrent,
        Dictionary<Guid, Guid> Owner,
        int Ticks
    )
    {
        public IEnumerable<int> StartsOf(Guid tenant) =>
            StartTick.Where(kv => Owner[kv.Key] == tenant).Select(kv => kv.Value);

        public IEnumerable<int> FinishesOf(Guid tenant) =>
            FinishTick.Where(kv => Owner[kv.Key] == tenant).Select(kv => kv.Value);
    }

    /// <summary>
    /// Mô phỏng đúng vòng lặp consumer: nhặt message đầu hàng đợi, dựng context tenant, hỏi RunWorkRequestHandler
    /// (có admission thật); chưa tới lượt → đưa xuống cuối hàng đợi. Mỗi run kéo dài <paramref name="runTicks"/> tick.
    /// </summary>
    private static async Task<SimResult> SimulateAsync(
        TenancyOptions options,
        Guid tenantA,
        Guid tenantB,
        int countA,
        int countB,
        int slots,
        int runTicks
    )
    {
        var dbName = Guid.NewGuid().ToString();
        var queue = new List<(Guid Tenant, Guid Id)>();
        var owner = new Dictionary<Guid, Guid>();
        foreach (var (tenant, count) in new[] { (tenantA, countA), (tenantB, countB) })
        {
            var (node, project) = await NodeWithProjectAsync(dbName, options, tenant, name: "main");
            for (var i = 0; i < count; i++)
            {
                var id = (await AddAsync(node, tenant, project.Id)).Id;
                queue.Add((tenant, id));
                owner[id] = tenant;
            }
        }
        // Hàng đợi FIFO: toàn bộ request của A đến trước B (kịch bản "một tenant gửi dồn").

        var gates = new Dictionary<Guid, TaskCompletionSource>();
        var tasks = new Dictionary<Guid, Task<WorkRequestStatus?>>();
        var startTick = new Dictionary<Guid, int>();
        var finishTick = new Dictionary<Guid, int>();
        var maxConcurrent = new Dictionary<Guid, int> { [tenantA] = 0, [tenantB] = 0 };

        var tick = 0;
        while ((queue.Count > 0 || gates.Count > 0) && tick < 500)
        {
            // 1. kết thúc các run đã đủ thời lượng
            foreach (var id in gates.Keys.ToList())
            {
                if (tick - startTick[id] < runTicks)
                    continue;
                gates[id].SetResult();
                await tasks[id];
                gates.Remove(id);
                finishTick[id] = tick;
            }

            // 2. Worker nhặt message (mỗi message tối đa một lần/tick)
            var polls = queue.Count;
            for (var i = 0; i < polls && gates.Count < slots; i++)
            {
                var (tenant, id) = queue[0];
                queue.RemoveAt(0);

                var node = new Node(dbName, options);
                node.Ctx.UseMessageTenant(tenant);
                var gate = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                var started = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                var handler = new RunWorkRequestHandler(
                    node.Repo,
                    new RunCancellationRegistry(),
                    admission: node.Admission(options)
                );
                var task = handler.HandleAsync(
                    id,
                    async (_, _) =>
                    {
                        started.TrySetResult();
                        await gate.Task;
                    },
                    CancellationToken.None
                );

                await Task.WhenAny(task, started.Task);
                if (started.Task.IsCompleted)
                {
                    gates[id] = gate;
                    tasks[id] = task;
                    startTick[id] = tick;
                }
                else
                {
                    Assert.Equal(WorkRequestStatus.Queued, await task);
                    queue.Add((tenant, id)); // hoãn: xuống cuối hàng đợi
                }
            }

            foreach (var t in new[] { tenantA, tenantB })
                maxConcurrent[t] = Math.Max(maxConcurrent[t], gates.Keys.Count(g => owner[g] == t));

            tick++;
        }

        Assert.True(tick < 500, "simulation did not converge");
        return new SimResult(startTick, finishTick, maxConcurrent, owner, tick);
    }

    [Fact]
    public async Task OneTenantFloodingTheQueue_DoesNotStarveAnother()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var options = new TenancyOptions { Limits = { MaxConcurrentRunsPerTenant = 2 } };

        var sim = await SimulateAsync(options, a, b, countA: 12, countB: 3, slots: 4, runTicks: 2);

        Assert.True(
            sim.MaxConcurrent[a] <= 2,
            $"tenant A chạy tối đa {sim.MaxConcurrent[a]} đồng thời"
        );
        Assert.True(sim.MaxConcurrent[b] <= 2);
        Assert.Equal(15, sim.FinishTick.Count);
    }

    [Fact]
    public async Task Fairness_BStartsImmediately_AndFinishesBeforeFloodingTenantDrains()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var fair = new TenancyOptions { Limits = { MaxConcurrentRunsPerTenant = 2 } };
        var unfair = new TenancyOptions(); // không giới hạn: FIFO thuần, A chiếm hết slot

        var withCaps = await SimulateAsync(
            fair,
            a,
            b,
            countA: 12,
            countB: 3,
            slots: 4,
            runTicks: 2
        );
        var withoutCaps = await SimulateAsync(
            unfair,
            a,
            b,
            countA: 12,
            countB: 3,
            slots: 4,
            runTicks: 2
        );

        var bFirstStart = withCaps.StartsOf(b).Min();
        var bLastFinish = withCaps.FinishesOf(b).Max();
        var aLastFinish = withCaps.FinishesOf(a).Max();
        Assert.Equal(0, bFirstStart); // B bắt đầu ngay tick đầu dù nằm sau 12 request của A
        Assert.True(
            bLastFinish < aLastFinish,
            $"B xong ở tick {bLastFinish}, A xả hết ở tick {aLastFinish}"
        );

        // Đối chứng: không có hạn mức thì B phải chờ A chiếm hết slot trước.
        var unfairFirstStart = withoutCaps.StartsOf(b).Min();
        Assert.True(
            unfairFirstStart > bFirstStart,
            $"đối chứng: B bắt đầu ở tick {unfairFirstStart}"
        );
    }

    // ---- DeferPolicy ----
    [Fact]
    public void DeferPolicy_BacksOffExponentiallyWithCap()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), DeferPolicy.DelayFor(1));
        Assert.Equal(TimeSpan.FromSeconds(4), DeferPolicy.DelayFor(2));
        Assert.Equal(TimeSpan.FromSeconds(8), DeferPolicy.DelayFor(3));
        Assert.Equal(TimeSpan.FromSeconds(30), DeferPolicy.DelayFor(10));
        Assert.Equal(TimeSpan.FromSeconds(30), DeferPolicy.DelayFor(10_000));
        Assert.Equal(
            TimeSpan.Zero,
            DeferPolicy.DelayFor(5, baseDelaySeconds: 0, maxDelaySeconds: 0)
        );
    }

    [Fact]
    public void DeferPolicy_ReadsCountFromHeaders()
    {
        Assert.Equal(0, DeferPolicy.CountOf(null));
        Assert.Equal(0, DeferPolicy.CountOf(new Dictionary<string, object?>()));
        Assert.Equal(
            3,
            DeferPolicy.CountOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = 3 })
        );
        Assert.Equal(
            4,
            DeferPolicy.CountOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = 4L })
        );
        Assert.Equal(
            5,
            DeferPolicy.CountOf(
                new Dictionary<string, object?>
                {
                    [DeferPolicy.DeferHeader] = System.Text.Encoding.UTF8.GetBytes("5"),
                }
            )
        );
        Assert.Equal(
            0,
            DeferPolicy.CountOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = "x" })
        );
        // Hoãn và thử lại là hai bộ đếm độc lập.
        Assert.Equal(
            0,
            RetryPolicy.AttemptOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = 7 })
        );
    }
}
