using System.Text.Json;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Thêm sự kiện vào nhật ký chỉ thêm của PlanRun (cùng unit of work với thay đổi trạng thái). Dữ liệu chỉ gồm định danh,
/// con số và nhãn; không bao giờ đưa văn bản mã, log thô hay nội dung do AI viết vào sự kiện.
/// </summary>
internal static class PlanRunEventWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task AddAsync(
        AppDbContext db,
        PlanRun run,
        string kind,
        string? packageId,
        object? data,
        DateTime now,
        CancellationToken ct
    )
    {
        var persisted =
            await db
                .PlanRunEvents.Where(e => e.PlanRunId == run.Id)
                .MaxAsync(e => (long?)e.Sequence, ct)
                .ConfigureAwait(false)
            ?? 0;
        var local = db
            .PlanRunEvents.Local.Where(e => e.PlanRunId == run.Id)
            .Select(e => e.Sequence)
            .DefaultIfEmpty(0)
            .Max();
        var json = data is null ? "{}" : JsonSerializer.Serialize(data, Json);
        if (json.Length > PlanRunEvent.MaxDataLength)
            json = "{}";
        db.PlanRunEvents.Add(
            PlanRunEvent.Create(
                run.TenantId,
                run.Id,
                Math.Max(persisted, local) + 1,
                kind,
                packageId,
                json,
                now
            )
        );
    }
}
