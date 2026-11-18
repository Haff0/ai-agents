using Hrm.Domain.Tasks;

namespace Hrm.Tests.Approvals;

public class ApprovalStateTests
{
    [Fact]
    public void RunningRequest_CanPauseAndResume_WithoutHoldingLease()
    {
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.MarkRunning("worker-1", DateTime.UtcNow.AddMinutes(5));
        request.AwaitApproval();
        Assert.Equal(WorkRequestStatus.AwaitingApproval, request.Status);
        Assert.Null(request.LeaseOwner);
        Assert.Null(request.LeaseExpiresUtc);
        request.ResumeAfterApproval();
        Assert.Equal(WorkRequestStatus.Running, request.Status);
    }

    [Fact]
    public void ApprovalRequiresPendingState_AndCannotBeAppliedTwice()
    {
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        Assert.Throws<InvalidOperationException>(() => request.ResumeAfterApproval());
        request.MarkRunning();
        request.AwaitApproval();
        request.ResumeAfterApproval();
        Assert.Throws<InvalidOperationException>(() => request.ResumeAfterApproval());
    }

    [Fact]
    public void RejectedOrCancelledApproval_IsTerminal()
    {
        var rejected = new WorkRequest(Guid.NewGuid(), "title", "description");
        rejected.MarkRunning();
        rejected.AwaitApproval();
        rejected.RejectApproval();
        Assert.Equal(WorkRequestStatus.Cancelled, rejected.Status);
        Assert.Throws<InvalidOperationException>(() => rejected.ResumeAfterApproval());

        var cancelled = new WorkRequest(Guid.NewGuid(), "title", "description");
        cancelled.MarkRunning();
        cancelled.AwaitApproval();
        cancelled.RequestCancel();
        Assert.Equal(WorkRequestStatus.Cancelled, cancelled.Status);
    }
}
