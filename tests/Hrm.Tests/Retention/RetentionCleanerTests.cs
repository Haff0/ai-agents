using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Retention;

// Cùng collection với mọi test gọi bộ dọn: khoá một-instance-thắng của provider InMemory là static theo tiến trình.
[Collection("Retention")]
public class RetentionCleanerTests
{
    [Fact]
    public async Task ScheduledOpenPullRequestMetadataSurvivesHardDeleteUntilClosure_ContentStillPurges()
    {
        var rig = new RetentionTestRig();
        var work = new Hrm.Domain.Tasks.WorkRequest(
            Guid.NewGuid(),
            "Maintenance",
            "private task description"
        );
        var schedule = new Hrm.Domain.Schedules.Schedule(
            Guid.NewGuid(),
            work.TenantId,
            work.ProjectId,
            rig.Created
        );
        schedule.Configure(
            "Maintenance",
            "* * * * *",
            "UTC",
            "Task",
            "https://github.com/example/repository",
            "main",
            true,
            2,
            10,
            rig.Created.AddMinutes(1),
            rig.Created
        );
        work.AttachSchedule(
            schedule,
            new Hrm.Domain.Schedules.ScheduleRun(schedule, "key", "cron", rig.Created, rig.Created)
        );
        work.MarkRunning();
        work.MarkCompleted("private summary");
        work.SetPullRequest("https://github.com/example/repository/pull/1", 1, "open");
        await using (var db = rig.NewDb())
        {
            db.WorkRequests.Add(work);
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(181);
        await rig.NewCleaner(Policy(hardDeleteDays: 1)).RunOnceAsync(default);
        rig.AdvanceDays(2);
        var retained = await rig.NewCleaner(Policy(hardDeleteDays: 1)).RunOnceAsync(default);
        Assert.Equal(0, retained.RequestsDeleted);
        var row = (await rig.LoadRequestAsync(work.Id))!;
        Assert.Equal("", row.Description);
        Assert.NotNull(row.PullRequestUrl);
        Assert.NotNull(row.PurgedAt);
        await using (var db = rig.NewDb())
        {
            var closed = (await db.WorkRequests.SingleAsync());
            closed.UpdatePullRequestState("closed");
            await db.SaveChangesAsync();
        }
        Assert.Equal(
            1,
            (await rig.NewCleaner(Policy(hardDeleteDays: 1)).RunOnceAsync(default)).RequestsDeleted
        );
        Assert.Null(await rig.LoadRequestAsync(work.Id));
    }

    private static RetentionOptions Policy(
        int runLogDays = 30,
        int requestDays = 180,
        int hardDeleteDays = 0,
        bool dryRun = false,
        int batch = 200
    ) =>
        new()
        {
            RunLogDays = runLogDays,
            CompletedRequestDays = requestDays,
            HardDeleteDays = hardDeleteDays,
            DryRun = dryRun,
            BatchSize = batch,
            BatchPauseMilliseconds = 0,
        };

    // ---- Nội dung AgentRun ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Log_run_qua_han_bi_xoa_noi_dung_con_moi_thi_giu()
    {
        var rig = new RetentionTestRig();
        var old = await rig.AddRequestAsync(WorkRequestStatus.Completed, ageDays: 35);
        var fresh = await rig.AddRequestAsync(WorkRequestStatus.Completed, ageDays: 15); // RunLogDays = 30

        var report = await rig.NewCleaner(Policy()).RunOnceAsync(default);

        Assert.Equal(RetentionRunState.Completed, report.State);
        Assert.Equal(1, report.RunContentsPurged);
        var oldRun = Assert.Single(await rig.LoadRunsAsync(old.Id));
        Assert.NotNull(oldRun.PurgedAt);
        Assert.Null(oldRun.ResultJson);
        var freshRun = Assert.Single(await rig.LoadRunsAsync(fresh.Id));
        Assert.Null(freshRun.PurgedAt);
        Assert.NotNull(freshRun.ResultJson);
    }

    [Fact]
    public async Task Xoa_noi_dung_run_nhung_giu_nguyen_metadata_cho_bao_cao_chi_phi()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Failed);
        var before = Assert.Single(await rig.LoadRunsAsync(w.Id));
        rig.AdvanceDays(31);

