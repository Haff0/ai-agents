using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Projects;

/// <summary>Kiểm tra cấu hình project so với trần hệ thống và gộp thành giá trị hiệu lực (project chỉ được siết chặt).</summary>
public sealed class ProjectSettingsService
{
    private readonly SystemLimitsOptions _limits;
    private readonly Hrm.Application.Abstractions.Guardrails.ChangePolicy _guardrails;

    public ProjectSettingsService(
        IOptions<TenancyOptions> options,
        IOptions<Hrm.Application.Abstractions.Guardrails.ChangePolicy>? guardrails = null
    )
    {
        _limits = options.Value.Limits;
        _guardrails = guardrails?.Value ?? new();
    }

    /// <summary>Lỗi khi cấu hình nới lỏng hơn trần hệ thống hoặc giá trị vô nghĩa. Rỗng = hợp lệ.</summary>
    public IReadOnlyList<string> Validate(ProjectSettings s)
    {
        var errors = new List<string>();

        if (s.SchemaVersion != ProjectSettings.CurrentSchemaVersion)
            errors.Add($"schemaVersion must be {ProjectSettings.CurrentSchemaVersion}.");

        if (s.Routing is { } r)
            ValidateRouting(r, errors);
        if (s.Quota is { } q)
            ValidateQuota(q, errors);

        if (s.Sandbox is { AllowNetwork: true } && !_limits.AllowNetwork)
            errors.Add(
                "sandbox.allowNetwork cannot be enabled: the system does not allow network access."
            );

        if (
            s.Git?.Provider is { } provider
            && (
                provider.Length is 0 or > 64
                || provider.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
            )
        )
            errors.Add("git.provider must be 1-64 characters of letters, digits, '-', '_' or '.'.");

        if (s.Guardrails is { } guard)
            ValidateGuardrails(guard, errors);

        return errors;
    }

    private void ValidateRouting(RoutingSettings r, List<string> errors)
    {
        ValidateList("routing.allowedClis", r.AllowedClis, _limits.AllowedClis, errors);
        ValidateList("routing.allowedModels", r.AllowedModels, _limits.AllowedModels, errors);
        if (r.MaxTier is not { } tier)
            return;
        if (!Enum.IsDefined(tier))
            errors.Add("routing.maxTier is not a valid tier.");
        else if (tier > _limits.MaxTier)
            errors.Add($"routing.maxTier {tier} exceeds the system ceiling {_limits.MaxTier}.");
    }

    private void ValidateQuota(QuotaSettings q, List<string> errors)
    {
        ValidateCount(
            "quota.maxConcurrentRuns",
            q.MaxConcurrentRuns,
            _limits.MaxConcurrentRunsPerProject,
            errors
        );
        ValidateCount(
            "quota.maxRequestsPerDay",
            q.MaxRequestsPerDay,
            _limits.MaxRequestsPerDayPerProject,
            errors
        );
        ValidateCount(
            "quota.maxQueuedRequests",
            q.MaxQueuedRequests,
            _limits.MaxQueuedPerProject,
            errors
        );
        if (q.MonthlyBudgetUsd is not { } budget)
            return;
        if (budget < 0)
            errors.Add("quota.monthlyBudgetUsd must not be negative.");
        else if (_limits.MaxMonthlyBudgetUsd is { } maxBudget && budget > maxBudget)
            errors.Add($"quota.monthlyBudgetUsd {budget} exceeds the system ceiling {maxBudget}.");
    }

    /// <summary>Giới hạn guardrail của project phải dương, không nới hơn hệ thống, và mẫu đường dẫn phải là glob tương đối trong repository.</summary>
    private void ValidateGuardrails(
        Hrm.Application.Abstractions.Guardrails.ProjectChangePolicy guard,
        List<string> errors
    )
    {
        if (
            new[]
            {
                guard.MaxFilesChanged,
                guard.MaxLinesChanged,
                guard.MaxFileSizeKb,
                guard.MaxDiffSizeKb,
            }.Any(v => v is < 1)
        )
            errors.Add("guardrails limits must be positive.");
        if (
            guard.MaxFilesChanged > _guardrails.MaxFilesChanged
            || guard.MaxLinesChanged > _guardrails.MaxLinesChanged
            || guard.MaxFileSizeKb > _guardrails.MaxFileSizeKb
            || guard.MaxDiffSizeKb > _guardrails.MaxDiffSizeKb
            || guard.DenyBinary == false && _guardrails.DenyBinary
        )
            errors.Add("guardrails cannot loosen the system limits.");
        foreach (
            var pattern in (guard.AllowedPaths ?? new())
                .Concat(guard.DeniedPaths)
                .Concat(guard.ProtectedPaths)
        )
            if (
                string.IsNullOrWhiteSpace(pattern)
                || pattern.StartsWith('/')
                || pattern.Contains('\\')
                || pattern.Split('/').Contains("..")
            )
                errors.Add("guardrails paths must be repository-relative globs.");
    }

