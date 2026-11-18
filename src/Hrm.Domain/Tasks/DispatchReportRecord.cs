using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

/// <summary>
/// Báo cáo một lần dispatch (plan 003) gắn với anchor WorkRequest của nó, để API trả DAG cho dashboard (plan 009).
/// Mỗi WorkRequest có tối đa một báo cáo; chạy lại ghi đè. Chỉ giữ bản chiếu an toàn (JSON), không giữ log build.
/// </summary>
public sealed class DispatchReportRecord : Entity<Guid>, ITenantScoped
{
    public const int MaxPlanIdLength = 128;
    public const int MaxStatusLength = 32;

    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public string PlanId { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string ReportJson { get; private set; } = "{}";
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }

    private DispatchReportRecord() { }

    public static DispatchReportRecord Create(
        Guid tenant,
        Guid workRequest,
        string planId,
        string status,
        string reportJson,
        DateTime now
    )
    {
        if (tenant == Guid.Empty || workRequest == Guid.Empty)
            throw new ArgumentException("Dispatch report requires a tenant and a work request.");
        var record = new DispatchReportRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            WorkRequestId = workRequest,
            CreatedUtc = now,
        };
        record.Replace(planId, status, reportJson, now);
        return record;
    }

    public void Replace(string planId, string status, string reportJson, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(planId) || planId.Length > MaxPlanIdLength)
            throw new ArgumentException("Invalid plan id.", nameof(planId));
        if (string.IsNullOrWhiteSpace(status) || status.Length > MaxStatusLength)
            throw new ArgumentException("Invalid dispatch status.", nameof(status));
        if (string.IsNullOrWhiteSpace(reportJson))
            throw new ArgumentException("Report JSON is required.", nameof(reportJson));
        PlanId = planId;
        Status = status;
        ReportJson = reportJson;
        UpdatedUtc = now;
    }
}
