using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Schedules;

public sealed class Schedule : AggregateRoot<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Name { get; private set; } = "";
    public string CronExpression { get; private set; } = "";
    public string TimeZone { get; private set; } = "UTC";
    public string RequestTemplate { get; private set; } = "";
    public string RepoUrl { get; private set; } = "";
    public string Branch { get; private set; } = "main";
    public bool Enabled { get; private set; }
    public int ConcurrencyLimit { get; private set; } = 1;
    public decimal MaxBudgetPerRun { get; private set; }
    public decimal MaxBudgetPerMonth { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public DateTime? LastRunUtc { get; private set; }
    public DateTime? NextRunUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public DateTime? DeletedUtc { get; private set; }
    public long Revision { get; private set; } = 1;

    private Schedule() { }

    public Schedule(Guid id, Guid tenantId, Guid projectId, DateTime now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || projectId == Guid.Empty)
            throw new ArgumentException("Schedule identity is required.");
        Id = id;
        TenantId = tenantId;
        ProjectId = projectId;
        CreatedUtc = UpdatedUtc = now;
    }

    public void Configure(
        string name,
        string cron,
        string timeZone,
        string template,
        string repo,
        string branch,
        bool enabled,
        decimal perRun,
        decimal perMonth,
        DateTime? next,
        DateTime now
    )
    {
        if (
            DeletedUtc != null
            || string.IsNullOrWhiteSpace(name)
            || name.Length > 200
            || string.IsNullOrWhiteSpace(cron)
            || cron.Length > 128
            || timeZone.Length > 128
            || string.IsNullOrWhiteSpace(template)
            || template.Length > 16000
            || string.IsNullOrWhiteSpace(repo)
            || repo.Length > 2000
            || string.IsNullOrWhiteSpace(branch)
            || branch.Length > 255
            || perRun <= 0
            || perMonth < perRun
            || perMonth > 1000000m
        )
            throw new ArgumentException("Invalid schedule configuration.");
        var reenable = !Enabled && enabled;
        Name = name;
        CronExpression = cron;
        TimeZone = timeZone;
        RequestTemplate = template;
        RepoUrl = repo;
        Branch = branch;
        Enabled = enabled;
        MaxBudgetPerRun = perRun;
        MaxBudgetPerMonth = perMonth;
        NextRunUtc = enabled ? next : null;
        if (reenable)
            ConsecutiveFailures = 0;
        Touch(now);
    }

    public void Advance(DateTime firedUtc, DateTime? next, DateTime now)
    {
        LastRunUtc = firedUtc;
        NextRunUtc = Enabled ? next : null;
        Touch(now);
    }

    public void RecordResult(bool failed, DateTime now)
    {
        ConsecutiveFailures = failed ? checked(ConsecutiveFailures + 1) : 0;
        if (ConsecutiveFailures >= 3)
        {
            Enabled = false;
            NextRunUtc = null;
        }
        Touch(now);
    }

    public void Delete(DateTime now)
    {
        DeletedUtc = now;
        Enabled = false;
        NextRunUtc = null;
        Touch(now);
    }

    private void Touch(DateTime now)
    {
        UpdatedUtc = now;
        Revision = checked(Revision + 1);
    }
}
