using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>
/// Kiểm tra lúc Worker khởi động: có backend dùng được không, và NoSandbox có đang bị dùng ở production không.
/// Ném <see cref="SandboxPolicyViolationException"/>/<see cref="SandboxUnavailableException"/> ⇒ Worker từ chối khởi động.
/// </summary>
public sealed class SandboxStartupGuard
{
    private readonly SandboxBackendSelector _selector;
    private readonly ILogger<SandboxStartupGuard> _logger;

    public SandboxStartupGuard(SandboxBackendSelector selector, ILogger<SandboxStartupGuard> logger)
    {
        _selector = selector;
        _logger = logger;
    }

    public async Task<SandboxSelection> EnsureAsync(CancellationToken ct)
    {
        var selection = await _selector.SelectAsync(ct).ConfigureAwait(false);
        var backend = selection.Backend;
        var environment = _selector.RuntimeEnvironment;

        if (backend.IsUnsandboxed)
        {
            _logger.LogWarning(
                "!!! SANDBOX TẮT !!! Môi trường {Environment}: AI CLI chạy trực tiếp trên host, không cô lập. {Limitations}",
                environment.Name,
                backend.Limitations
            );
        }
        else
        {
            _logger.LogInformation(
                "Sandbox backend {Backend} ({Detail}); cưỡng chế: {Capabilities}",
                backend.Name,
                selection.Availability.Detail,
                selection.Availability.Capabilities
            );

            var missing = Missing(selection.Availability.Capabilities);
            if (missing.Count > 0)
            {
                _logger.LogWarning(
                    "Backend {Backend} KHÔNG cưỡng chế: {Missing}. {Limitations} Khuyến nghị Docker cho production.",
                    backend.Name,
                    string.Join(", ", missing),
                    backend.Limitations
                );
            }
        }

        return selection;
    }

    /// <summary>Những năng lực cô lập chính mà backend không cưỡng chế được.</summary>
    public static IReadOnlyList<SandboxCapabilities> Missing(SandboxCapabilities have)
    {
        var wanted = new[]
        {
            SandboxCapabilities.FilesystemIsolation,
            SandboxCapabilities.NetworkAllowlist,
            SandboxCapabilities.EnvironmentIsolation,
            SandboxCapabilities.ProcessLimit,
            SandboxCapabilities.MemoryLimit,
            SandboxCapabilities.CpuLimit,
            SandboxCapabilities.DiskLimit,
            SandboxCapabilities.KillTreeOnDispose,
        };
        return wanted.Where(w => !have.HasFlag(w)).ToList();
    }
}
