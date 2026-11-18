using System.Text.Json;
using System.Threading.Channels;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Notifications;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Chạy bền vững một PlanRun đã duyệt (plan 055 phase 9). Mọi trạng thái nằm ở DB: lease có hết hạn để chỉ một Worker chạy,
/// kiểm lại hash snapshot đã duyệt, kiểm ngân sách trước mỗi package, tiếp tục từ <see cref="PackageRun"/> chưa xong và
/// không bao giờ chạy lại package đã Accepted. Chạy thật nằm sau <see cref="IPlanRunEngine"/>.
/// </summary>
public sealed class PlanRunExecutor(
    IServiceScopeFactory scopes,
    IOptions<PlanRunWorkerOptions> options,
    TimeProvider time,
    ILogger<PlanRunExecutor> logger
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Claim(
        Guid ProjectId,
        string PlanId,
        string BaseBranch,
        string? RepoUrl,
        IReadOnlyList<WorkPackage> Packages,
        Dictionary<string, PackageOutcome> Initial,
        Dictionary<string, string> Merged,
        int RemainingRuns,
        decimal PerPackageMax,
        Guid AnchorId,
        Dictionary<string, string> RepoUrls,
        Dictionary<string, string?> Aliases
    );

    /// <returns>true nếu Worker này đã giành được PlanRun và xử lý nó; false nếu không có gì để làm hoặc Worker khác đang giữ.</returns>
    public async Task<bool> ExecuteAsync(
        Guid tenantId,
        Guid runId,
        string owner,
        Func<IServiceProvider, IPlanRunEngine> engineFactory,
        CancellationToken stopping
    )
    {
        var lease = TimeSpan.FromSeconds(Math.Clamp(options.Value.LeaseSeconds, 5, 3600));
        if (
            await ResumeIntegrationAsync(tenantId, runId, owner, lease, stopping)
                .ConfigureAwait(false) is
            { } resumed
        )
            return resumed;
        var claim = await ClaimAsync(tenantId, runId, owner, lease, stopping).ConfigureAwait(false);
        if (claim is null)
            return false;

        using var engineCts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var events = Channel.CreateUnbounded<PackageSchedulerEvent>();
        var byId = claim.Packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var pump = PumpAsync(tenantId, runId, events.Reader, byId);
        var lost = false;
        var watcher = WatchAsync(
            tenantId,
            runId,
            owner,
            lease,
            engineCts,
            () => lost = true,
            stopping
        );

        PlanRunEngineResult? result = null;
        Exception? failure = null;
        try
        {
            using var scope = CreateScope(tenantId);
            var hooks = new PlanRunHooks(
                runId,
                claim.Initial,
                claim.Merged,
                (package, token) => PauseGateAsync(tenantId, runId, claim.PerPackageMax, token),
                e => events.Writer.TryWrite(e),
                claim.ProjectId,
                claim.RepoUrls,
                claim.Aliases
            );
            // Đa repo: kiểm quyền ghi từng repo TRƯỚC khi chạy package nào; thiếu quyền thì dừng rõ ràng, không chạy dở.
            if (
                await DeniedRepoAsync(scope.ServiceProvider, tenantId, claim, stopping)
                    .ConfigureAwait(false) is
                { } denied
            )
                result = new PlanRunEngineResult(
                    DispatchStatus.Paused,
                    "RepoAccessDenied:" + denied,
                    [],
                    null,
                    []
                );
            else
                result = await engineFactory(scope.ServiceProvider)
                    .RunAsync(
                        new PlanRunEngineInput(
                            tenantId,
                            claim.ProjectId,
                            runId,
                            claim.PlanId,
                            claim.BaseBranch,
                            claim.RepoUrl,
                            claim.Packages,
                            hooks,
                            claim.RemainingRuns
                        ),
                        engineCts.Token
                    )
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Dừng do pause/cancel/mất lease/tắt Worker: phần kết thúc bên dưới quyết định trạng thái.
        }
        catch (Exception ex)
        {
            failure = ex;
            logger.LogError(ex, "PlanRun {Run} gặp lỗi không lường trước", runId);
        }
        finally
        {
            events.Writer.TryComplete();
            await pump.ConfigureAwait(false);
            engineCts.Cancel();
            await watcher.ConfigureAwait(false);
        }

        await FinishAsync(
                tenantId,
                runId,
                owner,
                result,
                failure,
                lost,
                stopping.IsCancellationRequested
            )
            .ConfigureAwait(false);
        return true;
    }

    // ---------- giành quyền chạy

    private async Task<Claim?> ClaimAsync(
        Guid tenantId,
        Guid runId,
        string owner,
        TimeSpan lease,
        CancellationToken ct
    )
    {
        using var scope = CreateScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db
            .PlanRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            .ConfigureAwait(false);
        if (run is null || run.State is not (PlanRunState.Approved or PlanRunState.Running))
            return null;

        var now = time.GetUtcNow().UtcDateTime;
        if (!run.TryAcquireLease(owner, lease, now))
            return null;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null; // Worker khác giành trước
        }

        var dag = await db
            .PlanRunDags.AsNoTracking()
            .FirstOrDefaultAsync(d => d.PlanRunId == runId && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        var intact =
            dag is not null
            && PlanRunDag.ComputeHash(dag.PackagesJson) == dag.Hash
            && run.ApprovedSnapshotHash == dag.Hash;
        if (!intact)
        {
            run.Fail("The approved DAG snapshot no longer matches; refusing to run.", now);
            await PlanRunEventWriter
                .AddAsync(
                    db,
                    run,
                    "plan.failed",
                    null,
                    new { reason = "snapshot-mismatch" },
                    now,
                    ct
                )
                .ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return null;
        }

        var packages = PlanDagJson.Deserialize(dag!.PackagesJson);
        var rows = await db
            .PackageRuns.Where(p => p.PlanRunId == runId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        foreach (var p in packages.Where(p => rows.All(r => r.PackageId != p.Id)))
        {
            var created = PackageRun.Create(run.TenantId, run.Id, p.Id, now);
            db.PackageRuns.Add(created);
            rows.Add(created);
        }

        if (run.State == PlanRunState.Approved)
        {
            run.Start(dag.Hash, now);
            await PlanRunEventWriter
                .AddAsync(db, run, "plan.started", null, new { dagVersion = dag.Version }, now, ct)
                .ConfigureAwait(false);
        }
        else
        {
            await PlanRunEventWriter
                .AddAsync(db, run, "plan.resumed", null, new { owner }, now, ct)
                .ConfigureAwait(false);
        }

        var initial = new Dictionary<string, PackageOutcome>(StringComparer.Ordinal);
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.State == PackageRunState.Running)
            {
                // Worker trước chết khi package đang chạy: đưa về hàng chờ (workspace cũ do janitor dọn).
                row.Requeue();
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "package.recovered",
                        row.PackageId,
                        new { attempts = row.Attempts },
                        now,
                        ct
                    )
                    .ConfigureAwait(false);
            }

            if (row.State == PackageRunState.Pending)
                continue;
            var status = row.State switch
            {
                PackageRunState.Accepted or PackageRunState.Skipped =>
                    PackageOutcomeStatus.Accepted,
                PackageRunState.Rejected => PackageOutcomeStatus.Rejected,
                PackageRunState.Failed => PackageOutcomeStatus.Failed,
                PackageRunState.Blocked => PackageOutcomeStatus.Blocked,
                _ => PackageOutcomeStatus.Cancelled,
            };
            initial[row.PackageId] = new PackageOutcome(
                row.PackageId,
                status,
                row.State == PackageRunState.Accepted
                    ? null
                    : $"Kết quả đã ghi trước đó: {row.State}.",
                null,
                row.Tier,
                row.Attempts,
                row.BranchName
            );
            if (row.State == PackageRunState.Accepted && row.Merged && RepoPathOf(row) is { } path)
                merged[row.PackageId] = path;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var project = await db
            .Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == run.ProjectId, ct)
            .ConfigureAwait(false);
        var estimate =
            dag.EstimateJson.Length > 2
                ? JsonSerializer.Deserialize<PlanEstimateDto>(dag.EstimateJson, Json)
                : null;
        var used = rows.Sum(r => r.Attempts);
        return new Claim(
            run.ProjectId,
            run.PlanId,
            run.BaseBranch,
            project?.RepoUrl,
            packages,
            initial,
            merged,
            Math.Max(1, run.MaxRuns - used),
            estimate is null || packages.Count == 0 ? 0m : estimate.CostMax / packages.Count,
            run.AnchorWorkRequestId,
            PlanRunMapping
                .ReposOf(run.ReposJson)
                ?.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(),
            packages.ToDictionary(p => p.Id, p => p.RepoAlias, StringComparer.Ordinal)
        );
    }

    private const int MaxPullRequestAttempts = 5;

    /// <summary>Cách lấy host Git cho một repo: alias rỗng = repo chính của project.</summary>
    internal delegate IGitHost? HostResolver(string alias, string repoUrl);

    /// <summary>
    /// Run đang ở Integrating: mở đúng MỘT PR cho mỗi repo có package đã hợp nhất rồi Complete. Lỗi host Git không làm hỏng run
    /// ngay: giữ Integrating để thử lại (PR đã mở được nhớ trong <see cref="PlanRun.PullRequestsJson"/> nên không mở trùng),
    /// quá <see cref="MaxPullRequestAttempts"/> lần thì Failed.
    /// </summary>
    /// <returns>true nếu run đã Completed.</returns>
    private static async Task<bool> CompleteWithPullRequestAsync(
        AppDbContext db,
        HostResolver hosts,
        PlanRun run,
        List<PackageRun> rows,
        string? repoUrl,
        string? fallbackRepoPath,
        DateTime now
    )
    {
        var dag = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion)
            .ConfigureAwait(false);
        var aliasOf = PlanDagJson
            .Deserialize(dag.PackagesJson)
            .ToDictionary(p => p.Id, p => p.RepoAlias ?? "", StringComparer.Ordinal);
        var repos = PlanRunMapping.ReposOf(run.ReposJson) ?? new Dictionary<string, string>();
        var opened = new Dictionary<string, string>(
            PlanRunMapping.ReposOf(run.PullRequestsJson) ?? new Dictionary<string, string>(),
            StringComparer.Ordinal
        );

        // Repo chính trước, rồi các repo khác theo thứ tự package đầu tiên của chúng.
        var targets = rows.Where(r => r.Merged)
            .GroupBy(r => aliasOf.GetValueOrDefault(r.PackageId, ""))
            .OrderBy(g => g.Key == "" ? 0 : 1)
            .ThenBy(g => g.Min(r => r.PackageId), StringComparer.Ordinal)
            .Select(g =>
                (
                    Alias: g.Key,
                    Url: g.Key == "" ? repoUrl : repos.GetValueOrDefault(g.Key),
                    Path: g.Select(RepoPathOf).FirstOrDefault(p => p is not null)
                        ?? (g.Key == "" ? fallbackRepoPath : null)
                )
            )
            .ToList();

        if (
            targets.Count == 0
            || targets.All(t => string.IsNullOrWhiteSpace(t.Url) || t.Path is null)
        )
        {
            run.Complete(null, now);
            await PlanRunEventWriter
                .AddAsync(
                    db,
                    run,
                    "plan.pr.skipped",
                    null,
                    new { reason = "no-repository" },
                    now,
                    default
                )
                .ConfigureAwait(false);
            await PlanRunEventWriter
                .AddAsync(
                    db,
                    run,
                    "plan.completed",
                    null,
                    new { packages = rows.Count, pullRequest = false },
                    now,
                    default
                )
                .ConfigureAwait(false);
            return true;
        }

        try
        {
            foreach (var target in targets.Where(t => !opened.ContainsKey(t.Alias)))
            {
                if (string.IsNullOrWhiteSpace(target.Url) || target.Path is null)
                    throw new InvalidOperationException(
                        "The repository of a package is not available."
                    );
                var host =
                    hosts(target.Alias, target.Url)
                    ?? throw new InvalidOperationException("No Git host for the repository.");
                var order = targets
                    .Select(t => (t.Alias, Url: opened.GetValueOrDefault(t.Alias)))
                    .ToList();
                var pr = await PlanRunPullRequest
                    .PublishAsync(
                        host,
                        run,
                        rows,
                        run.DagVersion,
                        target.Url,
                        target.Path,
                        target.Alias,
                        order,
                        default
                    )
                    .ConfigureAwait(false);
                opened[target.Alias] = pr.Url;
                run.SetPullRequests(System.Text.Json.JsonSerializer.Serialize(opened), now);
                if (run.PullRequestUrl is null)
                    run.SetPullRequest(pr.Url, now);
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "plan.pr.opened",
                        null,
                        new { alias = target.Alias, number = pr.Number },
                        now,
                        default
                    )
                    .ConfigureAwait(false);
            }

            run.Complete(null, now);
            await PlanRunEventWriter
                .AddAsync(
                    db,
                    run,
                    "plan.completed",
                    null,
                    new
                    {
                        packages = rows.Count,
                        pullRequest = true,
                        pullRequests = opened.Count,
                    },
                    now,
                    default
                )
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failures =
                await db
                    .PlanRunEvents.CountAsync(e =>
                        e.PlanRunId == run.Id && e.Kind == "plan.pr.failed"
                    )
                    .ConfigureAwait(false) + 1;
            await PlanRunEventWriter
                .AddAsync(db, run, "plan.pr.failed", null, new { attempt = failures }, now, default)
                .ConfigureAwait(false);
            if (failures >= MaxPullRequestAttempts)
            {
                run.Fail("The pull request could not be opened.", now);
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "plan.failed",
                        null,
                        new { reason = "pull-request-failed" },
                        now,
                        default
                    )
                    .ConfigureAwait(false);
            }
            else
            {
                run.MarkAttempt(now);
                run.ReleaseLease();
            }
            return false;
        }
    }

    /// <summary>Worker khởi động lại khi run đang Integrating (đã build/test xong, chưa mở PR): chỉ làm nốt bước PR.</summary>
    private async Task<bool?> ResumeIntegrationAsync(
        Guid tenantId,
        Guid runId,
        string owner,
        TimeSpan lease,
        CancellationToken ct
    )
    {
        using var scope = CreateScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db
            .PlanRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            .ConfigureAwait(false);
        if (run is null || run.State != PlanRunState.Integrating)
            return null;
        var now = time.GetUtcNow().UtcDateTime;
        if (!run.TryAcquireLease(owner, lease, now))
            return false;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        var rows = await db
            .PackageRuns.Where(p => p.PlanRunId == runId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var repoUrl = await db
            .Projects.AsNoTracking()
            .Where(p => p.Id == run.ProjectId)
            .Select(p => p.RepoUrl)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        var completed = await CompleteWithPullRequestAsync(
                db,
                ResolverFor(scope.ServiceProvider, tenantId, run.ProjectId),
                run,
                rows,
                repoUrl,
                null,
                now
            )
            .ConfigureAwait(false);
        if (completed)
        {
            PlanRunMetrics.Transition("Completed");
            PlanRunMetrics.Finished("Completed", run.CostUsd, now - run.CreatedUtc);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (completed)
            await PlanRunNotifier
                .NotifyAsync(
                    db,
                    scope.ServiceProvider.GetService<INotificationOutbox>(),
                    run,
                    NotificationEventType.WorkRequestCompleted,
                    "completed",
                    ct
                )
                .ConfigureAwait(false);
        return true;
    }

    private static string? RepoPathOf(PackageRun row)
    {
        if (row.ResultJson is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(row.ResultJson);
            return doc.RootElement.TryGetProperty("repoPath", out var p) ? p.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---------- cổng ngân sách

    private async Task<string?> PauseGateAsync(
        Guid tenantId,
        Guid runId,
        decimal perPackageMax,
        CancellationToken ct
    )
    {
        using var scope = CreateScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db
            .PlanRuns.AsNoTracking()
            .FirstAsync(r => r.Id == runId, ct)
            .ConfigureAwait(false);
        var spent = Math.Max(
            run.CostUsd,
            await LedgerAsync(db, run.AnchorWorkRequestId, ct).ConfigureAwait(false)
        );
        return spent + perPackageMax > run.BudgetUsd ? "BudgetExhausted" : null;
    }

    private static async Task<decimal> LedgerAsync(
        AppDbContext db,
        Guid anchor,
        CancellationToken ct
    ) =>
        await db
            .AgentRuns.AsNoTracking()
            .Where(a => a.WorkRequestId == anchor)
            .SumAsync(a => a.CostUsd ?? 0m, ct)
            .ConfigureAwait(false);

    // ---------- tiến độ

    private async Task PumpAsync(
        Guid tenantId,
        Guid runId,
        ChannelReader<PackageSchedulerEvent> reader,
        Dictionary<string, WorkPackage> packages
    )
    {
        await foreach (var e in reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                using var scope = CreateScope(tenantId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var run = await db
                    .PlanRuns.AsNoTracking()
                    .FirstAsync(r => r.Id == runId)
                    .ConfigureAwait(false);
                var row = await db
                    .PackageRuns.FirstOrDefaultAsync(p =>
                        p.PlanRunId == runId && p.PackageId == e.PackageId
                    )
                    .ConfigureAwait(false);
                if (row is null)
                    continue;
                var now = time.GetUtcNow().UtcDateTime;
                packages.TryGetValue(e.PackageId, out var package);
                if (e.Kind == PackageSchedulerEventKind.Started)
                {
                    if (
                        row.State
                        is PackageRunState.Pending
                            or PackageRunState.Rejected
                            or PackageRunState.Failed
                            or PackageRunState.Blocked
                    )
                        row.Start(package?.Tier, package?.Cli, package?.Branch, now);
                    await PlanRunEventWriter
                        .AddAsync(
                            db,
                            run,
                            "package.started",
                            e.PackageId,
                            new { attempt = row.Attempts, tier = row.Tier },
                            now,
                            default
                        )
                        .ConfigureAwait(false);
                }
                else if (e.Outcome is { } outcome)
                {
                    ApplyOutcome(row, outcome, now);
                    await PlanRunEventWriter
                        .AddAsync(
                            db,
                            run,
                            "package.finished",
                            e.PackageId,
                            new
                            {
                                status = outcome.Status.ToString(),
                                runs = outcome.Runs,
                                tier = outcome.Tier,
                            },
                            now,
                            default
                        )
                        .ConfigureAwait(false);
                }

                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Không ghi được tiến độ package {Package} của PlanRun {Run}",
                    e.PackageId,
                    runId
                );
            }
        }
    }

    private static void ApplyOutcome(PackageRun row, PackageOutcome outcome, DateTime now)
    {
        var state = outcome.Status switch
        {
            PackageOutcomeStatus.Accepted => PackageRunState.Accepted,
            PackageOutcomeStatus.Rejected => PackageRunState.Rejected,
            PackageOutcomeStatus.Failed => PackageRunState.Failed,
            PackageOutcomeStatus.Blocked => PackageRunState.Blocked,
            _ => PackageRunState.Cancelled,
        };
        var review =
            $"rounds={outcome.ReviewRounds};rejections={outcome.Rejections};escalations={outcome.Escalations}";
        var result = JsonSerializer.Serialize(
            new
            {
                repoPath = outcome.Status == PackageOutcomeStatus.Accepted
                    ? outcome.RepoPath
                    : null,
                branch = outcome.Branch,
                runs = outcome.Runs,
                tier = outcome.Tier,
                reason = outcome.Reason is null
                    ? null
                    : SecretRedactor.Truncate(SecretRedactor.Redact(outcome.Reason), 300),
            },
            Json
        );
        PlanRunMetrics.PackageFinished(state.ToString());
        if (row.State == PackageRunState.Running)
            row.Finish(state, null, result, review, 0m, now);
        else if (row.State == PackageRunState.Pending && state != PackageRunState.Accepted)
            row.Resolve(state, review, now);
        else
            return;
        if (state == PackageRunState.Accepted)
            row.MarkMerged();
    }

    // ---------- giám sát: gia hạn lease, nhận pause/cancel, đồng bộ chi phí

    private Task WatchAsync(
        Guid tenantId,
        Guid runId,
        string owner,
        TimeSpan lease,
        CancellationTokenSource engineCts,
        Action markLost,
        CancellationToken stopping
    ) =>
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(
                TimeSpan.FromSeconds(Math.Clamp(options.Value.WatchSeconds, 1, 60))
            );
            try
            {
                while (await timer.WaitForNextTickAsync(engineCts.Token).ConfigureAwait(false))
                {
                    try
                    {
                        using var scope = CreateScope(tenantId);
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        var run = await db
                            .PlanRuns.FirstAsync(r => r.Id == runId)
                            .ConfigureAwait(false);
                        var now = time.GetUtcNow().UtcDateTime;
                        if (run.State != PlanRunState.Running)
                        {
                            engineCts.Cancel(); // người dùng pause/cancel
                            return;
                        }

                        if (!run.TryAcquireLease(owner, lease, now))
                        {
                            markLost();
                            engineCts.Cancel();
                            return;
                        }

                        run.SyncCost(
                            await LedgerAsync(db, run.AnchorWorkRequestId, default)
                                .ConfigureAwait(false),
                            now
                        );
                        await db.SaveChangesAsync().ConfigureAwait(false);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // API vừa đổi PlanRun; vòng sau đọc lại.
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Giám sát PlanRun {Run} lỗi tạm thời", runId);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

    // ---------- kết thúc

    private async Task FinishAsync(
        Guid tenantId,
        Guid runId,
        string owner,
        PlanRunEngineResult? result,
        Exception? failure,
        bool leaseLost,
        bool shuttingDown
    )
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var scope = CreateScope(tenantId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var run = await db.PlanRuns.FirstAsync(r => r.Id == runId).ConfigureAwait(false);
                var now = time.GetUtcNow().UtcDateTime;
                var rows = await db
                    .PackageRuns.Where(p => p.PlanRunId == runId)
                    .ToListAsync()
                    .ConfigureAwait(false);
                var externalState = run.State;
                var stoppedFromOutside = externalState != PlanRunState.Running;

                foreach (var outcome in result?.Outcomes ?? [])
                    if (rows.FirstOrDefault(r => r.PackageId == outcome.PackageId) is { } row)
                    {
                        // Bị dừng từ ngoài (pause/tắt Worker): package chưa chạy xong quay về hàng chờ để chạy lại sau.
                        if (
                            outcome.Status == PackageOutcomeStatus.Cancelled
                            && externalState != PlanRunState.Cancelled
                        )
                            continue;
                        ApplyOutcome(row, outcome, now);
                    }

                foreach (var row in rows.Where(r => r.State == PackageRunState.Running))
                    if (externalState == PlanRunState.Cancelled)
                        row.Cancel(now);
                    else
                        row.Requeue();
                if (externalState == PlanRunState.Cancelled)
                    foreach (var row in rows.Where(r => r.State == PackageRunState.Pending))
                        row.Cancel(now);
                // Package bị huỷ chỉ vì lượt chạy bị dừng (pause, tắt Worker, mất lease) quay về hàng chờ để chạy lại sau.
                if (
                    externalState != PlanRunState.Cancelled
                    && (stoppedFromOutside || leaseLost || shuttingDown)
                )
                    foreach (var row in rows.Where(r => r.State == PackageRunState.Cancelled))
                        row.Requeue();

                run.SyncCost(
                    await LedgerAsync(db, run.AnchorWorkRequestId, default).ConfigureAwait(false),
                    now
                );

                if (leaseLost || shuttingDown || (stoppedFromOutside && result is null))
                {
                    if (run.LeaseHeldBy(owner, now) || run.LeaseOwner == owner)
                        run.ReleaseLease();
                }
                else if (run.State == PlanRunState.Running)
                    await TransitionAsync(
                            db,
                            ResolverFor(scope.ServiceProvider, tenantId, run.ProjectId),
                            await db
                                .Projects.AsNoTracking()
                                .Where(p => p.Id == run.ProjectId)
                                .Select(p => p.RepoUrl)
                                .FirstOrDefaultAsync()
                                .ConfigureAwait(false),
                            scope.ServiceProvider.GetService<INotificationOutbox>(),
                            scope.ServiceProvider.GetService<PlanReplanner>(),
                            options.Value,
                            scope
                                .ServiceProvider.GetService<IOptions<DispatchOptions>>()
                                ?.Value.EffectiveMaxRunsPerPackage
                                ?? 3,
                            run,
                            result,
                            failure,
                            rows,
                            now
                        )
                        .ConfigureAwait(false);
                else if (!run.IsTerminal)
                    run.ReleaseLease();
                else
                    run.ReleaseLease();

                await db.SaveChangesAsync().ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Có người đổi PlanRun cùng lúc: đọc lại và áp dụng lại.
            }
        }

        logger.LogError(
            "Không chốt được trạng thái PlanRun {Run} sau nhiều lần thử; lease sẽ hết hạn.",
            runId
        );
    }

    private static async Task TransitionAsync(
        AppDbContext db,
        HostResolver hosts,
        string? repoUrl,
        INotificationOutbox? outbox,
        PlanReplanner? replanner,
        PlanRunWorkerOptions worker,
        int attemptCap,
        PlanRun run,
        PlanRunEngineResult? result,
        Exception? failure,
        List<PackageRun> rows,
        DateTime now
    )
    {
        if (failure is not null || result is null)
        {
            run.Pause("EngineError", now);
            run.ReleaseLease();
            PlanRunMetrics.Transition("Paused");
            await PlanRunEventWriter
                .AddAsync(
                    db,
                    run,
                    "plan.paused",
                    null,
                    new { reason = "EngineError" },
                    now,
                    default
                )
                .ConfigureAwait(false);
            return;
        }

        var notify = (Type: NotificationEventType.WorkRequestCompleted, Kind: "");
        switch (result.Status)
        {
            case DispatchStatus.Completed:
                run.BeginIntegration(now);
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "plan.integrating",
                        null,
                        new { packages = rows.Count },
                        now,
                        default
                    )
                    .ConfigureAwait(false);
                if (
                    await CompleteWithPullRequestAsync(
                            db,
                            hosts,
                            run,
                            rows,
                            repoUrl,
                            result.IntegrationRepoPath,
                            now
                        )
                        .ConfigureAwait(false)
                )
                    notify = (NotificationEventType.WorkRequestCompleted, "completed");
                else if (run.State == PlanRunState.Failed)
                    notify = (NotificationEventType.WorkRequestFailed, "failed");
                break;
            case DispatchStatus.VerificationFailed:
                run.Fail("Build/test failed on the integration branch.", now);
                notify = (NotificationEventType.WorkRequestFailed, "failed");
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "plan.failed",
                        null,
                        new { reason = "verification-failed" },
                        now,
                        default
                    )
                    .ConfigureAwait(false);
                break;
            case DispatchStatus.InvalidPlan:
                run.Fail("The DAG was rejected by the dispatcher.", now);
                notify = (NotificationEventType.WorkRequestFailed, "failed");
                await PlanRunEventWriter
                    .AddAsync(
                        db,
                        run,
                        "plan.failed",
                        null,
                        new { reason = "invalid-plan" },
                        now,
                        default
                    )
                    .ConfigureAwait(false);
                break;
            default:
                var reason =
                    result.Status == DispatchStatus.Paused
                        ? result.PausedReason ?? "Paused"
                        : "PackagesBlocked:"
                            + string.Join(
                                ",",
                                rows.Where(r =>
                                        r.State
                                            is PackageRunState.Rejected
                                                or PackageRunState.Failed
                                                or PackageRunState.Blocked
                                    )
                                    .Select(r => r.PackageId)
                            );
                run.Pause(reason, now);
                run.ReleaseLease();
                notify = (
                    reason == "BudgetExhausted"
                        ? NotificationEventType.BudgetExceeded
                        : NotificationEventType.ApprovalRequired,
                    "paused"
                );
                await PlanRunEventWriter
                    .AddAsync(db, run, "plan.paused", null, new { reason }, now, default)
                    .ConfigureAwait(false);
                // Package hết lượt thử mà vẫn bị chặn: đề xuất DAG chia lại (cần người duyệt), không tự chạy tiếp.
                if (
                    worker.AutoReplan
                    && replanner is not null
                    && reason.StartsWith("PackagesBlocked", StringComparison.Ordinal)
                    && rows.Any(r =>
                        r.Attempts >= attemptCap
                        && r.State
                            is PackageRunState.Failed
                                or PackageRunState.Rejected
                                or PackageRunState.Blocked
                    )
                    && (
                        await replanner
                            .ProposeAsync(run, rows, automatic: true, default)
                            .ConfigureAwait(false)
                    ).Ok
                )
                    notify = (NotificationEventType.ApprovalRequired, "replan");
                break;
        }

        PlanRunMetrics.Transition(run.State.ToString());
        if (run.IsTerminal)
            PlanRunMetrics.Finished(run.State.ToString(), run.CostUsd, now - run.CreatedUtc);
        if (notify.Kind.Length > 0)
            await PlanRunNotifier
                .NotifyAsync(db, outbox, run, notify.Type, notify.Kind, default)
                .ConfigureAwait(false);
    }

    /// <returns>alias của repo đầu tiên không ghi được; null nếu mọi repo dùng tới đều truy cập được.</returns>
    private static async Task<string?> DeniedRepoAsync(
        IServiceProvider sp,
        Guid tenantId,
        Claim claim,
        CancellationToken ct
    )
    {
        var used = claim
            .Aliases.Values.Where(a => a is not null)
            .Distinct()
            .OrderBy(a => a, StringComparer.Ordinal);
        foreach (var alias in used)
        {
            if (!claim.RepoUrls.TryGetValue(alias!, out var url))
                return alias; // alias không còn trong khai báo của PlanRun
            try
            {
                var host =
                    sp.GetService<IMultiRepoAccess>()?.Host(tenantId, claim.ProjectId, url)
                    ?? throw new InvalidOperationException("No Git host for the repository.");
                await host.EnsureRepositoryAccessAsync(url, write: true, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return alias;
            }
        }
        return null;
    }

    private static HostResolver ResolverFor(IServiceProvider sp, Guid tenantId, Guid projectId) =>
        (alias, url) =>
            alias == ""
                ? sp.GetService<IGitHost>()
                : sp.GetService<IMultiRepoAccess>()?.Host(tenantId, projectId, url);

    private IServiceScope CreateScope(Guid tenantId)
    {
        var scope = scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenantId, "planrun-worker");
        return scope;
    }
}
