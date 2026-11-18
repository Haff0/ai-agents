using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Hrm.Api.Health;

/// <summary>
/// Thân JSON của <c>/health/ready</c> và <c>/health/live</c>: trạng thái tổng và từng phụ thuộc (tên, trạng thái, mô tả ngắn,
/// thời gian). Endpoint cho phép ẩn danh nên KHÔNG đưa thông điệp/ngoại lệ gốc ra ngoài: check lỗi bất ngờ chỉ báo "check failed"
/// (chi tiết nằm trong log của HealthCheckService), hết hạn báo "timeout".
/// </summary>
public static class HealthResponseWriter
{
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var checks = report.Entries.Select(e => new
        {
            name = e.Key,
            group = GroupOf(e.Value),
            status = e.Value.Status.ToString(),
            description = Describe(e.Value),
            durationMs = (long)e.Value.Duration.TotalMilliseconds,
        });

        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = (long)report.TotalDuration.TotalMilliseconds,
            checks,
        };
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsJsonAsync(body);
    }

    /// <summary>Nhóm hiển thị (external/ai/worker) lấy từ thẻ của check; không có thì "other".</summary>
    private static string GroupOf(HealthReportEntry entry) =>
        entry.Tags.Contains("external") ? "external"
        : entry.Tags.Contains("ai") ? "ai"
        : entry.Tags.Contains("worker") ? "worker"
        : "other";

    private static string? Describe(HealthReportEntry entry) =>
        entry.Exception switch
        {
            null => entry.Description,
            TimeoutException or OperationCanceledException => "timeout",
            _ => "check failed",
        };
}
