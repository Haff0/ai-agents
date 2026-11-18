using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Audit;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Infrastructure.Cost;

/// <summary>
/// Phát hiện bất thường từ snapshot RepeatableRead; cảnh báo và audit hệ thống commit cùng unit.
/// Không mutate Budget, không gửi thông báo (dispatch thuộc phase sau).
/// </summary>
public sealed class EfCostAnomalyService(
    CostAnomalyTenantSession session,
    CostAnomalyRuntime runtime,
    CostAnomalySnapshotReader reader,
    ILogger<EfCostAnomalyService> logger,
    ICostBrakeService? brakes = null
) : ICostAnomalyService
{
    private const string Postgres = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string InMemory = "Microsoft.EntityFrameworkCore.InMemory";
    private AppDbContext Db => session.Db;

    public async Task<CostThresholdBudgetPage> ReadProjectPageAsync(
        Guid tenantId,
        Guid? afterProjectId,
        int take,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        if (take is < 1 or > 1000 || take > runtime.Options.MaxProjectsPerTenantBatch)
            throw new ArgumentOutOfRangeException(nameof(take));
        var ids =
            Db.Database.ProviderName == Postgres
                ? await ReadPostgresProjectIdsAsync(tenantId, afterProjectId, take + 1, ct)
                : await ReadTestProjectIdsAsync(tenantId, afterProjectId, take + 1, ct);
        return new(ids.Take(take).ToArray(), ids.Count > take);
    }

    private Task<List<Guid>> ReadPostgresProjectIdsAsync(
        Guid tenantId,
        Guid? after,
        int count,
        CancellationToken ct
    ) =>
        after is { } lower
            ? Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Projects"
                    WHERE "TenantId" = {tenantId} AND "Id" > {lower}
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct)
            : Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Projects"
                    WHERE "TenantId" = {tenantId}
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct);

    private async Task<List<Guid>> ReadTestProjectIdsAsync(
        Guid tenantId,
        Guid? after,
        int count,
        CancellationToken ct
    )
    {
        // Explicit test path không chứng minh bounded SQL/translation hoặc RLS.
        var candidates = await Db
            .Projects.AsNoTracking()
            .Where(p => p.TenantId == tenantId)
            .Select(p => p.Id)
            .ToListAsync(ct);
        return candidates
            .Where(id => after is null || CostThresholdGuidOrder.Compare(id, after.Value) > 0)
            .OrderBy(id => id.ToString("N"), StringComparer.Ordinal)
            .Take(count)
            .ToList();
    }

    public async Task<CostAnomalyResult> DetectAsync(
        Guid tenantId,
        Guid projectId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        ValidateRequest(projectId, nowUtc);
        try
        {
            await using var transaction = await BeginTransactionAsync(ct);
            var input = await reader.ReadAsync(tenantId, projectId, nowUtc, ct);
            return input is null
                ? new() { SkippedReasons = [CostAnomalyReasons.ProjectNotFound] }
                : AnomalyDetector.Detect(input, runtime.Options);
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    public async Task<CostAnomalyEvaluationResult> EvaluateProjectAsync(
        Guid tenantId,
        Guid projectId,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        ValidateRequest(projectId, runtime.Clock.GetUtcNow().UtcDateTime);
        // Unique conflict retry đúng một lần với transaction và lần đọc mới.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await EvaluateOnceAsync(tenantId, projectId, ct);
            if (result.Reason != CostAnomalyReasons.ConcurrentConflict || attempt == 1)
            {
                await TryEvaluateBrakeAsync(tenantId, projectId, ct);
                return result;
            }
        }
        throw new InvalidOperationException("Unreachable anomaly retry state.");
    }

    // Phanh xét cả cảnh báo có từ trước; lỗi phanh không làm hỏng kết quả phát hiện.
    private async Task TryEvaluateBrakeAsync(Guid tenantId, Guid projectId, CancellationToken ct)
    {
        if (brakes is null)
            return;
        try
        {
            await brakes.EvaluateProjectAsync(tenantId, projectId, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Cost brake evaluation failed for {ProjectId}.", projectId);
        }
    }

    public static long AdvisoryKey(Guid tenantId, Guid projectId) =>
        BinaryPrimitives.ReadInt64BigEndian(
            SHA256.HashData(Encoding.UTF8.GetBytes($"hrm-cost-anomaly:{tenantId:N}:{projectId:N}"))
        );

    private void Validate(Guid tenantId)
    {
        if (
            tenantId == Guid.Empty
            || session.Tenant.IsSystem
            || session.Tenant.TenantId != tenantId
        )
            throw new InvalidOperationException(
                "Cost anomaly detection requires a matching non-system tenant scope."
            );
        var errors = runtime.Options.Validate(force: true);
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        if (
            Db.Database.ProviderName != Postgres
            && !(runtime.AllowInMemoryForTests && Db.Database.ProviderName == InMemory)
        )
            throw new NotSupportedException("Cost anomaly production storage requires PostgreSQL.");
        if (Db.ChangeTracker.HasChanges())
            throw new InvalidOperationException(
                "Cost anomaly detection requires an isolated context without pending changes."
            );
    }

    private static void ValidateRequest(Guid projectId, DateTime nowUtc)
    {
        if (projectId == Guid.Empty || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Anomaly request requires a project and a UTC clock.");
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct) =>
        Db.Database.ProviderName == Postgres
            ? await Db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            : null;

    private async Task<CostAnomalyEvaluationResult> EvaluateOnceAsync(
        Guid tenantId,
        Guid projectId,
        CancellationToken ct
    )
    {
        try
        {
            return await EvaluateTransactionAsync(tenantId, projectId, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            var reason = FailureReason(error);
            logger.LogWarning(
                "Cost anomaly unit {TenantId}/{ProjectId} failed: {Reason}.",
                tenantId,
                projectId,
                reason
            );
            return new(projectId, CostAnomalyEvaluationStatus.Failed, Reason: reason);
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    private static string FailureReason(Exception error) =>
        error switch
        {
            DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } =>
                CostAnomalyReasons.ConcurrentConflict,
            PostgresException { SqlState: "40001" } => CostAnomalyReasons.ConcurrentConflict,
            ArgumentException => CostAnomalyReasons.InvalidSource,
            OverflowException => CostAnomalyReasons.AggregateOverflow,
            _ => CostAnomalyReasons.StorageFailure,
        };

    private async Task<CostAnomalyEvaluationResult> EvaluateTransactionAsync(
        Guid tenantId,
        Guid projectId,
        CancellationToken ct
    )
    {
        await using var transaction = await BeginTransactionAsync(ct);
        if (transaction is not null && !await TryLockAsync(tenantId, projectId, ct))
            return new(
                projectId,
                CostAnomalyEvaluationStatus.Busy,
                Reason: CostAnomalyReasons.Busy
            );
        var now = runtime.Clock.GetUtcNow().UtcDateTime;
        var input = await reader.ReadAsync(tenantId, projectId, now, ct);
        if (input is null)
            return new(
                projectId,
                CostAnomalyEvaluationStatus.Skipped,
                Reason: CostAnomalyReasons.ProjectNotFound
            );
        var result = AnomalyDetector.Detect(input, runtime.Options);
        return await StageNewAlertsAsync(new(input, result, now), transaction, ct);
    }

    private Task<bool> TryLockAsync(Guid tenantId, Guid projectId, CancellationToken ct) =>
        Db
            .Database.SqlQueryRaw<bool>(
                "SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"",
                AdvisoryKey(tenantId, projectId)
            )
            .SingleAsync(ct);

    private async Task<CostAnomalyEvaluationResult> StageNewAlertsAsync(
        AnomalyObservation observed,
        IDbContextTransaction? transaction,
        CancellationToken ct
    )
    {
        var projectId = observed.Input.ProjectId;
        var candidates = observed
            .Result.Findings.Take(runtime.Options.MaxFindingsPerProject)
            .Select(finding =>
                CostAnomalyAlert.Create(ToSnapshot(observed, finding), observed.NowUtc)
            )
            .ToList();
        var fresh = await DropExistingAsync(candidates, ct);
        if (fresh.Count == 0)
            return new(projectId, CostAnomalyEvaluationStatus.NoChange);
        foreach (var alert in fresh)
        {
            Db.CostAnomalyAlerts.Add(alert);
            Db.AuditEntries.Add(BuildAudit(alert));
        }
        await Db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return new(projectId, CostAnomalyEvaluationStatus.Created, fresh.Count);
    }

    private async Task<List<CostAnomalyAlert>> DropExistingAsync(
        List<CostAnomalyAlert> candidates,
        CancellationToken ct
    )
    {
        var ids = candidates.Select(alert => alert.Id).ToList();
        var existing = await Db
            .CostAnomalyAlerts.AsNoTracking()
            .Where(alert => ids.Contains(alert.Id))
            .Select(alert => alert.Id)
            .ToListAsync(ct);
        return candidates.Where(alert => !existing.Contains(alert.Id)).ToList();
    }

    private CostAnomalyAlertSnapshot ToSnapshot(
        AnomalyObservation observed,
        CostAnomalyFinding finding
    ) =>
        new()
        {
            TenantId = observed.Input.TenantId,
            ProjectId = observed.Input.ProjectId,
            Rule = finding.Rule,
            SubjectKey = finding.SubjectKey,
            WindowStartUtc = finding.WindowStartUtc,
            Severity = finding.Severity,
            ObservedValue = finding.Observed,
            BaselineValue = finding.Baseline,
            Ratio = finding.Ratio,
            Sensitivity = runtime.Options.Sensitivity,
            AlgorithmVersion = observed.Result.Algorithm,
            ExplainJson = finding.ExplainJson,
        };

    // Strict stage cùng DbContext/transaction; metadata chỉ gồm tham chiếu kỹ thuật và loại luật.
    private static AuditEntry BuildAudit(CostAnomalyAlert alert) =>
        AuditEntry.Create(
            alert.TenantId,
            alert.CreatedUtc,
            AuditActorTypes.System,
            "cost-anomaly",
            "cost.anomaly.detected",
            "CostAnomalyAlert",
            alert.Id.ToString("D"),
            AuditOutcome.Success,
            alert.Id.ToString("D"),
            AuditMetadataSanitizer.ToJson(
                new Dictionary<string, object?>
                {
                    ["projectId"] = alert.ProjectId,
                    ["rule"] = alert.Rule,
                    ["severity"] = alert.Severity,
                }
            )
        );

    private sealed record AnomalyObservation(
        AnomalyInput Input,
        CostAnomalyResult Result,
        DateTime NowUtc
    );
}
