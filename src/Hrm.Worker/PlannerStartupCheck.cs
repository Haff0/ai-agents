using ConnectAI.Http;
using Hrm.Worker.Agents;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// The Planner is mandatory and has no default provider (plan 041): without a usable <c>Agents:Planner:Connection</c>
/// the Worker does not start, in every environment. Messages name the missing setting, never a key value.
/// </summary>
public sealed class PlannerStartupCheck(
    IOptions<PlannerOptions> options,
    AiConnectionFactory connections
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var name = options.Value.Connection;
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(
                $"{PlannerOptions.SectionName}:Connection is not configured. The Planner needs a named connection "
                    + "(AiConnections:<name>, an HTTP API of any provider or an AI CLI); set Agents__Planner__Connection."
            );
        var errors = connections.Validate(name);
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Planner connection is not usable: " + string.Join(" ", errors)
            );
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
