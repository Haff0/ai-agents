using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed class ChatCliBackendUnavailableException()
    : InvalidOperationException("chat.cli_backend_unavailable");

public sealed class ChatCliBackendGuard(
    IOptions<RocketChatOptions> settings,
    IOptions<AiConnectionsOptions> connections,
    IOptions<AiCliOptions> clis,
    IOptionsMonitor<SandboxOptions> sandbox,
    SandboxBackendSelector selector,
    ICliAvailability availability
)
{
    public static string? ConfigurationError(
        RocketChatOptions options,
        AiConnectionOptions connection,
        AiCliOptions clis,
        SandboxOptions sandbox
    )
    {
        if (!options.AllowCliBackend)
            return "RocketChat:AllowCliBackend must be true for a CLI connection.";
        if (!connection.TextOnly)
            return "AiConnections chat connection:TextOnly must be true.";
        if (options.Cli is null || !options.Cli.RequireSandbox)
            return "RocketChat:Cli:RequireSandbox must be true.";
        if (
            options.Cli.AllowedClis is null
            || !options.Cli.AllowedClis.Contains(connection.Cli, StringComparer.OrdinalIgnoreCase)
        )
            return "RocketChat:Cli:AllowedClis must include the selected CLI.";
        if (!AiCliAdapterHelpers.SupportsNoTools(connection.Cli))
            return "RocketChat:Cli requires a verified NoTools adapter.";
        if (!clis.Providers.TryGetValue(connection.Cli, out var provider))
            return "AiCli:Providers must configure the selected chat CLI.";
        if (provider.ExtraArgs.Count != 0 || provider.VersionArgs.Count != 0)
            return "Chat CLI provider ExtraArgs and VersionArgs must be empty for the verified profile.";
        if (
            string.Equals(
                sandbox.Backend,
                SandboxBackendNames.None,
                StringComparison.OrdinalIgnoreCase
            )
            || string.Equals(
                sandbox.Backend,
                SandboxBackendNames.JobObject,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return "RocketChat:Cli requires Sandbox filesystem and environment isolation (Docker/Bubblewrap).";
        if (connection.TimeoutSeconds < options.TimeoutSeconds || connection.TimeoutSeconds > 300)
            return "Chat connection TimeoutSeconds must be at least RocketChat:TimeoutSeconds and at most 300.";
        if (string.IsNullOrWhiteSpace(connection.Model))
            return "Chat CLI connection Model is required.";
        return null;
    }

    public async Task<SandboxSelection> RequireIsolationAsync(CancellationToken ct)
    {
        try
        {
            var selected = await selector.SelectAsync(ct);
            if (
                selected.Backend.IsUnsandboxed
                || !selected.Availability.Capabilities.HasFlag(
                    SandboxCapabilities.FilesystemIsolation
                        | SandboxCapabilities.EnvironmentIsolation
                )
            )
                throw new ChatCliBackendUnavailableException();
            return selected;
        }
        catch (InvalidOperationException)
        {
            throw new ChatCliBackendUnavailableException();
        }
    }

    public async Task<AiConnectionOptions> RequireAsync(CancellationToken ct)
    {
        var options = settings.Value;
        if (
            !connections.Value.Connections.TryGetValue(options.AiConnection, out var connection)
            || connection.Kind != AiConnectionKind.Cli
            || ConfigurationError(options, connection, clis.Value, sandbox.CurrentValue) is not null
        )
            throw new ChatCliBackendUnavailableException();
        var selected = await RequireIsolationAsync(ct);
        var probe = availability.Results.FirstOrDefault(r =>
            string.Equals(r.Cli, connection.Cli, StringComparison.OrdinalIgnoreCase)
        );
        var version = AiCliAdapterHelpers.VerifiedClaudeVersion;
        var docker = string.Equals(
            selected.Backend.Name,
            SandboxBackendNames.Docker,
            StringComparison.OrdinalIgnoreCase
        );
        if (
            !availability.HasProbed
            || !availability.IsAvailable(connection.Cli)
            || probe?.Available != true
            || (docker ? probe.Version != version + " [sandbox]" : probe.Version != version)
        )
            throw new ChatCliBackendUnavailableException();
        return connection;
    }
}

public sealed class ChatCliStartupCheck(
    IOptions<RocketChatOptions> options,
    IOptions<AiConnectionsOptions> connections,
    ChatCliBackendGuard guard,
    ILogger<ChatCliStartupCheck> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (
            !options.Value.Enabled
            || !connections.Value.Connections.TryGetValue(
                options.Value.AiConnection,
                out var connection
            )
            || connection.Kind != AiConnectionKind.Cli
        )
            return;
        try
        {
            await guard.RequireIsolationAsync(ct);
        }
        catch (ChatCliBackendUnavailableException)
        {
            throw new OptionsValidationException(
                Options.DefaultName,
                typeof(RocketChatOptions),
                [
                    "RocketChat:Cli requires an available sandbox with FilesystemIsolation and EnvironmentIsolation.",
                ]
            );
        }
        logger.LogWarning(
            "RocketChat CLI backend is enabled. Only the verified NoTools profile is allowed; runtime CLI preflight must match the verified version."
        );
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
