using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Retention;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Retention;

/// <summary>
/// DB InMemory dùng chung giữa các DbContext của một test + đồng hồ do test điều khiển. Dữ liệu được tạo "bây giờ"
/// (thời gian thật) rồi đồng hồ của bộ dọn được đẩy tiến, nên không cần sửa mốc thời gian của thực thể.
/// </summary>
internal sealed class RetentionTestRig
{
    public string DbName { get; } = Guid.NewGuid().ToString();

    /// <summary>Thời điểm "dữ liệu được tạo".</summary>
    public DateTime Created { get; } = DateTime.UtcNow;

    public ManualTimeProvider Time { get; }

    public RetentionTestRig()
    {
        Time = new ManualTimeProvider(new DateTimeOffset(Created, TimeSpan.Zero));
    }

    public AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(DbName).Options);

    public RetentionCleaner NewCleaner(
        RetentionOptions? options = null,
        IEnumerable<IRetentionTarget>? targets = null,
        AppDbContext? db = null
    ) =>
        new(
            db ?? NewDb(),
            Options.Create(options ?? new RetentionOptions { BatchPauseMilliseconds = 0 }),
            targets ?? Array.Empty<IRetentionTarget>(),
            Time
        );

    public void AdvanceDays(double days) => Time.Advance(TimeSpan.FromDays(days));

    /// <param name="ageDays">
    /// Lùi mốc thời gian của request/run về trước <see cref="Created"/> chừng đó ngày (thực thể luôn được tạo với giờ thật,
    /// nên muốn dựng dữ liệu "cũ hơn" dữ liệu khác trong cùng một test thì phải lùi mốc, không thể chỉ đẩy đồng hồ).
    /// </param>
    public async Task<WorkRequest> AddRequestAsync(
        WorkRequestStatus status,
        int runs = 1,
        Guid? tenantId = null,
        bool withRoutingLog = false,
        double ageDays = 0
    )
    {
        await using var db = NewDb();
        var w = tenantId is { } t
            ? new WorkRequest(
                Guid.NewGuid(),
                t,
                Guid.NewGuid(),
                "title",
                "mô tả có thông tin riêng",
                null,
                null,
                null
            )
            : new WorkRequest(Guid.NewGuid(), "title", "mô tả có thông tin riêng");

        switch (status)
        {
            case WorkRequestStatus.Queued:
                break;
            case WorkRequestStatus.Running:
                w.MarkRunning();
                break;
            case WorkRequestStatus.Completed:
                w.MarkRunning();
                w.MarkCompleted("tóm tắt kết quả");
                break;
            case WorkRequestStatus.Failed:
                w.MarkRunning();
                w.MarkFailed("lý do thất bại");
                break;
            case WorkRequestStatus.Cancelling:
                w.MarkRunning();
                w.RequestCancel();
                break;
            case WorkRequestStatus.Cancelled:
                w.RequestCancel();
                break;
        }

        db.WorkRequests.Add(w);
        if (ageDays > 0)
        {
            var past = Created.AddDays(-ageDays);
            db.Entry(w).Property(x => x.CreatedUtc).CurrentValue = past;
            db.Entry(w).Property(x => x.UpdatedUtc).CurrentValue = past;
        }

        for (var i = 0; i < runs; i++)
        {
            var run = AgentRun.Start(
                w.Id,
                "claude",
                "sonnet",
                "T2",
                $"WP-{i}",
                "Rule",
                tenantId: tenantId
            );
            if (status == WorkRequestStatus.Failed)
                run.Fail("lỗi chi tiết có token sk-abcdefghijklmnopqrst", "{\"ok\":false}");
            else if (status is WorkRequestStatus.Completed or WorkRequestStatus.Cancelled)
                run.Complete("{\"summary\":\"x\"}");
            // Queued/Running/Cancelling: run giữ trạng thái Running.
            db.AgentRuns.Add(run);
            if (ageDays > 0)
            {
                var past = Created.AddDays(-ageDays);
                db.Entry(run).Property(x => x.StartedUtc).CurrentValue = past;
                if (run.EndedUtc is not null)
                    db.Entry(run).Property(x => x.EndedUtc).CurrentValue = past;
            }

            if (withRoutingLog)
                db.RoutingDecisionLogs.Add(
                    RoutingDecisionLog.Start(
                        w.Id,
                        run.Id,
                        0,
                        "T2",
                        "Rule",
                        "claude",
                        "sonnet",
                        new[] { "rule" },
                        5
                    )
                );
        }

        await db.SaveChangesAsync();
        return w;
    }

    public async Task<WorkRequest?> LoadRequestAsync(Guid id)
    {
        await using var db = NewDb();
        return await db.WorkRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
    }

    public async Task<List<AgentRun>> LoadRunsAsync(Guid requestId)
    {
        await using var db = NewDb();
        return await db
            .AgentRuns.AsNoTracking()
            .Where(r => r.WorkRequestId == requestId)
            .OrderBy(r => r.PackageId)
            .ToListAsync();
    }

    public async Task<int> CountAsync()
    {
        await using var db = NewDb();
        return await db.WorkRequests.CountAsync()
            + await db.AgentRuns.CountAsync()
            + await db.RoutingDecisionLogs.CountAsync();
    }
}
