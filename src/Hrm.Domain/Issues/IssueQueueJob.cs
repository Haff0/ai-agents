using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Issues;

public enum IssueJobKind { Intake, Report }
public enum IssueJobStatus { Pending, Completed, DeadLetter }

public sealed class IssueQueueJob : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public IssueJobKind Kind { get; private set; }
    public string System { get; private set; } = "";
    public string Connection { get; private set; } = "";
    public string DedupeKey { get; private set; } = "";
    /// <summary>Encrypted normalized input or metadata snapshot; erased on completion.</summary>
    public string Payload { get; private set; } = "";
    public Guid? WorkRequestId { get; private set; }
    public long Sequence { get; private set; }
    public IssueJobStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime NextAttemptUtc { get; private set; }
    public DateTime? ClaimedUntilUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public string? LastError { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();
    private IssueQueueJob() { }
    public static IssueQueueJob Create(Guid tenant, Guid project, IssueJobKind kind, string system, string connection,
        string dedupe, string protectedPayload, DateTime now, Guid? work = null, long sequence = 0)
    {
        if (tenant == Guid.Empty || project == Guid.Empty || dedupe.Length is < 1 or > 256 || protectedPayload.Length is < 1 or > 131072
            || system is not ("github" or "jira") || connection.Length is < 1 or > 64 || kind == IssueJobKind.Report && (work is null || sequence < 1))
            throw new ArgumentException("Invalid issue queue job.");
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            ProjectId = project,
            Kind = kind,
            System = system,
            Connection = connection,
            DedupeKey = dedupe,
            Payload = protectedPayload,
            CreatedUtc = now,
            NextAttemptUtc = now,
            WorkRequestId = work,
            Sequence = sequence
        };
    }
    public void Claim(DateTime now)
    {
        if (Status != IssueJobStatus.Pending || NextAttemptUtc > now || ClaimedUntilUtc > now) throw new InvalidOperationException("Issue job is not due.");
        Attempts++; ClaimedUntilUtc = now.AddMinutes(5); Version = Guid.NewGuid();
    }
    public void Complete(DateTime now)
    {
        Status = IssueJobStatus.Completed; Payload = ""; CompletedUtc = now; ClaimedUntilUtc = null; LastError = null; Version = Guid.NewGuid();
    }
    public void Fail(DateTime now, bool retry, TimeSpan delay, string code)
    {
        if (code.Length > 64) throw new ArgumentException("Error code is too long.");
        LastError = code; ClaimedUntilUtc = null; Version = Guid.NewGuid();
        if (retry) NextAttemptUtc = now + delay;
        else { Status = IssueJobStatus.DeadLetter; CompletedUtc = now; }
    }
    /// <summary>Hoãn công việc mà không tiêu hao số lần thử (vd. nguồn đang bị phanh chi phí).</summary>
    public void Defer(DateTime now, TimeSpan delay, string code)
    {
        if (code.Length > 64) throw new ArgumentException("Error code is too long.");
        Attempts = Math.Max(0, Attempts - 1); ClaimedUntilUtc = null; LastError = code;
        NextAttemptUtc = now + delay; Version = Guid.NewGuid();
    }
    public void Release(DateTime now)
    {
        Attempts = Math.Max(0, Attempts - 1); ClaimedUntilUtc = null; NextAttemptUtc = now; Version = Guid.NewGuid();
    }
}
