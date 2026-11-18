using System.Text.Json;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Dispatch;

public sealed class EfDispatchReportStore(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IOutputRedactor redactor,
    AppDbContext db,
    TimeProvider? time = null
) : IDispatchReportStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task SaveAsync(
        Guid workRequestId,
        string status,
        DispatchReport report,
        CancellationToken ct
    )
    {
        // Scope riêng như DispatchCostRunner: lệnh dispatch chạy ngoài HTTP request, tenant lấy từ người gọi.
        using var scope = scopes.CreateScope();
        var tenant = caller.TenantId ?? DefaultIds.TenantId;
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenant, "dispatch");
        var writeDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await DispatchCostRunner.EnsureAnchorAsync(
            writeDb,
            new DispatchCostContext(workRequestId, report.PlanId, "dispatch", ModelTier.T0),
            tenant,
            DefaultIds.ProjectIdFor(tenant),
            ct
        );

        var now = _time.GetUtcNow().UtcDateTime;
        var json = JsonSerializer.Serialize(
            DispatchReportProjection.ToInfo(workRequestId, status, report, redactor.Redact, now),
            Json
        );
        var existing = await writeDb.DispatchReports.SingleOrDefaultAsync(
            r => r.WorkRequestId == workRequestId,
            ct
        );
        if (existing is null)
            writeDb.DispatchReports.Add(
                DispatchReportRecord.Create(tenant, workRequestId, report.PlanId, status, json, now)
            );
        else
            existing.Replace(report.PlanId, status, json, now);
        await writeDb.SaveChangesAsync(ct);
    }

    public async Task<DispatchReportInfo?> GetAsync(Guid workRequestId, CancellationToken ct)
    {
        var json = await db
            .DispatchReports.AsNoTracking()
            .Where(r => r.WorkRequestId == workRequestId)
            .Select(r => r.ReportJson)
            .SingleOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<DispatchReportInfo>(json, Json);
    }
}
