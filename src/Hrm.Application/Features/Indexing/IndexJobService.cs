using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Contracts.Events;
using Hrm.Domain.Indexing;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Indexing;

/// <param name="RepoUrl">URL repo (sẽ được chuẩn hoá, bỏ thông tin đăng nhập).</param>
/// <param name="Full">true = lập lại toàn bộ, bỏ qua commit đã lập chỉ mục trước đó.</param>
public sealed record EnqueueIndexCommand(
    Guid TenantId,
    Guid ProjectId,
    string RepoUrl,
    string Branch,
    bool Full = false
);

/// <summary>
/// Tạo job lập chỉ mục và xếp sự kiện vào Outbox cùng một transaction (như WorkRequest): job đã ghi thì chắc chắn có sự kiện.
/// Đã có job Queued/Running cho cùng repo+nhánh thì trả về chính job đó thay vì tạo trùng (gọi lại API là an toàn).
/// </summary>
public sealed class IndexJobService
{
    private readonly IIndexJobRepository _jobs;
    private readonly IEventOutbox _outbox;
    private readonly IndexingOptions _options;

    public IndexJobService(
        IIndexJobRepository jobs,
        IEventOutbox outbox,
        IOptions<IndexingOptions> options
    )
    {
        _jobs = jobs;
        _outbox = outbox;
        _options = options.Value;
    }

    /// <returns>Job (mới hoặc đang chạy) và <c>true</c> nếu là job mới được tạo.</returns>
    public async Task<(CodeIndexJob Job, bool Created)> EnqueueAsync(
        EnqueueIndexCommand command,
        string correlationId,
        CancellationToken ct
    )
    {
        var repoUrl = IndexNaming.NormalizeRepoUrl(command.RepoUrl);
        var repoKey = IndexNaming.RepoKey(repoUrl);
        var branch = command.Branch.Trim();

        var active = await _jobs.FindActiveAsync(command.ProjectId, repoKey, branch, ct);
        if (active is not null)
        {
            // Job Running mà không còn cập nhật (Worker chết) không được chặn mãi việc xếp job mới.
            var staleBefore =
                DateTime.UtcNow - TimeSpan.FromMinutes(Math.Max(1, _options.StaleJobMinutes));
            if (active.Status != CodeIndexJobStatus.Running || active.UpdatedUtc >= staleBefore)
                return (active, false);

            active.Fail("Abandoned: the worker stopped updating this job.");
            await _jobs.UpdateAsync(active, ct);
        }

        var job = CodeIndexJob.Create(
            command.TenantId,
            command.ProjectId,
            repoUrl,
            repoKey,
            branch,
            IndexNaming.Collection(repoUrl, branch, command.TenantId, command.ProjectId),
            command.Full
        );

        // Outbox: sự kiện được lưu cùng transaction với job ở lần SaveChanges của AddAsync.
        _outbox.Enqueue(
            new IndexJobRequestedEvent(
                EventId: Guid.NewGuid(),
                OccurredUtc: DateTime.UtcNow,
                CorrelationId: correlationId,
                JobId: job.Id,
                TenantId: command.TenantId,
                ProjectId: command.ProjectId
            )
        );
        await _jobs.AddAsync(job, ct);

        return (job, true);
    }
}
