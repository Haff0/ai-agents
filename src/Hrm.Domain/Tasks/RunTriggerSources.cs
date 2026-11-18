namespace Hrm.Domain.Tasks;

/// <summary>Nguồn trực tiếp của invocation, khác với UsageSource mô tả cách lấy số liệu token.</summary>
public static class RunTriggerSources
{
    public const int MaximumLength = 32;
    public const string Unknown = "unknown";
    public const string Api = "api";
    public const string Chat = "chat";
    public const string Schedule = "schedule";
    public const string PlanRun = "plan_run";
    public const string IssueIntake = "issue_intake";
    public const string ReviewRound = "review_round";
    public const string Repair = "repair";
    public const string Candidate = "candidate";
    public const string Triage = "triage";
    public const string Planner = "planner";

    public static bool IsValid(string? value) =>
        value
            is Unknown
                or Api
                or Chat
                or Schedule
                or PlanRun
                or IssueIntake
                or ReviewRound
                or Repair
                or Candidate
                or Triage
                or Planner;

    /// <summary>Event chỉ mang nguồn ban đầu, không được tự khai stage đặc thù.</summary>
    public static bool IsOrigin(string? value) =>
        value is Unknown or Api or Chat or Schedule or PlanRun or IssueIntake;
}
