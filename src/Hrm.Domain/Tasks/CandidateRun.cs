using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

/// <summary>One member of an immutable dispatch candidate group; only safe measurement metadata is retained.</summary>
public sealed class CandidateRun : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public Guid GroupId { get; private set; }
    public string PackageId { get; private set; } = "";
    public int Index { get; private set; }
    public string Cli { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string Verdict { get; private set; } = "Running";
    public string? Reason { get; private set; }
    public string? ScoreJson { get; private set; }
    public decimal? CostUsd { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? EndedUtc { get; private set; }

    private CandidateRun() { }

    public static CandidateRun Start(
        Guid id,
        Guid tenant,
        Guid request,
        Guid group,
        string package,
        int index,
        string cli,
        string model
    )
    {
        if (
            id == Guid.Empty
            || tenant == Guid.Empty
            || request == Guid.Empty
            || group == Guid.Empty
            || index is < 1 or > 3
            || string.IsNullOrWhiteSpace(package)
            || package.Length > 128
            || string.IsNullOrWhiteSpace(cli)
            || cli.Length > 64
            || model.Length > 128
        )
            throw new ArgumentException("Invalid candidate identity/model/index.");
        return new()
        {
            Id = id,
            TenantId = tenant,
            WorkRequestId = request,
            GroupId = group,
            PackageId = package,
            Index = index,
            Cli = cli,
            Model = model,
            StartedUtc = DateTime.UtcNow,
        };
    }

    public void Complete(
        string verdict,
        string reason,
        string? scoreJson,
        decimal? costUsd,
        string? cli,
        string? model
    )
    {
        if (
            verdict
                is not (
                    "Qualified"
                    or "Selected"
                    or "NotSelected"
                    or "Accepted"
                    or "Rejected"
                    or "Failed"
                    or "Blocked"
                    or "Cancelled"
                )
            || reason.Length > 4000
            || scoreJson?.Length > 8000
            || costUsd is < 0
            || cli?.Length > 64
            || model?.Length > 128
        )
            throw new ArgumentException("Invalid candidate result metadata.");
        Verdict = verdict;
        Reason = reason;
        ScoreJson = scoreJson;
        CostUsd = costUsd;
        Cli = cli ?? Cli;
        Model = model ?? Model;
        EndedUtc ??= DateTime.UtcNow;
    }

    public void PurgeReason() => Reason = null;
}
