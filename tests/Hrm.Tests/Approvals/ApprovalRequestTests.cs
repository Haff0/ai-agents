using Hrm.Domain.Tasks;

namespace Hrm.Tests.Approvals;

public sealed class ApprovalRequestTests
{
    private static (WorkRequest Request, ApprovalRequest Approval) NewPending()
    {
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.MarkRunning();
        var approval = ApprovalRequest.Create(
            request,
            ApprovalStage.Plan,
            "plan text",
            new[] { "complexity" },
            DateTime.UtcNow,
            TimeSpan.FromHours(24)
        );
        request.AwaitApproval();
        return (request, approval);
    }

    [Fact]
    public void ApprovalIsBoundToSnapshotAndIdempotent()
    {
        var (_, approval) = NewPending();
        Assert.Equal(ApprovalRequest.HashOf("plan text"), approval.SnapshotHash);
        Assert.Throws<InvalidOperationException>(() =>
            approval.Decide("outdated", "reviewer", true, null, DateTime.UtcNow)
        );
        Assert.True(
            approval.Decide(approval.SnapshotHash, "reviewer", true, null, DateTime.UtcNow)
        );
        Assert.False(
            approval.Decide(approval.SnapshotHash, "reviewer", true, null, DateTime.UtcNow)
        );
        Assert.Throws<InvalidOperationException>(() =>
            approval.Decide(approval.SnapshotHash, "another", false, null, DateTime.UtcNow)
        );
    }

    [Fact]
    public void RejectAndExpiryCannotBeApprovedAfterwards()
    {
        var (_, rejected) = NewPending();
        rejected.Decide(rejected.SnapshotHash, "reviewer", false, "unsafe", DateTime.UtcNow);
        Assert.Equal(ApprovalDecision.Rejected, rejected.Decision);
        Assert.Throws<InvalidOperationException>(() =>
            rejected.Decide(rejected.SnapshotHash, "reviewer", true, null, DateTime.UtcNow)
        );

        var (_, expired) = NewPending();
        Assert.True(expired.Expire(expired.ExpiresUtc));
        Assert.False(expired.Expire(expired.ExpiresUtc.AddDays(1)));
        Assert.Throws<InvalidOperationException>(() =>
            expired.Decide(expired.SnapshotHash, "reviewer", true, null, DateTime.UtcNow)
        );
    }
}
