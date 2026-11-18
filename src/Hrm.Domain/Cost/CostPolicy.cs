using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

/// <summary>Policy project thay toàn bộ tenant default, kể cả khi bị tắt.</summary>
public sealed class CostPolicy : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public bool Enabled { get; private set; }
    public string Thresholds { get; private set; } = "80,100";
    public DateTime UpdatedUtc { get; private set; }

    private CostPolicy() { }

    public static CostPolicy Create(CostPolicyDefinition definition, DateTime nowUtc)
    {
        if (definition.TenantId == Guid.Empty || definition.ProjectId == Guid.Empty)
            throw new ArgumentException("Policy tenant/project must not be empty.");
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Policy clock must be UTC.");
        var values = Normalize(definition.Thresholds);
        return new CostPolicy
        {
            Id = Guid.NewGuid(),
            TenantId = definition.TenantId,
            ProjectId = definition.ProjectId,
            Enabled = definition.Enabled,
            Thresholds = string.Join(',', values),
            UpdatedUtc = nowUtc,
        };
    }

    /// <summary>Đổi cấu hình của đúng policy này; không đổi phạm vi tenant/project.</summary>
    public void Reconfigure(CostPolicyDefinition definition, DateTime nowUtc)
    {
        if (definition.TenantId != TenantId || definition.ProjectId != ProjectId)
            throw new ArgumentException("Policy scope cannot change.");
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Policy clock must be UTC.");
        Thresholds = string.Join(',', Normalize(definition.Thresholds));
        Enabled = definition.Enabled;
        UpdatedUtc = nowUtc;
    }

    public IReadOnlyList<int> GetThresholds() =>
        Normalize(Thresholds.Split(',').Select(ParseThreshold));

    private static int ParseThreshold(string value) =>
        int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    public static int[] Normalize(IEnumerable<int> thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var input = thresholds.Take(9).ToArray();
        if (input.Length is < 1 or > 8 || input.Any(value => value is < 1 or > 100))
            throw new ArgumentException("Policy requires 1..8 thresholds in 1..100.");
        return input.Distinct().Order().ToArray();
    }
}

public sealed record CostPolicyDefinition(
    Guid TenantId,
    Guid? ProjectId,
    IEnumerable<int> Thresholds,
    bool Enabled = true
);
