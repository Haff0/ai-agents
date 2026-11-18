using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

/// <summary>
/// Chứng nhận một ngày UTC của tenant đã được tổng hợp: thiếu row rollup chỉ nghĩa là 0 khi marker này tồn tại.
/// Marker ghi cùng transaction với rollup, không suy ra từ dữ liệu cũ.
/// </summary>
public sealed class CostRollupCoverage : ITenantScoped
{
    public const int CurrentSchemaVersion = 1;

    public Guid TenantId { get; private set; }
    public DateTime DayUtc { get; private set; }
    public DateTime ReadThroughUtc { get; private set; }
    public DateTime CompletedUtc { get; private set; }
    public int SourceRuns { get; private set; }
    public int PricedRuns { get; private set; }
    public int SchemaVersion { get; private set; }

    /// <summary>Ngày đóng khi nguồn đã được đọc hết đến hết ngày UTC đó.</summary>
    public bool IsDayClosed => ReadThroughUtc == DayUtc.AddDays(1);

    private CostRollupCoverage() { }

    public static CostRollupCoverage Create(CostRollupCoverageSnapshot snapshot)
    {
        ValidateIdentity(snapshot);
        ValidateWindow(snapshot);
        if (
            snapshot.SourceRuns < 0
            || snapshot.PricedRuns < 0
            || snapshot.PricedRuns > snapshot.SourceRuns
        )
            throw new ArgumentOutOfRangeException(
                nameof(snapshot),
                "Coverage counts are inconsistent."
            );
        return new()
        {
            TenantId = snapshot.TenantId,
            DayUtc = snapshot.DayUtc,
            ReadThroughUtc = snapshot.ReadThroughUtc,
            CompletedUtc = snapshot.CompletedUtc,
            SourceRuns = snapshot.SourceRuns,
            PricedRuns = snapshot.PricedRuns,
            SchemaVersion = CurrentSchemaVersion,
        };
    }

    private static void ValidateIdentity(CostRollupCoverageSnapshot snapshot)
    {
        if (snapshot.TenantId == Guid.Empty)
            throw new ArgumentException("Coverage requires a tenant identity.");
        var kinds = new[] { snapshot.DayUtc, snapshot.ReadThroughUtc, snapshot.CompletedUtc };
        if (kinds.Any(value => value.Kind != DateTimeKind.Utc))
            throw new ArgumentException("Coverage timestamps must be UTC.");
        if (snapshot.DayUtc.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("Coverage day must be a UTC midnight.");
    }

    private static void ValidateWindow(CostRollupCoverageSnapshot snapshot)
    {
        // Đúng 00:00 ReadThrough == Day là khoảng rỗng hợp lệ, không phải ngày đóng.
        var isInsideDay =
            snapshot.ReadThroughUtc >= snapshot.DayUtc
            && snapshot.ReadThroughUtc <= snapshot.DayUtc.AddDays(1);
        if (!isInsideDay || snapshot.CompletedUtc < snapshot.ReadThroughUtc)
            throw new ArgumentException("Coverage read window is invalid.");
    }
}

/// <summary>Parameter object, không phải property hay navigation của entity.</summary>
public sealed record CostRollupCoverageSnapshot(
    Guid TenantId,
    DateTime DayUtc,
    DateTime ReadThroughUtc,
    DateTime CompletedUtc,
    int SourceRuns,
    int PricedRuns
);
