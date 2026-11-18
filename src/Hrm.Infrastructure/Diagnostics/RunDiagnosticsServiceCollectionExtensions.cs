using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Diagnostics;

public static class RunDiagnosticsServiceCollectionExtensions
{
    public static IServiceCollection AddRunDiagnostics(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var options = new RunDiagnosticsOptions();
            sp.GetRequiredService<IConfiguration>().GetSection(RunDiagnosticsOptions.SectionName).Bind(options); options.Validate(); return options;
        });
        services.AddSingleton<RunArtifactIndex>(); services.AddSingleton<SafeRunText>(); services.AddSingleton<FileArtifactStore>();
        services.AddSingleton<IArtifactStore>(sp => sp.GetRequiredService<FileArtifactStore>());
        services.AddSingleton<IRunTranscriptWriter, FileRunTranscriptWriter>(); services.AddSingleton<IRunArtifactCapture, RunArtifactCapture>();
        var registration = services.Last(d => d.ServiceType == typeof(IAiCliRunner));
        services.Replace(ServiceDescriptor.Singleton<IAiCliRunner>(sp =>
        {
            var inner = (IAiCliRunner)(registration.ImplementationInstance ?? registration.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, registration.ImplementationType!));
            if (!sp.GetRequiredService<RunDiagnosticsOptions>().Enabled) return inner;
            return new TranscriptAiCliRunner(inner, sp.GetRequiredService<IRunTranscriptWriter>(), sp.GetRequiredService<IRunArtifactCapture>(),
                sp.GetRequiredService<IOutputRedactor>(), sp.GetRequiredService<RunDiagnosticsOptions>(), sp.GetRequiredService<ILogger<TranscriptAiCliRunner>>());
        }));
        services.AddScoped<Hrm.Application.Abstractions.Retention.IRetentionTarget, RunArtifactRetentionTarget>();
        services.AddHostedService<RunDiagnosticsStartupCheck>();
        return services;
    }
    private sealed class RunDiagnosticsStartupCheck(RunDiagnosticsOptions options,
        Microsoft.Extensions.Options.IOptions<Hrm.Application.Abstractions.Workspace.WorkspaceOptions> workspaces,
        Microsoft.Extensions.Options.IOptionsMonitor<Hrm.Application.Abstractions.Sandbox.SandboxOptions> sandbox) : IHostedService
    {
        public Task StartAsync(CancellationToken ct)
        {
            options.Validate();
            if (options.Enabled)
            {
                var root = Path.GetFullPath(options.RootPath).TrimEnd(Path.DirectorySeparatorChar);
                foreach (var path in new[] { workspaces.Value.RootPath, sandbox.CurrentValue.ScratchRoot })
                {
                    var other = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
                    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (root.Equals(other, comparison) || root.StartsWith(other + Path.DirectorySeparatorChar, comparison)
                        || other.StartsWith(root + Path.DirectorySeparatorChar, comparison))
                        throw new InvalidOperationException("Run artifacts must be outside AI workspaces and scratch directories.");
                }
            }
            return Task.CompletedTask;
        }
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
