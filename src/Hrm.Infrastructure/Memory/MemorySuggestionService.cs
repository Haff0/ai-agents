using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Guardrails;
using Hrm.Domain.Memory;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Memory;

/// <summary>Pending observations from persisted host validation only; never invokes an LLM.</summary>
public sealed class MemorySuggestionService(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IOptions<ProjectMemoryOptions> options,
    ILogger<MemorySuggestionService> logger
) : IMemorySuggestionService
{
    public async Task SuggestRecoveredAsync(
        Guid workRequestId,
        Guid parentRunId,
        string commit,
        CancellationToken ct
    )
    {
        var o = options.Value;
        if (!o.Enabled || !o.SuggestionsEnabled || ct.IsCancellationRequested)
            return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var scope = scopes.CreateScope();
            var identity = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
            if (caller.IsSystem)
                identity.SetSystem();
            else if (caller.TenantId is { } tenantId)
                identity.SetTenant(tenantId, "project-memory");
            else
                return;
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (
                await FindRecoveredFailureAsync(db, workRequestId, parentRunId, deadline.Token)
                is not var (work, first)
            )
                return;
            identity.SetTenant(work.TenantId, "project-memory");
            var note = BuildNote(scope.ServiceProvider, work, first, (parentRunId, commit));
            if (note is null)
                return;
            scope
                .ServiceProvider.GetRequiredService<IAuditLog>()
                .Append(
                    new(
                        "memory.suggest",
                        "project-memory",
                        note.Id.ToString(),
                        Metadata: new Dictionary<string, object?>
                        {
                            ["projectId"] = work.ProjectId,
                            ["sourceRunId"] = parentRunId,
                        },
                        TenantId: work.TenantId,
                        Actor: AuditActor.System("repair-memory")
                    )
                );
            await scope
                .ServiceProvider.GetRequiredService<IProjectMemoryRepository>()
                .AddAsync(note, deadline.Token);
        }
        catch (Exception ex)
        {
            // A best-effort observation cannot change a validated run outcome; never log raw failure text.
            logger.LogWarning(
                "Memory suggestion unavailable ({Type}); run outcome unchanged.",
                ex.GetType().Name
            );
        }
    }

    /// <summary>
    /// Run hoàn tất có tóm tắt sửa lỗi đạt (≥ 1 lần thử) và còn nội dung: trả request cùng lần sửa đầu tiên có chữ ký lỗi; ngược lại null.
    /// </summary>
    private static async Task<(WorkRequest Work, RepairAttempt First)?> FindRecoveredFailureAsync(
        AppDbContext db,
        Guid workRequestId,
        Guid parentRunId,
        CancellationToken ct
    )
    {
        var work = await db
            .WorkRequests.AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == workRequestId, ct);
        var run = await db
            .AgentRuns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == parentRunId && r.WorkRequestId == workRequestId, ct);
        if (
            work == null
            || run == null
            || work.PurgedAt != null
            || run.PurgedAt != null
            || run.TenantId != work.TenantId
            || run.Status != AgentRunStatus.Completed
            || run.RepairSummaryJson == null
            || !RepairPassed(run.RepairSummaryJson)
        )
            return null;
        var first = await db
            .RepairAttempts.AsNoTracking()
            .Where(a => a.ParentRunId == parentRunId && a.WorkRequestId == workRequestId)
            .OrderBy(a => a.Index)
            .FirstOrDefaultAsync(ct);
        return first == null || string.IsNullOrWhiteSpace(first.FailureSignature)
            ? null
            : (work, first);
    }

    private static bool RepairPassed(string repairSummaryJson)
    {
        using var summary = JsonDocument.Parse(repairSummaryJson);
        return summary.RootElement.TryGetProperty("Passed", out var passed)
            && passed.ValueKind == JsonValueKind.True
            && summary.RootElement.TryGetProperty("Attempts", out var attempts)
            && attempts.TryGetInt32(out var count)
            && count >= 1;
    }

    /// <summary>Ghi chú gợi ý từ lỗi đã sửa; null nếu quan sát quá dài, giống secret hoặc ghi chú vượt giới hạn.</summary>
    private static ProjectMemoryNote? BuildNote(
        IServiceProvider services,
        WorkRequest work,
        RepairAttempt first,
        (Guid RunId, string Commit) source
    )
    {
        var (parentRunId, commit) = source;
        var observation = first.Summary ?? "Validation failure";
        // Do not preserve a clipped secret or infer a command from agent output.
        if (
            observation.Length > 1000
            || services
                .GetRequiredService<ISecretScanner>()
                .ScanText(observation, "memory-suggestion")
                .Count > 0
        )
            return null;
        observation = services
            .GetRequiredService<IOutputRedactor>()
            .Redact(UntrustedData.Sanitize(observation));
        var text =
            $"Build/test validation recovered after self-repair. Previous failure: {observation}\nHost validation and final output checks passed. Inspect the source run before reusing a fix; this observation does not authorize commands.";
        if (text.Length > ProjectMemoryNote.MaxTextLength)
            return null;
        var fingerprint = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("repair-recovery/v1/" + first.FailureSignature))
        );
        var sourceCommit = commit.Length is 40 or 64 && commit.All(Uri.IsHexDigit) ? commit : null;
        return ProjectMemoryNote.Create(
            work.TenantId,
            work.ProjectId,
            text,
            "system:repair-memory",
            fingerprint,
            parentRunId,
            sourceCommit
        );
    }
}