    /// <summary>Gộp cấu hình project với trần hệ thống. Luôn cho kết quả không lỏng hơn trần, kể cả khi trần bị hạ sau khi project lưu cấu hình.</summary>
    public EffectiveProjectSettings Resolve(ProjectSettings? s)
    {
        var routing = s?.Routing;
        var quota = s?.Quota;

        var maxTier = routing?.MaxTier is { } t && t < _limits.MaxTier ? t : _limits.MaxTier;

        return new EffectiveProjectSettings(
            AllowedClis: Intersect(routing?.AllowedClis, _limits.AllowedClis),
            AllowedModels: Intersect(routing?.AllowedModels, _limits.AllowedModels),
            MaxTier: maxTier,
            MaxConcurrentRuns: Tighter(
                quota?.MaxConcurrentRuns,
                _limits.MaxConcurrentRunsPerProject
            ),
            MaxRequestsPerDay: Tighter(
                quota?.MaxRequestsPerDay,
                _limits.MaxRequestsPerDayPerProject
            ),
            MaxQueuedRequests: Tighter(quota?.MaxQueuedRequests, _limits.MaxQueuedPerProject),
            MonthlyBudgetUsd: TighterDecimal(quota?.MonthlyBudgetUsd, _limits.MaxMonthlyBudgetUsd),
            AllowNetwork: _limits.AllowNetwork
                && (s?.Sandbox?.AllowNetwork ?? _limits.AllowNetwork),
            RequireHumanApproval: s?.Review?.RequireHumanApproval ?? false,
            RequireIndependentReview: s?.Review?.RequireIndependentReview ?? false,
            GitProvider: s?.Git?.Provider,
            OpenPullRequest: s?.Git?.OpenPullRequest ?? false
        )
        {
            Guardrails = s?.Guardrails,
        };
    }

    /// <summary>Đọc JSON đã lưu rồi gộp; lỗi đọc KHÔNG ném (dùng để hiển thị) mà trả về cấu hình mặc định kèm thông báo.</summary>
    public (
        ProjectSettings? Settings,
        EffectiveProjectSettings Effective,
        string? Error
    ) TryResolve(string? json)
    {
        if (!ProjectSettingsCodec.TryParse(json, out var settings, out var error))
            return (null, Resolve(null), error);
        return (settings, Resolve(settings), null);
    }

    /// <summary>Cho thời gian chạy: cấu hình hỏng → <see cref="ProjectConfigurationException"/> (fail-closed).</summary>
    public EffectiveProjectSettings ResolveForRun(string? json)
    {
        try
        {
            var settings = ProjectSettingsCodec.Parse(json);
            if (settings.Guardrails is not null)
            {
                // Stored limits may exceed a newly lowered ceiling; the evaluator clamps them at runtime.
                var g = settings.Guardrails;
                if (
                    new[]
                    {
                        g.MaxFilesChanged,
                        g.MaxLinesChanged,
                        g.MaxFileSizeKb,
                        g.MaxDiffSizeKb,
                    }.Any(v => v is < 1)
                )
                    throw new ProjectSettingsException("Invalid project guardrails configuration.");
            }
            return Resolve(settings);
        }
        catch (ProjectSettingsException ex)
        {
            throw new ProjectConfigurationException(
                $"Project settings are invalid: {ex.Message}",
                ex
            );
        }
    }

    private static void ValidateList(
        string field,
        List<string>? requested,
        List<string>? allowed,
        List<string> errors
    )
    {
        if (requested is null)
            return;
        if (requested.Count == 0)
        {
            errors.Add($"{field} must not be empty (omit it to inherit).");
            return;
        }
        if (requested.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add($"{field} must not contain blank entries.");
            return;
        }
        if (allowed is null)
            return;
        foreach (
            var item in requested.Where(i => !allowed.Contains(i, StringComparer.OrdinalIgnoreCase))
        )
            errors.Add($"{field}: '{item}' is not allowed by the system.");
    }

    private static void ValidateCount(string field, int? value, int? ceiling, List<string> errors)
    {
        if (value is not { } v)
            return;
        if (v < 1)
            errors.Add($"{field} must be at least 1.");
        else if (ceiling is { } c && v > c)
            errors.Add($"{field} {v} exceeds the system ceiling {c}.");
    }

    private static IReadOnlyList<string>? Intersect(List<string>? project, List<string>? system)
    {
        if (project is null)
            return system?.ToList();
        if (system is null)
            return project.ToList();
        return project.Where(p => system.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    private static int? Tighter(int? project, int? system) =>
        (project, system) switch
        {
            (null, _) => system,
            (_, null) => project,
            var (p, s) => Math.Min(p!.Value, s!.Value),
        };

    private static decimal? TighterDecimal(decimal? project, decimal? system) =>
        (project, system) switch
        {
            (null, _) => system,
            (_, null) => project,
            var (p, s) => Math.Min(p!.Value, s!.Value),
        };
}

/// <summary>Chính sách hiệu lực của project dùng lúc chạy (Worker/executor).</summary>
public interface IProjectPolicyProvider
{
    /// <exception cref="Hrm.Application.Abstractions.Tenancy.ProjectNotFoundException">Project không có trong tenant hiện tại.</exception>
    /// <exception cref="ProjectConfigurationException">Cấu hình project hỏng.</exception>
    Task<EffectiveProjectSettings> GetEffectiveAsync(Guid projectId, CancellationToken ct);
}

public sealed class ProjectPolicyProvider : IProjectPolicyProvider
{
    private readonly IProjectRepository _projects;
    private readonly ProjectSettingsService _settings;

    public ProjectPolicyProvider(IProjectRepository projects, ProjectSettingsService settings)
    {
        _projects = projects;
        _settings = settings;
    }

    public async Task<EffectiveProjectSettings> GetEffectiveAsync(
        Guid projectId,
        CancellationToken ct
    )
    {
        var project = await _projects.GetAsync(projectId, ct);
        if (project is null)
        {
            // Project mặc định có thể chưa có hàng (DB cũ chưa seed): dùng trần hệ thống thay vì chặn dữ liệu cũ.
            if (projectId == Hrm.Domain.Tenancy.DefaultIds.ProjectId)
                return _settings.Resolve(null);
            throw new ProjectNotFoundException(projectId);
        }
        return _settings.ResolveForRun(project.SettingsJson);
    }
}
