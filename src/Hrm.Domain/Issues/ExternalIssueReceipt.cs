using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Issues;

/// <summary>Metadata tombstone survives WorkRequest deletion; replay cannot restart a previously imported issue.</summary>
public sealed class ExternalIssueReceipt : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid? WorkRequestId { get; private set; }
    public string SourceHash { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }
    private ExternalIssueReceipt() { }
    public static ExternalIssueReceipt Create(Guid tenant, Guid project, Guid work, ExternalReference reference)
    {
        reference.Validate();
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            ProjectId = project,
            WorkRequestId = work,
            SourceHash = reference.SourceHash,
            CreatedUtc = DateTime.UtcNow
        };
    }
    public void DetachWorkRequest() => WorkRequestId = null;
}
