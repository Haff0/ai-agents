using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Domain.Employees;
using Hrm.Domain.Evaluation;
using Hrm.Domain.Indexing;
using Hrm.Domain.Laya;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Audit;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext
{
    private readonly ITenantContext _tenant;

    public DbSet<EvaluationExperiment> EvaluationExperiments => Set<EvaluationExperiment>();
    public DbSet<Hrm.Domain.Diagnostics.RunArtifact> RunArtifacts =>
        Set<Hrm.Domain.Diagnostics.RunArtifact>();
    public DbSet<Hrm.Domain.Memory.ProjectMemoryNote> ProjectMemoryNotes =>
        Set<Hrm.Domain.Memory.ProjectMemoryNote>();
    public DbSet<Hrm.Domain.Preview.PlanPreview> PlanPreviews =>
        Set<Hrm.Domain.Preview.PlanPreview>();
    public DbSet<Hrm.Domain.Schedules.Schedule> Schedules => Set<Hrm.Domain.Schedules.Schedule>();
    public DbSet<Hrm.Domain.Schedules.ScheduleRun> ScheduleRuns =>
        Set<Hrm.Domain.Schedules.ScheduleRun>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<WorkRequest> WorkRequests => Set<WorkRequest>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<Hrm.Domain.Issues.IssueQueueJob> IssueQueueJobs =>
        Set<Hrm.Domain.Issues.IssueQueueJob>();
    public DbSet<Hrm.Domain.Issues.ExternalIssueReceipt> ExternalIssueReceipts =>
        Set<Hrm.Domain.Issues.ExternalIssueReceipt>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<RepairAttempt> RepairAttempts => Set<RepairAttempt>();
    public DbSet<CandidateRun> CandidateRuns => Set<CandidateRun>();
    public DbSet<DispatchReportRecord> DispatchReports => Set<DispatchReportRecord>();
    public DbSet<Hrm.Domain.Plans.PlanRun> PlanRuns => Set<Hrm.Domain.Plans.PlanRun>();
    public DbSet<Hrm.Domain.Plans.PlanRunDag> PlanRunDags => Set<Hrm.Domain.Plans.PlanRunDag>();
    public DbSet<Hrm.Domain.Plans.PackageRun> PackageRuns => Set<Hrm.Domain.Plans.PackageRun>();
    public DbSet<Hrm.Domain.Plans.PlanRunEvent> PlanRunEvents => Set<Hrm.Domain.Plans.PlanRunEvent>();
    public DbSet<Hrm.Domain.Repositories.WorkRequestRepo> WorkRequestRepos =>
        Set<Hrm.Domain.Repositories.WorkRequestRepo>();
    public DbSet<ReviewRound> ReviewRounds => Set<ReviewRound>();
    public DbSet<ReviewReceipt> ReviewReceipts => Set<ReviewReceipt>();
    public DbSet<RoutingDecisionLog> RoutingDecisionLogs => Set<RoutingDecisionLog>();
    public DbSet<LayaShadowLog> LayaShadowLogs => Set<LayaShadowLog>();
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<NotificationSubscription> NotificationSubscriptions =>
        Set<NotificationSubscription>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<CostRollup> CostRollups => Set<CostRollup>();
    public DbSet<CostPolicy> CostPolicies => Set<CostPolicy>();
    public DbSet<CostAlert> CostAlerts => Set<CostAlert>();
    public DbSet<CostRollupCoverage> CostRollupCoverages => Set<CostRollupCoverage>();
    public DbSet<CostForecastAlert> CostForecastAlerts => Set<CostForecastAlert>();
    public DbSet<CostAnomalyAlert> CostAnomalyAlerts => Set<CostAnomalyAlert>();
    public DbSet<CostAlertLifecycle> CostAlertLifecycles => Set<CostAlertLifecycle>();
    public DbSet<CostBrake> CostBrakes => Set<CostBrake>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<CodeIndexJob> CodeIndexJobs => Set<CodeIndexJob>();
    public DbSet<CodeIndexState> CodeIndexStates => Set<CodeIndexState>();

    /// <param name="tenant">
    /// Danh tính gọi. DI luôn cấp context theo scope (mặc định không tenant = không thấy gì). Chỉ khi tạo tay không truyền
    /// (test, công cụ nội bộ) mới rơi về <see cref="SystemTenantContext"/> (bỏ qua lọc).
    /// </param>
    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext? tenant = null)
        : base(options)
    {
        _tenant = tenant ?? SystemTenantContext.Instance;
    }

    // Hai thuộc tính này được global query filter tham chiếu; EF biến chúng thành tham số theo từng instance context.
    private Guid? CurrentTenantId => _tenant.TenantId;
    private bool BypassTenantFilter => _tenant.IsSystem;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ApplyReviewAndScheduleFilters(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        ApplyWorkloadFilters(modelBuilder);
        ApplyTenantAndCostFilters(modelBuilder);
    }

    // Ba nhóm filter tenant tách theo miền; thứ tự gọi (và việc ApplyConfigurations nằm giữa nhóm 1 và 2) giữ nguyên.
    private void ApplyReviewAndScheduleFilters(ModelBuilder modelBuilder)
    {
        modelBuilder
            .Entity<ReviewRound>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<ReviewReceipt>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CandidateRun>()
            .HasQueryFilter(c => BypassTenantFilter || c.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<DispatchReportRecord>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
modelBuilder.Entity<Hrm.Domain.Plans.PlanRun>().HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);        modelBuilder.Entity<Hrm.Domain.Plans.PlanRunDag>().HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);        modelBuilder.Entity<Hrm.Domain.Plans.PackageRun>().HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);        modelBuilder.Entity<Hrm.Domain.Plans.PlanRunEvent>().HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Schedules.Schedule>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Schedules.ScheduleRun>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Repositories.WorkRequestRepo>()
            .HasQueryFilter(r => BypassTenantFilter || r.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatBinding>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatGrant>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatConversation>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatTurn>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatReply>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Chat.ChatTenantLease>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
    }

    private void ApplyWorkloadFilters(ModelBuilder modelBuilder)
    {
        modelBuilder
            .Entity<Hrm.Domain.Preview.PlanPreview>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Memory.ProjectMemoryNote>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Diagnostics.RunArtifact>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Issues.IssueQueueJob>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Hrm.Domain.Issues.ExternalIssueReceipt>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);

        modelBuilder
            .Entity<EvaluationExperiment>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<ApprovalRequest>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<WorkRequest>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<RepairAttempt>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<AgentRun>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<RoutingDecisionLog>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<LayaShadowLog>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
    }

    private void ApplyTenantAndCostFilters(ModelBuilder modelBuilder)
    {
        modelBuilder
            .Entity<Project>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<ProjectMember>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<NotificationSubscription>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<NotificationDelivery>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostRollup>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostPolicy>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostAlert>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostRollupCoverage>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostForecastAlert>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostAnomalyAlert>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostAlertLifecycle>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CostBrake>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Budget>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<Tenant>()
            .HasQueryFilter(x => BypassTenantFilter || x.Id == CurrentTenantId);
        modelBuilder
            .Entity<AuditEntry>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CodeIndexJob>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
        modelBuilder
            .Entity<CodeIndexState>()
            .HasQueryFilter(x => BypassTenantFilter || x.TenantId == CurrentTenantId);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceImmutableTenantBeforeDetection();
        EnforceAuditAppendOnly();
        EnforceTenantOnWrite();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default
    )
    {
        EnforceImmutableTenantBeforeDetection();
        EnforceAuditAppendOnly();
        EnforceTenantOnWrite();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceImmutableTenantBeforeDetection()
    {
        if (_tenant.IsSystem)
            return;
        // Composite tenant foreign keys make TenantId a key. Preserve the tenant error contract before EF's
        // implicit DetectChanges rejects a modified key with its generic InvalidOperationException.
        var detect = ChangeTracker.AutoDetectChangesEnabled;
        try
        {
            ChangeTracker.AutoDetectChangesEnabled = false;
            foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
                if (
                    entry.State != EntityState.Added
                    && !Equals(
                        entry.Property(nameof(ITenantScoped.TenantId)).OriginalValue,
                        entry.Entity.TenantId
                    )
                )
                    throw new TenantIsolationException(
                        $"TenantId of {entry.Metadata.ClrType.Name} must not change."
                    );
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = detect;
        }
    }

    private bool _auditPurgeInProgress;

    /// <summary>
    /// Nhật ký audit là chỉ-thêm (plan 025): dòng đã ghi không bao giờ được sửa, và chỉ <see cref="PurgeAuditEntriesOlderThanAsync"/>
    /// (job dọn theo tuổi) mới được xoá. Chặn ở đây để KHÔNG đường nào qua DbContext (repository, handler, mã tương lai) làm được.
    /// </summary>
    private void EnforceAuditAppendOnly()
    {
        foreach (var entry in ChangeTracker.Entries<AuditEntry>())
        {
            if (
                entry.State == EntityState.Modified
                || (entry.State == EntityState.Deleted && !_auditPurgeInProgress)
            )
                throw new AuditImmutableException(entry.Entity.Id, entry.State);
        }
    }

    /// <summary>
    /// Đường xoá DUY NHẤT của bảng AuditEntries: các dòng cũ hơn <paramref name="cutoffUtc"/>. Chỉ dùng được ở ngữ cảnh hệ thống
    /// (job dọn của Worker); dòng còn trong thời hạn giữ không bao giờ bị đụng tới.
    /// </summary>
    internal async Task<int> PurgeAuditEntriesOlderThanAsync(
        DateTime cutoffUtc,
        CancellationToken ct
    )
    {
        if (!_tenant.IsSystem)
            throw new InvalidOperationException("Audit retention requires the system context.");

        var expired = AuditEntries.Where(x => x.OccurredUtc < cutoffUtc);
        if (Database.IsRelational())
            return await expired.ExecuteDeleteAsync(ct);

        // Provider không quan hệ (InMemory, chỉ test): xoá qua change tracker với cờ dọn bật tạm thời.
        var rows = await expired.ToListAsync(ct);
        _auditPurgeInProgress = true;
        try
        {
            AuditEntries.RemoveRange(rows);
            await SaveChangesAsync(ct);
        }
        finally
        {
            _auditPurgeInProgress = false;
        }
        return rows.Count;
    }

    /// <summary>
    /// Lớp chặn ghi chéo tenant (bổ sung cho filter đọc): thực thể thêm/sửa/xoá phải thuộc tenant của context,
    /// và không được đổi TenantId của bản ghi đã có.
    /// </summary>
    private void EnforceTenantOnWrite()
    {
        if (_tenant.IsSystem)
            return;

        foreach (var entry in ChangeTracker.Entries())
        {
            if (
                entry.State
                is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)
            )
                continue;

            switch (entry.Entity)
            {
                case ITenantScoped scoped:
                    EnforceScopedWrite(entry, scoped);
                    break;
                case Tenant tenant:
                    if (_tenant.TenantId != tenant.Id)
                        throw new TenantIsolationException(
                            $"Refusing to write tenant {tenant.Id} from tenant context {_tenant.TenantId?.ToString() ?? "(none)"}."
                        );
                    break;
            }
        }
    }

    private void EnforceScopedWrite(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        ITenantScoped scoped
    )
    {
        if (_tenant.TenantId is not { } tenantId || scoped.TenantId != tenantId)
            throw new TenantIsolationException(
                $"Refusing to write {entry.Metadata.ClrType.Name} of tenant {scoped.TenantId} from tenant context {_tenant.TenantId?.ToString() ?? "(none)"}."
            );
        if (entry.State != EntityState.Modified)
            return;
        var p = entry.Property(nameof(ITenantScoped.TenantId));
        if (p.IsModified && !Equals(p.OriginalValue, p.CurrentValue))
            throw new TenantIsolationException(
                $"TenantId of {entry.Metadata.ClrType.Name} must not change."
            );
    }
}
