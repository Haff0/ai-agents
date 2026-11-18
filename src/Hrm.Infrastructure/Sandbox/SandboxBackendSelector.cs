using System.Collections.Concurrent;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox;

public sealed record SandboxSelection(
    ISandboxBackend Backend,
    SandboxAvailability Availability,
    IReadOnlyList<string> Skipped
);

/// <summary>
/// Chọn backend theo <c>Sandbox:Backend</c> (Auto = theo <c>Sandbox:Priority</c>, dùng backend khả dụng đầu tiên).
/// NoSandbox chỉ đủ điều kiện ngoài production và khi được cho phép rõ ràng; ở production luôn bị từ chối.
/// </summary>
public sealed class SandboxBackendSelector
{
    private readonly IReadOnlyList<ISandboxBackend> _backends;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ISandboxEnvironment _environment;
    private readonly ILogger<SandboxBackendSelector> _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<
        string,
        (DateTimeOffset At, SandboxAvailability Value)
    > _cache = new(StringComparer.OrdinalIgnoreCase);

    public SandboxBackendSelector(
        IEnumerable<ISandboxBackend> backends,
        IOptionsMonitor<SandboxOptions> options,
        ISandboxEnvironment environment,
        ILogger<SandboxBackendSelector> logger,
        TimeProvider? timeProvider = null
    )
    {
        _backends = backends.ToList();
        _options = options;
        _environment = environment;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    public ISandboxEnvironment RuntimeEnvironment => _environment;

    public void InvalidateCache() => _cache.Clear();

    /// <exception cref="SandboxPolicyViolationException">NoSandbox được chọn ở production.</exception>
    /// <exception cref="SandboxUnavailableException">Không có backend nào dùng được.</exception>
    public async Task<SandboxSelection> SelectAsync(CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var configured = string.IsNullOrWhiteSpace(options.Backend)
            ? SandboxBackendNames.Auto
            : options.Backend.Trim();
        var explicitNone = string.Equals(
            configured,
            SandboxBackendNames.None,
            StringComparison.OrdinalIgnoreCase
        );

        var skipped = new List<string>();
        foreach (var name in CandidateNames(options, configured))
        {
            var backend = _backends.FirstOrDefault(b =>
                string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)
            );
            if (backend is null)
            {
                skipped.Add($"{name}: không có backend nào đăng ký với tên này");
                continue;
            }

            var refusal = RefusalReason(backend, options, explicitNone);
            if (refusal is not null)
            {
                skipped.Add(refusal);
                continue;
            }

            var availability = await GetAvailabilityAsync(backend, options, ct)
                .ConfigureAwait(false);
            if (availability.Available)
            {
                if (skipped.Count > 0)
                {
                    _logger.LogWarning(
                        "Sandbox backend {Backend} được chọn sau khi bỏ qua: {Skipped}",
                        backend.Name,
                        string.Join("; ", skipped)
                    );
                }

                return new SandboxSelection(backend, availability, skipped);
            }

            skipped.Add($"{backend.Name}: {availability.Detail}");
        }

        throw new SandboxUnavailableException(
            "Không có sandbox backend nào dùng được ("
                + string.Join("; ", skipped)
                + "). "
                + "Cài Docker + dựng ảnh docker/ai-cli-runner, hoặc bubblewrap (Linux), hoặc dùng Windows (JobObject); "
                + "khi dev có thể đặt Sandbox:AllowNoSandbox=true."
        );
    }

    /// <summary>Tên backend theo thứ tự thử: cấu hình cụ thể, hoặc thứ tự ưu tiên khi <c>Auto</c> (kèm NoSandbox nếu dev cho phép).</summary>
    private static IEnumerable<string> CandidateNames(SandboxOptions options, string configured)
    {
        var auto = string.Equals(
            configured,
            SandboxBackendNames.Auto,
            StringComparison.OrdinalIgnoreCase
        );
        var candidates = new List<string>();
        if (auto)
        {
            candidates.AddRange(
                options
                    .EffectivePriority.Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim())
            );
            if (
                options.AllowNoSandbox
                && !candidates.Contains(SandboxBackendNames.None, StringComparer.OrdinalIgnoreCase)
            )
            {
                candidates.Add(SandboxBackendNames.None);
            }
        }
        else
        {
            candidates.Add(configured);
        }

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lý do bỏ qua backend không có sandbox thật (null = được phép thử). NoSandbox chọn tường minh ở production thì ném lỗi.</summary>
    private string? RefusalReason(
        ISandboxBackend backend,
        SandboxOptions options,
        bool explicitNone
    )
    {
        if (!backend.IsUnsandboxed)
            return null;

        if (_environment.IsProduction)
        {
            if (explicitNone)
            {
                throw new SandboxPolicyViolationException(
                    "NoSandbox bị từ chối ở môi trường production: chọn Sandbox:Backend là Docker/Bubblewrap/JobObject (khuyến nghị Docker)."
                );
            }

            return $"{backend.Name}: bị từ chối ở production";
        }

        if (!explicitNone && !options.AllowNoSandbox)
        {
            return $"{backend.Name}: chưa được cho phép (đặt Sandbox:AllowNoSandbox=true để dùng khi dev)";
        }

        return null;
    }

    private async Task<SandboxAvailability> GetAvailabilityAsync(
        ISandboxBackend backend,
        SandboxOptions options,
        CancellationToken ct
    )
    {
        var now = _time.GetUtcNow();
        var ttl = TimeSpan.FromSeconds(Math.Max(0, options.AvailabilityCacheSeconds));
        if (_cache.TryGetValue(backend.Name, out var cached) && now - cached.At < ttl)
        {
            return cached.Value;
        }

        SandboxAvailability value;
        try
        {
            value = await backend.CheckAvailabilityAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            value = SandboxAvailability.Unavailable($"lỗi khi kiểm tra: {ex.Message}");
        }

        _cache[backend.Name] = (now, value);
        return value;
    }
}
