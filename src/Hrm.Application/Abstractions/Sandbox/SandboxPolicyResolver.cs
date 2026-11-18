using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Sandbox;

/// <summary>
/// Gợi ý từ nơi gọi (executor) cho việc chọn hồ sơ cô lập. Không bắt buộc: thiếu ⇒ hồ sơ standard, tier T1.
/// </summary>
/// <param name="Tier">Tier đã định tuyến của run (quyết định mức CPU/RAM/đĩa).</param>
/// <param name="SensitiveArea">Run chạm vùng nhạy cảm (auth, migration, secret...) ⇒ hồ sơ strict.</param>
/// <param name="AllowNetwork">false = project cấm mọi egress, kể cả tới AI provider; null = kế thừa mặc định.</param>
public sealed record SandboxHint(
    ModelTier? Tier = null,
    bool SensitiveArea = false,
    bool? AllowNetwork = null
);

public sealed record SandboxPolicyInput(
    string Cli,
    SandboxHint? Hint,
    TimeSpan Timeout,
    IReadOnlyList<SandboxEnvVar> Env
);

/// <summary>Thuần (không I/O): ánh xạ tier + vùng nhạy cảm + cấu hình ⇒ <see cref="SandboxPolicy"/>.</summary>
public static class SandboxPolicyResolver
{
    public const string StandardProfile = "standard";
    public const string StrictProfile = "strict";

    public static SandboxPolicy Resolve(SandboxOptions options, SandboxPolicyInput input)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(input);

        var strict = input.Hint?.SensitiveArea == true;
        var limits = TierLimitsFor(options, input.Hint?.Tier);
        if (strict)
        {
            limits = Min(limits, options.StrictLimits);
        }

        var domains = new List<string>(options.DomainsFor(input.Cli));

        // Chỉ khi có domain nhà cung cấp mới được ra mạng; CLI lạ ⇒ không có mạng (mặc định chặn hết).
        // Hồ sơ strict: mạng chỉ tới nhà cung cấp AI, không nhận domain thêm.
        if (!strict && domains.Count > 0)
        {
            domains.AddRange(options.ExtraAllowedDomains);
        }

        var mounts = strict
            ? new List<SandboxMount>()
            : options
                .ReadOnlyMounts.Where(m =>
                    !string.IsNullOrWhiteSpace(m.HostPath)
                    && !string.IsNullOrWhiteSpace(m.ContainerPath)
                )
                .Select(m => new SandboxMount(m.HostPath, m.ContainerPath, ReadOnly: true))
                .ToList();

        var policy = new SandboxPolicy(
            strict ? StrictProfile : StandardProfile,
            limits.Cpu,
            limits.MemoryMb,
            (int)Math.Ceiling(input.Timeout.TotalSeconds),
            limits.MaxProcesses,
            limits.DiskMb,
            input.Hint?.AllowNetwork == false
                ? SandboxNetworkPolicy.None
                : SandboxNetworkPolicy.Allowlist(domains),
            mounts,
            input.Env
        );
        policy.Validate();
        return policy;
    }

    private static SandboxLimits TierLimitsFor(SandboxOptions options, ModelTier? tier)
    {
        if (tier is { } t && options.TierLimits.TryGetValue(t, out var byTier))
        {
            return byTier.Clone();
        }

        return options.TierLimits.TryGetValue(ModelTier.T1, out var fallback)
            ? fallback.Clone()
            : new SandboxLimits();
    }

    private static SandboxLimits Min(SandboxLimits a, SandboxLimits b) =>
        new()
        {
            Cpu = Math.Min(a.Cpu, b.Cpu),
            MemoryMb = Math.Min(a.MemoryMb, b.MemoryMb),
            MaxProcesses = Math.Min(a.MaxProcesses, b.MaxProcesses),
            DiskMb = Math.Min(a.DiskMb, b.DiskMb),
        };
}

/// <summary>Nhận diện vùng nhạy cảm từ lý do định tuyến (RuleBasedGuard ghi "rule: sensitive area => floor T3").</summary>
public static class SandboxSensitivity
{
    public const string RoutingReasonMarker = "sensitive area";

    public static bool FromRoutingReasons(IEnumerable<string>? reasons) =>
        reasons is not null
        && reasons.Any(r => r.Contains(RoutingReasonMarker, StringComparison.OrdinalIgnoreCase));
}
