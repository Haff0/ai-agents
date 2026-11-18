using System.Security.Cryptography;
using System.Text;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Plans;

/// <summary>
/// Một phiên bản DAG work package, bất biến sau khi tạo (plan 055). Sửa DAG = tạo phiên bản mới.
/// <see cref="Hash"/> là snapshot mà cổng duyệt so khớp: snapshot được duyệt là snapshot được chạy.
/// </summary>
public sealed class PlanRunDag : Entity<Guid>, ITenantScoped
{
    public const int MaxJsonLength = 1_000_000;

    public Guid TenantId { get; private set; }
    public Guid PlanRunId { get; private set; }
    public int Version { get; private set; }
    public string PackagesJson { get; private set; } = "[]";
    public string IssuesJson { get; private set; } = "[]";
    public string EstimateJson { get; private set; } = "{}";
    public string Hash { get; private set; } = "";
    public PlanDagOrigin Origin { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    private PlanRunDag() { }

    public static PlanRunDag Create(
        Guid tenantId,
        Guid planRunId,
        int version,
        string packagesJson,
        string issuesJson,
        string estimateJson,
        PlanDagOrigin origin,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || planRunId == Guid.Empty)
            throw new ArgumentException("DAG requires a tenant and a plan run.");
        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));
        Require(packagesJson, nameof(packagesJson));
        Require(issuesJson, nameof(issuesJson));
        Require(estimateJson, nameof(estimateJson));
        return new PlanRunDag
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PlanRunId = planRunId,
            Version = version,
            PackagesJson = packagesJson,
            IssuesJson = issuesJson,
            EstimateJson = estimateJson,
            Hash = ComputeHash(packagesJson),
            Origin = origin,
            CreatedUtc = nowUtc,
        };
    }

    /// <summary>Băm nội dung package (không gồm vấn đề/ước tính) để cổng duyệt so khớp.</summary>
    public static string ComputeHash(string packagesJson) =>
        Convert
            .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(packagesJson)))
            .ToLowerInvariant();

    private static void Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxJsonLength)
            throw new ArgumentException("Invalid DAG JSON.", name);
    }
}
