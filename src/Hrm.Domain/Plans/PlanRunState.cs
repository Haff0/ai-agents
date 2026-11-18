namespace Hrm.Domain.Plans;

public enum PlanRunState
{
    Draft,
    AwaitingApproval,
    Approved,
    Running,
    Paused,
    Integrating,
    Completed,
    Failed,
    Cancelled,
}

public enum PlanSourceKind
{
    /// <summary>Tệp plan trong repo của project tại một commit cố định.</summary>
    Repo,

    /// <summary>Nội dung plan do người dùng gửi lên.</summary>
    Content,
}

public enum PlanDagOrigin
{
    Rules,
    Llm,
    Human,
}

public enum PackageRunState
{
    Pending,
    Running,
    Accepted,
    Rejected,
    Failed,
    Blocked,
    Skipped,
    Cancelled,
}

public static class PlanRunStates
{
    private static readonly Dictionary<PlanRunState, PlanRunState[]> Allowed = new()
    {
        [PlanRunState.Draft] = [PlanRunState.AwaitingApproval, PlanRunState.Cancelled],
        [PlanRunState.AwaitingApproval] =
        [
            PlanRunState.Approved,
            PlanRunState.Draft,
            PlanRunState.Cancelled,
        ],
        [PlanRunState.Approved] =
        [
            PlanRunState.Running,
            PlanRunState.Draft,
            PlanRunState.Failed,
            PlanRunState.Cancelled,
        ],
        [PlanRunState.Running] =
        [
            PlanRunState.Paused,
            PlanRunState.Integrating,
            PlanRunState.AwaitingApproval,
            PlanRunState.Failed,
            PlanRunState.Cancelled,
        ],
        [PlanRunState.Paused] =
        [
            PlanRunState.Running,
            PlanRunState.AwaitingApproval,
            PlanRunState.Failed,
            PlanRunState.Cancelled,
        ],
        [PlanRunState.Integrating] =
        [
            PlanRunState.Completed,
            PlanRunState.Failed,
            PlanRunState.Cancelled,
        ],
    };

    public static bool IsTerminal(PlanRunState state) =>
        state is PlanRunState.Completed or PlanRunState.Failed or PlanRunState.Cancelled;

    public static bool CanTransition(PlanRunState from, PlanRunState to) =>
        Allowed.TryGetValue(from, out var next) && next.Contains(to);
}
