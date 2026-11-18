using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

/// <summary>Tính lại mỗi tenant/ngày trong một transaction có khóa trước khi đọc nguồn.</summary>
public sealed class RollupBuilder(
    AppDbContext db,
    ITenantContext tenant,
    IOptions<CostRollupOptions> options,
    IOptions<RetentionOptions> retention,
    TimeProvider time,
    bool allowInMemoryForTests = false
) : ICostRollupBuilder
{
    private const string PostgresProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string InMemoryProvider = "Microsoft.EntityFrameworkCore.InMemory";

    public async Task<CostRollupRangeResult> RebuildRangeAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    )
    {
        Validate(tenantId, fromUtc, toUtc);
        var days = new List<CostRollupDayResult>();
        for (var day = fromUtc; day < toUtc; day = day.AddDays(1))
            days.Add(await RebuildDayCoreAsync(tenantId, day, ct));
        return new(tenantId, fromUtc, toUtc, days);
    }

    public Task<CostRollupDayResult> RebuildDayAsync(
        Guid tenantId,
        DateTime dayUtc,
        CancellationToken ct
    )
    {
        if (dayUtc.Date == DateTime.MaxValue.Date)
            throw new ArgumentException(
                "The UTC day cannot have a representable end.",
                nameof(dayUtc)
            );
        Validate(tenantId, dayUtc, dayUtc.AddDays(1));
        return RebuildDayCoreAsync(tenantId, dayUtc, ct);
    }

    public async Task<int> CleanupAsync(Guid tenantId, CancellationToken ct)
    {
        ValidateTenantAndPolicy(tenantId);
        var cutoff = time.GetUtcNow().UtcDateTime.Date.AddDays(-options.Value.RollupRetentionDays);
        var expired = await db
            .CostRollups.Where(x => x.TenantId == tenantId && x.BucketStartUtc < cutoff)
            .OrderBy(x => x.BucketStartUtc)
            .ThenBy(x => x.ProjectId)
            .ThenBy(x => x.Granularity)
            .Take(options.Value.CleanupBatchSize)
            .ToListAsync(ct);
        var expiredCoverage = await db
            .CostRollupCoverages.Where(x => x.TenantId == tenantId && x.DayUtc < cutoff)
            .OrderBy(x => x.DayUtc)
            .Take(options.Value.CleanupBatchSize)
            .ToListAsync(ct);
        try
        {
            db.CostRollups.RemoveRange(expired);
            db.CostRollupCoverages.RemoveRange(expiredCoverage);
            await db.SaveChangesAsync(ct);
            return expired.Count;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Hash ổn định giữa các process, không dùng GetHashCode ngẫu nhiên theo runtime.</summary>
    public static long AdvisoryKey(Guid tenantId, DateTime dayUtc)
    {
        var text = FormattableString.Invariant($"hrm-cost-rollup:{tenantId:D}:{dayUtc:yyyy-MM-dd}");
        return BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private void Validate(Guid tenantId, DateTime fromUtc, DateTime toUtc)
    {
        ValidateTenantAndPolicy(tenantId);
        var errors = options.Value.ValidateRange(fromUtc, toUtc, time.GetUtcNow().UtcDateTime);
        if (errors.Count != 0)
            throw new ArgumentException(string.Join(" ", errors));
    }

    private void ValidateTenantAndPolicy(Guid tenantId)
    {
        if (tenantId == Guid.Empty || tenant.IsSystem || tenant.TenantId != tenantId)
            throw new InvalidOperationException(
                "Rollup requires a matching non-system tenant scope."
            );
        var errors = retention
            .Value.Validate()
            .Concat(options.Value.Validate(retention.Value, force: true))
            .ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        var provider = db.Database.ProviderName;
        if (
            provider != PostgresProvider
            && !(allowInMemoryForTests && provider == InMemoryProvider)
        )
            throw new NotSupportedException("Rollup production storage requires PostgreSQL.");
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException(
                "Rollup requires an isolated context without pending changes."
            );
    }

    private async Task<CostRollupDayResult> RebuildDayCoreAsync(
        Guid tenantId,
        DateTime dayUtc,
        CancellationToken ct
    )
    {
        try
        {
            return await RebuildLockedDayAsync(tenantId, dayUtc, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CostRollupLimitExceededException)
        {
            return new(dayUtc, CostRollupDayStatus.Failed, ErrorCode: "cost_rollup.source_limit");
        }
        catch (OverflowException)
        {
            return new(
                dayUtc,
                CostRollupDayStatus.Failed,
                ErrorCode: "cost_rollup.aggregate_overflow"
            );
        }
        catch (ArgumentException)
        {
            return new(dayUtc, CostRollupDayStatus.Failed, ErrorCode: "cost_rollup.invalid_source");
        }
        catch (Exception)
        {
            // Không trả exception/SQL/connection string ra CLI hoặc log thông thường.
            return new(
                dayUtc,
                CostRollupDayStatus.Failed,
                ErrorCode: "cost_rollup.storage_failure"
            );
        }
        finally
        {
            // Range tối đa 31 ngày không giữ mọi entity trong tracker qua các transaction.
            db.ChangeTracker.Clear();
        }
    }

    private async Task<CostRollupDayResult> RebuildLockedDayAsync(
        Guid tenantId,
        DateTime dayUtc,
        CancellationToken ct
    )
    {
        var postgres = db.Database.ProviderName == PostgresProvider;
        await using var transaction = postgres
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;
        if (postgres && !await TryLockDayAsync(tenantId, dayUtc, ct))
            return new(dayUtc, CostRollupDayStatus.Busy, ErrorCode: "cost_rollup.busy");

        // Cutoff chụp một lần sau khi giữ khóa: timestamp tương lai không lọt vào ngày đang mở.
        var scanUtc = time.GetUtcNow().UtcDateTime;
        var readThroughUtc = scanUtc < dayUtc.AddDays(1) ? scanUtc : dayUtc.AddDays(1);
        var source = await ReadSourceAsync(tenantId, new(dayUtc, readThroughUtc), ct);
        var rows = CostRollupAggregator.AggregateDay(
            tenantId,
            dayUtc,
            source,
            options.Value.MaxRunsPerDay
        );
        // Chỉ lấy một grain cho tổng tiền, không cộng lại cả giờ lẫn ngày.
        var daily = rows.Where(x => x.Granularity == CostRollupGranularities.Day).ToArray();
        var coverage = CostRollupCoverage.Create(
            new(
                tenantId,
                dayUtc,
                readThroughUtc,
                scanUtc,
                source.Count,
                daily.Sum(x => x.PricedRuns)
            )
        );

        await ReplaceDayAsync(tenantId, dayUtc, postgres, ct);
        db.CostRollups.AddRange(rows);
        db.CostRollupCoverages.Add(coverage);
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);

        return new(
            dayUtc,
            CostRollupDayStatus.Completed,
            source.Count,
            coverage.PricedRuns,
            daily.Sum(x => x.CostUsd),
            rows.Count
        );
    }

    private Task<bool> TryLockDayAsync(Guid tenantId, DateTime dayUtc, CancellationToken ct) =>
        db
            .Database.SqlQueryRaw<bool>(
                "SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"",
                AdvisoryKey(tenantId, dayUtc)
            )
            .SingleAsync(ct);

    private Task<List<CostRollupSourceRow>> ReadSourceAsync(
        Guid tenantId,
        RollupReadWindow window,
        CancellationToken ct
    ) =>
        (
            from r in db.AgentRuns.AsNoTracking()
            join w in db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
            where
                r.TenantId == tenantId
                && w.TenantId == tenantId
                && r.StartedUtc >= window.StartUtc
                && r.StartedUtc < window.EndUtc
            orderby r.Id
            select new CostRollupSourceRow(
                r.Id,
                r.TenantId,
                w.ProjectId,
                r.StartedUtc,
                r.TriggerSource,
                r.Model,
                r.Tier,
                r.Cli,
                r.CostUsd,
                r.InputTokens,
                r.OutputTokens
            )
        )
            .Take(options.Value.MaxRunsPerDay + 1)
            .ToListAsync(ct);

    // Rollup và marker của ngày được thay cùng transaction; lỗi sau bước này rollback cả hai.
    private async Task ReplaceDayAsync(
        Guid tenantId,
        DateTime dayUtc,
        bool postgres,
        CancellationToken ct
    )
    {
        // Context riêng, không có thay đổi chờ lưu: bỏ tracked snapshot cũ trước replace cùng composite key.
        db.ChangeTracker.Clear();
        var end = dayUtc.AddDays(1);
        var previous = db.CostRollups.Where(x =>
            x.TenantId == tenantId && x.BucketStartUtc >= dayUtc && x.BucketStartUtc < end
        );
        var marker = db.CostRollupCoverages.Where(x =>
            x.TenantId == tenantId && x.DayUtc == dayUtc
        );
        if (postgres)
        {
            await previous.ExecuteDeleteAsync(ct);
            await marker.ExecuteDeleteAsync(ct);
            return;
        }
        // InMemory là test path explicit, không có transaction/distributed-lock semantics của production.
        db.CostRollups.RemoveRange(await previous.ToListAsync(ct));
        db.CostRollupCoverages.RemoveRange(await marker.ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private sealed record RollupReadWindow(DateTime StartUtc, DateTime EndUtc);
}
