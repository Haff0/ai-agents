using System.Text;

namespace Hrm.Infrastructure.Persistence.Rls;

/// <summary>
/// Script Row-Level Security cho Postgres (lớp phòng thủ thứ hai sau global query filter của EF). Idempotent: chạy lại an toàn.
/// Policy so sánh cột tenant với <c>app.tenant_id</c> (đặt mỗi kết nối bởi <see cref="TenantSessionInterceptor"/>);
/// <c>app.bypass_rls = 'on'</c> chỉ dành cho ngữ cảnh hệ thống. Thiếu cả hai → không thấy dòng nào (fail-closed).
/// </summary>
public static class RowLevelSecuritySql
{
    public const string TenantSetting = "app.tenant_id";
    public const string BypassSetting = "app.bypass_rls";
    public const string PolicyName = "hrm_tenant_isolation";

    /// <summary>Bảng và cột chứa tenant.</summary>
    public static readonly IReadOnlyList<(string Table, string TenantColumn)> Tables = new[]
    {
        ("ChatBindings", "TenantId"),
        ("ChatGrants", "TenantId"),
        ("ChatConversations", "TenantId"),
        ("ChatTurns", "TenantId"),
        ("ChatReplies", "TenantId"),
        ("ChatTenantLeases", "TenantId"),
        ("EvaluationExperiments", "TenantId"),
        ("WorkRequests", "TenantId"),
        ("IssueQueueJobs", "TenantId"),
        ("ExternalIssueReceipts", "TenantId"),
        ("ApprovalRequests", "TenantId"),
        ("AgentRuns", "TenantId"),
        ("RunArtifacts", "TenantId"),
        ("ProjectMemoryNotes", "TenantId"),
        ("PlanPreviews", "TenantId"),
        ("Schedules", "TenantId"),
        ("ScheduleRuns", "TenantId"),
        ("LayaShadowLogs", "TenantId"),
        ("RepairAttempts", "TenantId"),
        ("CandidateRuns", "TenantId"),
        ("DispatchReports", "TenantId"),
        ("PlanRuns", "TenantId"),
        ("PlanRunDags", "TenantId"),
        ("PackageRuns", "TenantId"),
        ("PlanRunEvents", "TenantId"),
        ("ReviewRounds", "TenantId"),
        ("WorkRequestRepos", "TenantId"),
        ("ReviewReceipts", "TenantId"),
        ("RoutingDecisionLogs", "TenantId"),
        ("AuditEntries", "TenantId"),
        ("Projects", "TenantId"),
        ("ProjectMembers", "TenantId"),
        ("NotificationSubscriptions", "TenantId"),
        ("NotificationDeliveries", "TenantId"),
        ("Budgets", "TenantId"),
        ("CostRollups", "TenantId"),
        ("CostPolicies", "TenantId"),
        ("CostAlerts", "TenantId"),
        ("CostRollupCoverages", "TenantId"),
        ("CostForecastAlerts", "TenantId"),
        ("CostAnomalyAlerts", "TenantId"),
        ("CostAlertLifecycles", "TenantId"),
        ("CostBrakes", "TenantId"),
        ("CodeIndexJobs", "TenantId"),
        ("CodeIndexStates", "TenantId"),
        ("Tenants", "Id"),
    };

    /// <param name="force">
    /// true (mặc định): FORCE ROW LEVEL SECURITY để áp cả cho chủ sở hữu bảng (app thường kết nối bằng chính user tạo bảng).
    /// Superuser và role có BYPASSRLS luôn bỏ qua RLS: app phải kết nối bằng role không có hai quyền đó.
    /// </param>
    public static string EnableScript(bool force = true)
    {
        var sb = new StringBuilder();
        foreach (var (table, column) in Tables)
        {
            var predicate =
                $"current_setting('{BypassSetting}', true) = 'on' "
                + $"OR \"{column}\" = NULLIF(current_setting('{TenantSetting}', true), '')::uuid";

            sb.AppendLine($"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY;");
            if (force)
                sb.AppendLine($"ALTER TABLE \"{table}\" FORCE ROW LEVEL SECURITY;");
            sb.AppendLine($"DROP POLICY IF EXISTS {PolicyName} ON \"{table}\";");
            sb.AppendLine(
                $"CREATE POLICY {PolicyName} ON \"{table}\" USING ({predicate}) WITH CHECK ({predicate});"
            );
        }
        return sb.ToString();
    }

    public static string DisableScript()
    {
        var sb = new StringBuilder();
        foreach (var (table, _) in Tables)
        {
            sb.AppendLine($"DROP POLICY IF EXISTS {PolicyName} ON \"{table}\";");
            sb.AppendLine($"ALTER TABLE \"{table}\" NO FORCE ROW LEVEL SECURITY;");
            sb.AppendLine($"ALTER TABLE \"{table}\" DISABLE ROW LEVEL SECURITY;");
        }
        return sb.ToString();
    }
}
