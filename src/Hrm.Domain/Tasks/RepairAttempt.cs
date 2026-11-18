using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

public sealed class RepairAttempt : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public Guid ParentRunId { get; private set; }
    public Guid? InvocationRunId { get; private set; }
    public int Index { get; private set; }
    public string FailureSignature { get; private set; } = "";
    public string? Summary { get; private set; }
    public string Outcome { get; private set; } = "Running";
    public string Cli { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string Tier { get; private set; } = "";
    public long? Tokens { get; private set; }
    public decimal? CostUsd { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? EndedUtc { get; private set; }

    private RepairAttempt() { }

    public static RepairAttempt Start(
        Guid tenantId,
        Guid workRequestId,
        Guid parentRunId,
        int index,
        string cli,
        string model,
        string tier,
        string signature,
        string summary
    )
    {
        if (
            tenantId == Guid.Empty
            || workRequestId == Guid.Empty
            || parentRunId == Guid.Empty
            || index is < 1 or > 10
        )
            throw new ArgumentException("Invalid repair identity/index.");
        Validate(signature, summary);
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            WorkRequestId = workRequestId,
            ParentRunId = parentRunId,
            Index = index,
            Cli = cli,
            Model = model,
            Tier = tier,
            FailureSignature = signature,
            Summary = summary,
            StartedUtc = DateTime.UtcNow,
        };
    }

    public void Complete(
        Guid? invocationRunId,
        string outcome,
        long? tokens,
        decimal? costUsd,
        string signature,
        string summary
    )
    {
        if (EndedUtc is not null)
            throw new InvalidOperationException("Repair attempt already ended.");
        Validate(signature, summary);
        if (
            string.IsNullOrWhiteSpace(outcome)
            || outcome.Length > 32
            || outcome == "Running"
            || tokens is < 0
            || costUsd is < 0
        )
            throw new ArgumentException("Invalid repair completion.");
        InvocationRunId = invocationRunId;
        Outcome = outcome;
        Tokens = tokens;
        CostUsd = costUsd;
        FailureSignature = signature;
        Summary = summary;
        EndedUtc = DateTime.UtcNow;
    }

    public void PurgeSummary() => Summary = null;

    private static void Validate(string signature, string summary)
    {
        if (
            signature.Length != 64
            || signature.Any(c => !char.IsAsciiHexDigit(c))
            || summary.Length > 16000
        )
            throw new ArgumentException("Invalid repair diagnostic metadata.");
    }
}
