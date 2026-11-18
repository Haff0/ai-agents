namespace Hrm.Domain.Tasks;

public enum WorkRequestStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelling,
    Cancelled,
    AwaitingApproval,
}
