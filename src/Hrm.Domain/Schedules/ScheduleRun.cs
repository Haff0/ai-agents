using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Schedules;

public sealed class ScheduleRun : AggregateRoot<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ScheduleId { get; private set; }
    public Guid? WorkRequestId { get; private set; }
    public string TriggerKey { get; private set; } = "";
    public string Trigger { get; private set; } = "cron";
    public DateTime FiredUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime BudgetMonthUtc { get; private set; }
    public decimal BudgetCommittedUsd { get; private set; }
    public string Outcome { get; private set; } = "Queued";
    public string? Reason { get; private set; }
    public DateTime? FinishedUtc { get; private set; }

    private ScheduleRun() { }

    public ScheduleRun(Schedule schedule, string key, string trigger, DateTime fired, DateTime now)
    {
        Id = Guid.NewGuid();
        TenantId = schedule.TenantId;
        ProjectId = schedule.ProjectId;
        ScheduleId = schedule.Id;
        TriggerKey = key;
        Trigger = trigger;
        FiredUtc = fired;
        CreatedUtc = now;
        BudgetMonthUtc = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    public void AttachRequest(Guid requestId, decimal budget)
    {
        WorkRequestId = requestId;
        BudgetCommittedUsd = budget;
    }

    public void Finish(string outcome, string? reason, DateTime now)
    {
        if (FinishedUtc != null)
            return;
        Outcome = outcome;
        Reason = reason;
        FinishedUtc = now;
    }
}
