using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Projects;

/// <summary>Vượt hạn mức (project hoặc tenant). API trả 429 kèm Retry-After khi biết thời điểm thử lại.</summary>
public sealed class QuotaExceededException : Exception
{
    public const string Code = "QuotaExceeded";

    public TimeSpan? RetryAfter { get; }

    public QuotaExceededException(string message, TimeSpan? retryAfter = null)
        : base(message)
    {
        RetryAfter = retryAfter;
    }
}

/// <summary>Kiểm tra hạn mức lúc nhận request (chặn sớm, trước khi vào hàng đợi).</summary>
public interface IProjectQuota
{
    /// <summary>Request mới: giới hạn theo ngày + độ dài hàng đợi của project và tenant.</summary>
    /// <exception cref="QuotaExceededException"/>
    Task EnsureCanCreateAsync(Project project, CancellationToken ct);

    /// <summary>Đưa lại request vào hàng đợi (retry Requeue): chỉ giới hạn độ dài hàng đợi.</summary>
    /// <exception cref="QuotaExceededException"/>
    Task EnsureCanQueueAsync(Project project, CancellationToken ct);
}

public sealed class ProjectQuota : IProjectQuota
{
    private readonly IWorkRequestQueries _queries;
    private readonly ProjectSettingsService _settings;
    private readonly SystemLimitsOptions _limits;
    private readonly TimeProvider _time;

    public ProjectQuota(
        IWorkRequestQueries queries,
        ProjectSettingsService settings,
        IOptions<TenancyOptions> options,
        TimeProvider? time = null
    )
    {
        _queries = queries;
        _settings = settings;
        _limits = options.Value.Limits;
        _time = time ?? TimeProvider.System;
    }

    public async Task EnsureCanCreateAsync(Project project, CancellationToken ct)
    {
        var effective = _settings.ResolveForRun(project.SettingsJson);

        if (effective.MaxRequestsPerDay is { } perDay)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var startOfDay = now.Date;
            var created = await _queries.CountCreatedSinceAsync(project.Id, startOfDay, ct);
            if (created >= perDay)
                throw new QuotaExceededException(
                    $"Project '{project.Name}' reached its limit of {perDay} request(s) per day.",
                    startOfDay.AddDays(1) - now
                );
        }

        await EnsureQueueCapacityAsync(project, effective, ct);
    }

    public async Task EnsureCanQueueAsync(Project project, CancellationToken ct) =>
        await EnsureQueueCapacityAsync(project, _settings.ResolveForRun(project.SettingsJson), ct);

    private async Task EnsureQueueCapacityAsync(
        Project project,
        EffectiveProjectSettings effective,
        CancellationToken ct
    )
    {
        if (
            effective.MaxQueuedRequests is { } perProject
            && await _queries.CountQueuedAsync(project.Id, ct) >= perProject
        )
            throw new QuotaExceededException(
                $"Project '{project.Name}' already has {perProject} queued request(s); wait for some to start.",
                TimeSpan.FromSeconds(30)
            );

        if (
            _limits.MaxQueuedPerTenant is { } perTenant
            && await _queries.CountQueuedAsync(null, ct) >= perTenant
        )
            throw new QuotaExceededException(
                $"The tenant already has {perTenant} queued request(s); wait for some to start.",
                TimeSpan.FromSeconds(30)
            );
    }
}

public sealed record AdmissionDecision(bool Admitted, string? Reason = null)
{
    public static AdmissionDecision Allow { get; } = new(true);
}

/// <summary>
/// Kiểm soát khi Worker nhặt request: số run đồng thời tối đa theo project và theo tenant. Không admit thì request được
/// hoãn (đưa xuống cuối hàng đợi) để request của tenant khác không bị đói. Là giới hạn mềm khi nhiều Worker cùng kiểm tra.
/// </summary>
public interface IRunAdmission
{
    Task<AdmissionDecision> TryAdmitAsync(WorkRequest request, CancellationToken ct);
}

public sealed class RunAdmission : IRunAdmission
{
    private readonly IWorkRequestQueries _queries;
    private readonly IProjectPolicyProvider _policies;
    private readonly SystemLimitsOptions _limits;
    private readonly TimeProvider _time;

    public RunAdmission(
        IWorkRequestQueries queries,
        IProjectPolicyProvider policies,
        IOptions<TenancyOptions> options,
        TimeProvider? time = null
    )
    {
        _queries = queries;
        _policies = policies;
        _limits = options.Value.Limits;
        _time = time ?? TimeProvider.System;
    }

    public async Task<AdmissionDecision> TryAdmitAsync(WorkRequest request, CancellationToken ct)
    {
        int? projectCap;
        try
        {
            projectCap = (
                await _policies.GetEffectiveAsync(request.ProjectId, ct)
            ).MaxConcurrentRuns;
        }
        catch (Exception ex) when (ex is ProjectNotFoundException or ProjectConfigurationException)
        {
            // Cấu hình hỏng: để executor kết thúc request với lý do rõ ràng thay vì hoãn mãi.
            return AdmissionDecision.Allow;
        }

        var tenantCap = _limits.MaxConcurrentRunsPerTenant;
        if (projectCap is null && tenantCap is null)
            return AdmissionDecision.Allow;

        // Run bị bỏ rơi (worker chết) không được giữ chỗ mãi.
        var cutoff = _time
            .GetUtcNow()
            .UtcDateTime.AddMinutes(-Math.Max(1, _limits.StaleRunMinutes));

        if (
            projectCap is { } pc
            && await _queries.CountRunningAsync(request.ProjectId, cutoff, ct) >= pc
        )
            return new AdmissionDecision(false, $"project concurrency limit ({pc}) reached");

        if (tenantCap is { } tc && await _queries.CountRunningAsync(null, cutoff, ct) >= tc)
            return new AdmissionDecision(false, $"tenant concurrency limit ({tc}) reached");

        return AdmissionDecision.Allow;
    }
}