        await rig.NewCleaner(Policy()).RunOnceAsync(default);

        var after = Assert.Single(await rig.LoadRunsAsync(w.Id));
        Assert.Null(after.ResultJson);
        Assert.Null(after.ErrorMessage);
        Assert.Equal(
            (
                before.Id,
                before.Cli,
                before.Model,
                before.Tier,
                before.PackageId,
                before.RoutingSource
            ),
            (after.Id, after.Cli, after.Model, after.Tier, after.PackageId, after.RoutingSource)
        );
        Assert.Equal(
            (
                before.Status,
                before.StartedUtc,
                before.EndedUtc,
                before.TenantId,
                before.WorkRequestId
            ),
            (after.Status, after.StartedUtc, after.EndedUtc, after.TenantId, after.WorkRequestId)
        );
    }

    [Theory]
    [InlineData(WorkRequestStatus.Queued)]
    [InlineData(WorkRequestStatus.Running)]
    [InlineData(WorkRequestStatus.Cancelling)]
    public async Task Request_dang_Queued_Running_Cancelling_khong_bi_dung_toi_du_qua_han_bao_lau(
        WorkRequestStatus status
    )
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(status);
        // Một run cũ đã kết thúc của chính request đang chạy lại (retry) cũng phải còn nguyên.
        await using (var db = rig.NewDb())
        {
            var finished = Hrm.Domain.Tasks.AgentRun.Start(w.Id, "claude", "sonnet", "T2");
            finished.Complete("{\"old\":true}");
            db.AgentRuns.Add(finished);
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(3000); // rất lâu
        var options = Policy(runLogDays: 1, requestDays: 1, hardDeleteDays: 1);

        var report = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Equal(0, report.TotalAffected);
        var loaded = await rig.LoadRequestAsync(w.Id);
        Assert.NotNull(loaded);
        Assert.Null(loaded!.PurgedAt);
        Assert.Equal("mô tả có thông tin riêng", loaded.Description);
        Assert.All(await rig.LoadRunsAsync(w.Id), r => Assert.Null(r.PurgedAt));
    }

    [Fact]
    public async Task Run_dang_Running_khong_bao_gio_bi_xoa_noi_dung_ke_ca_khi_request_da_ket_thuc()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed, runs: 0);
        await using (var db = rig.NewDb())
        {
            db.AgentRuns.Add(Hrm.Domain.Tasks.AgentRun.Start(w.Id, "claude", "sonnet", "T2")); // mồ côi còn Running
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(400);

        var report = await rig.NewCleaner(Policy()).RunOnceAsync(default);

        Assert.Equal(0, report.RunContentsPurged);
        Assert.Null(Assert.Single(await rig.LoadRunsAsync(w.Id)).PurgedAt);
    }

    // ---- Nội dung WorkRequest -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkRequestStatus.Completed)]
    [InlineData(WorkRequestStatus.Failed)]
    [InlineData(WorkRequestStatus.Cancelled)]
    public async Task Request_o_trang_thai_cuoi_qua_han_bi_xoa_noi_dung_giu_metadata(
        WorkRequestStatus status
    )
    {
        var rig = new RetentionTestRig();
        var before = await rig.AddRequestAsync(status);
        rig.AdvanceDays(181);

        var report = await rig.NewCleaner(Policy()).RunOnceAsync(default);

        Assert.Equal(1, report.RequestContentsPurged);
        var after = (await rig.LoadRequestAsync(before.Id))!;
        Assert.NotNull(after.PurgedAt);
        Assert.Equal(string.Empty, after.Description);
        Assert.Null(after.Summary);
        Assert.Equal(
            ("title", status, before.TenantId, before.ProjectId),
            (after.Title, after.Status, after.TenantId, after.ProjectId)
        );
        Assert.Equal(before.UpdatedUtc, after.UpdatedUtc); // mốc thời gian nghiệp vụ không bị đụng
        Assert.Equal(before.CreatedUtc, after.CreatedUtc);
    }

    [Fact]
    public async Task Request_chua_toi_han_giu_nguyen()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        rig.AdvanceDays(179);

        var report = await rig.NewCleaner(Policy(runLogDays: 0)).RunOnceAsync(default);

        Assert.Equal(0, report.TotalAffected);
        Assert.Null((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
    }

    [Fact]
    public async Task So_0_la_giu_vinh_vien()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        rig.AdvanceDays(36000);

        var report = await rig.NewCleaner(Policy(runLogDays: 0, requestDays: 0, hardDeleteDays: 0))
            .RunOnceAsync(default);

        Assert.Equal(RetentionRunState.Completed, report.State);
        Assert.Equal(0, report.TotalAffected);
        Assert.Null((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
        Assert.Null(Assert.Single(await rig.LoadRunsAsync(w.Id)).PurgedAt);
    }

    // ---- Idempotent, dry-run, tắt ---------------------------------------------------------------------------------

    [Fact]
    public async Task Chay_lai_la_idempotent_lan_hai_khong_con_gi_de_don()
    {
        var rig = new RetentionTestRig();
        await rig.AddRequestAsync(WorkRequestStatus.Completed, runs: 2);
        await rig.AddRequestAsync(WorkRequestStatus.Failed);
        rig.AdvanceDays(200);
        var options = Policy(hardDeleteDays: 0);

        var first = await rig.NewCleaner(options).RunOnceAsync(default);
        var second = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Equal(3, first.RunContentsPurged);
        Assert.Equal(2, first.RequestContentsPurged);
        Assert.Equal(RetentionRunState.Completed, second.State);
        Assert.Equal(0, second.TotalAffected);
    }

    [Fact]
    public async Task Dry_run_chi_dem_khong_thay_doi_du_lieu()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed, runs: 2);
        rig.AdvanceDays(200);

        var report = await rig.NewCleaner(Policy(dryRun: true)).RunOnceAsync(default);

        Assert.True(report.DryRun);
        Assert.Equal(2, report.RunContentsPurged);
        Assert.Equal(1, report.RequestContentsPurged);
        var after = (await rig.LoadRequestAsync(w.Id))!;
        Assert.Null(after.PurgedAt);
        Assert.Equal("mô tả có thông tin riêng", after.Description);
        Assert.All(
            await rig.LoadRunsAsync(w.Id),
            r =>
            {
                Assert.Null(r.PurgedAt);
                Assert.NotNull(r.ResultJson);
            }
        );
    }

    [Fact]
    public async Task Tat_Enabled_thi_khong_lam_gi()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        rig.AdvanceDays(500);
        var options = Policy();
        options.Enabled = false;

        var report = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Equal(RetentionRunState.Disabled, report.State);
        Assert.Null((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
    }

    [Fact]
    public async Task Cau_hinh_sai_bi_tu_choi_thay_vi_don_theo_gia_tri_vo_nghia()
    {
        var rig = new RetentionTestRig();
        var options = Policy();
        options.RunLogDays = -1;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.NewCleaner(options).RunOnceAsync(default)
        );

        Assert.Contains("RunLogDays", ex.Message);
    }

    // ---- Xoá cứng -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Xoa_cung_chi_khi_da_danh_dau_va_het_thoi_gian_cho_kem_run_va_routing_log()
    {
        var rig = new RetentionTestRig();
        var victim = await rig.AddRequestAsync(
            WorkRequestStatus.Completed,
            runs: 2,
            withRoutingLog: true
        );
        var options = Policy(runLogDays: 30, requestDays: 180, hardDeleteDays: 90);

        // Ngày 181: đánh dấu dọn (PurgedAt = ngày 181), chưa xoá cứng.
        rig.AdvanceDays(181);
        var step1 = await rig.NewCleaner(options).RunOnceAsync(default);
        Assert.Equal(1, step1.RequestContentsPurged);
        Assert.Equal(0, step1.RequestsDeleted);
        Assert.NotNull(await rig.LoadRequestAsync(victim.Id));

        // Ngày 270: mới 89 ngày kể từ PurgedAt, vẫn chưa xoá.
        rig.AdvanceDays(89);
        Assert.Equal(0, (await rig.NewCleaner(options).RunOnceAsync(default)).RequestsDeleted);
        Assert.NotNull(await rig.LoadRequestAsync(victim.Id));

        // Ngày 272: đủ 90 ngày: xoá hẳn cùng run và routing log.
        rig.AdvanceDays(2);
        var step2 = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Equal(1, step2.RequestsDeleted);
        Assert.Equal(2, step2.RunsDeleted);
        Assert.Equal(2, step2.RoutingLogsDeleted);
        Assert.Null(await rig.LoadRequestAsync(victim.Id));
        Assert.Equal(0, await rig.CountAsync());
    }

    [Fact]
    public async Task Hard_delete_0_giu_vo_metadata_vinh_vien()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Failed, withRoutingLog: true);
        rig.AdvanceDays(181);
        var options = Policy(hardDeleteDays: 0);
        await rig.NewCleaner(options).RunOnceAsync(default);

        rig.AdvanceDays(10000);
        var later = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Equal(0, later.RequestsDeleted);
        Assert.NotNull((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
        Assert.Single(await rig.LoadRunsAsync(w.Id));
    }

    [Fact]
    public async Task Xoa_cung_khong_cham_vao_request_khac_chua_toi_han()
    {
        var rig = new RetentionTestRig();
        var old = await rig.AddRequestAsync(WorkRequestStatus.Completed, ageDays: 101);
        var young = await rig.AddRequestAsync(WorkRequestStatus.Completed, ageDays: 41);
        var options = Policy(requestDays: 100, hardDeleteDays: 30);

        await rig.NewCleaner(options).RunOnceAsync(default); // old quá 100 ngày → đánh dấu dọn; young mới 41 ngày
        rig.AdvanceDays(31); // old đã 31 ngày kể từ PurgedAt → xoá cứng; young mới 72 ngày
        var report = await rig.NewCleaner(options).RunOnceAsync(default);

        Assert.Null(await rig.LoadRequestAsync(old.Id));
        var survivor = await rig.LoadRequestAsync(young.Id);
        Assert.NotNull(survivor);
        Assert.Null(survivor!.PurgedAt);
        Assert.Equal("mô tả có thông tin riêng", survivor.Description);
        Assert.Equal(1, report.RequestsDeleted);
    }

    [Fact]
    public async Task Dry_run_dem_ca_so_ban_ghi_se_bi_xoa_cung_khong_xoa_that()
    {
        var rig = new RetentionTestRig();
        await rig.AddRequestAsync(WorkRequestStatus.Completed, runs: 2, withRoutingLog: true);
        rig.AdvanceDays(181);
        await rig.NewCleaner(Policy(hardDeleteDays: 30)).RunOnceAsync(default); // đánh dấu dọn
        rig.AdvanceDays(31);
        var total = await rig.CountAsync();

        var report = await rig.NewCleaner(Policy(hardDeleteDays: 30, dryRun: true))
            .RunOnceAsync(default);

        Assert.True(report.DryRun);
        Assert.Equal(
            (1, 2, 2),
            (report.RequestsDeleted, report.RunsDeleted, report.RoutingLogsDeleted)
        );
        Assert.Equal(total, await rig.CountAsync());
    }

    // ---- Lô, nhiều tenant, một-instance-thắng, kho phụ ------------------------------------------------------------

    [Fact]
    public async Task Xu_ly_theo_lo_nho_het_toan_bo_ung_vien()
    {
        var rig = new RetentionTestRig();
        for (var i = 0; i < 7; i++)
            await rig.AddRequestAsync(WorkRequestStatus.Completed, runs: 2);
        rig.AdvanceDays(181);

        var report = await rig.NewCleaner(Policy(batch: 3)).RunOnceAsync(default);

        Assert.Equal(14, report.RunContentsPurged);
        Assert.Equal(7, report.RequestContentsPurged);
        await using var db = rig.NewDb();
        Assert.Equal(0, await db.AgentRuns.CountAsync(r => r.PurgedAt == null));
        Assert.Equal(0, await db.WorkRequests.CountAsync(r => r.PurgedAt == null));
    }

    [Fact]
    public async Task Don_xuyen_moi_tenant_o_che_do_he_thong()
    {
        var rig = new RetentionTestRig();
        var a = await rig.AddRequestAsync(WorkRequestStatus.Completed, tenantId: Guid.NewGuid());
        var b = await rig.AddRequestAsync(WorkRequestStatus.Completed, tenantId: Guid.NewGuid());
        rig.AdvanceDays(181);

        var report = await rig.NewCleaner(Policy()).RunOnceAsync(default);

        Assert.Equal(2, report.RequestContentsPurged);
        Assert.NotNull((await rig.LoadRequestAsync(a.Id))!.PurgedAt);
        Assert.NotNull((await rig.LoadRequestAsync(b.Id))!.PurgedAt);
    }

    [Fact]
    public async Task Hai_bo_don_cung_luc_chi_mot_cai_chay_cai_kia_bo_qua_luot()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        rig.AdvanceDays(181);
        var blocker = new BlockingTarget();

        var first = rig.NewCleaner(Policy(), new[] { blocker }).RunOnceAsync(default);
        await blocker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var second = await rig.NewCleaner(Policy()).RunOnceAsync(default);
        Assert.Equal(RetentionRunState.LockHeld, second.State);
        Assert.Equal(0, second.TotalAffected);

        blocker.Release.SetResult();
        var firstReport = await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RetentionRunState.Completed, firstReport.State);
        Assert.Equal(1, firstReport.RequestContentsPurged);

        // Khoá đã nhả: lượt sau chạy được (và không còn gì để dọn).
        var third = await rig.NewCleaner(Policy()).RunOnceAsync(default);
        Assert.Equal(RetentionRunState.Completed, third.State);
        Assert.NotNull((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
    }

    [Fact]
    public async Task Kho_phu_nhan_moc_cat_artifact_va_che_do_dry_run()
    {
        var rig = new RetentionTestRig();
        var target = new RecordingTarget(returns: 4);
        var options = Policy(dryRun: true);
        options.ArtifactDays = 10;

        var report = await rig.NewCleaner(options, new[] { target }).RunOnceAsync(default);

        Assert.Equal(4, report.ArtifactsPurged);
        Assert.NotNull(target.Context);
        Assert.True(target.Context!.DryRun);
        Assert.Equal(
            rig.Time.GetUtcNow().UtcDateTime.AddDays(-10),
            target.Context.ArtifactCutoffUtc
        );
    }

    [Fact]
    public async Task Kho_phu_loi_khong_chan_phan_DB_da_xong_va_bao_Interrupted()
    {
        var rig = new RetentionTestRig();
        var w = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        rig.AdvanceDays(181);

        var report = await rig.NewCleaner(Policy(), new IRetentionTarget[] { new ThrowingTarget() })
            .RunOnceAsync(default);

        Assert.Equal(RetentionRunState.Interrupted, report.State);
        Assert.Equal(1, report.RequestContentsPurged);
        Assert.NotNull((await rig.LoadRequestAsync(w.Id))!.PurgedAt);
    }

    private sealed class BlockingTarget : IRetentionTarget
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "blocking";

        public async Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return 0;
        }
    }

    private sealed class RecordingTarget : IRetentionTarget
    {
        private readonly int _returns;

        public RecordingTarget(int returns) => _returns = returns;

        public RetentionContext? Context { get; private set; }
        public string Name => "recording";

        public Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
        {
            Context = context;
            return Task.FromResult(_returns);
        }
    }

    private sealed class ThrowingTarget : IRetentionTarget
    {
        public string Name => "throwing";

        public Task<int> PurgeAsync(RetentionContext context, CancellationToken ct) =>
            throw new IOException("kho artifact lỗi");
    }
}
