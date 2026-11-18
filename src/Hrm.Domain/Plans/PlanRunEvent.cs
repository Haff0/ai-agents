using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Plans;

/// <summary>Nhật ký chỉ thêm của một PlanRun: phục vụ SSE (nối lại bằng <see cref="Sequence"/>) và kiểm toán. Không chứa mã hay log thô.</summary>
public sealed class PlanRunEvent : Entity<Guid>, ITenantScoped
{
    public const int MaxKindLength = 48;
    public const int MaxDataLength = 8000;

    public Guid TenantId { get; private set; }
    public Guid PlanRunId { get; private set; }
    public long Sequence { get; private set; }
    public string Kind { get; private set; } = "";
    public string? PackageId { get; private set; }
    public string DataJson { get; private set; } = "{}";
    public DateTime CreatedUtc { get; private set; }

    private PlanRunEvent() { }

    public static PlanRunEvent Create(
        Guid tenantId,
        Guid planRunId,
        long sequence,
        string kind,
        string? packageId,
        string dataJson,
        DateTime now
    )
    {
        if (tenantId == Guid.Empty || planRunId == Guid.Empty)
            throw new ArgumentException("Event requires a tenant and a plan run.");
        if (sequence < 1)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > MaxKindLength)
            throw new ArgumentException("Invalid event kind.", nameof(kind));
        if (dataJson is null || dataJson.Length > MaxDataLength)
            throw new ArgumentException("Invalid event data.", nameof(dataJson));
        return new PlanRunEvent
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PlanRunId = planRunId,
            Sequence = sequence,
            Kind = kind,
            PackageId = packageId,
            DataJson = dataJson,
            CreatedUtc = now,
        };
    }
}
