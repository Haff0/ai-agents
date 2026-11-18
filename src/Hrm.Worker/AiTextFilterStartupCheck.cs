using ConnectAI.Abstractions;
using Hrm.Infrastructure.Security;
using Microsoft.Extensions.Hosting;

namespace Hrm.Worker;

/// <summary>
/// ConnectAI falls back to a basic key-masking filter when the host registers none. The Worker must run with Hrm's
/// redactor (plan 022) on every AI connection, so it refuses to start when that hook is missing (plan 041).
/// </summary>
public sealed class AiTextFilterStartupCheck(IAiTextFilter filter) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (filter is not HrmAiTextFilter)
            throw new InvalidOperationException(
                "IAiTextFilter is not Hrm's redacting filter; refusing to start (register HrmAiTextFilter via AddInfrastructure)."
            );
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
