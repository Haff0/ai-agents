using System.Diagnostics.Metrics;
using Hrm.Application.Observability;

namespace Hrm.Infrastructure.Workspace;

internal static class WorkspaceMetrics
{
    private static long _repos,
        _runs;
    public static readonly Histogram<double> Provision = HrmTelemetry.Meter.CreateHistogram<double>(
        "hrm.workspace.provision.duration",
        "s"
    );
    public static readonly Counter<long> Reclaimed = HrmTelemetry.Meter.CreateCounter<long>(
        "hrm.workspace.orphans.reclaimed"
    );
    public static readonly Counter<long> Blocked = HrmTelemetry.Meter.CreateCounter<long>(
        "hrm.workspace.quota.blocked"
    );
    private static readonly ObservableGauge<long> Bytes = HrmTelemetry.Meter.CreateObservableGauge(
        "hrm.workspace.bytes",
        () =>
            new[]
            {
                new Measurement<long>(
                    Interlocked.Read(ref _repos),
                    new KeyValuePair<string, object?>("area", "repos")
                ),
                new Measurement<long>(
                    Interlocked.Read(ref _runs),
                    new KeyValuePair<string, object?>("area", "runs")
                ),
            },
        "By"
    );

    public static void SetUsage(long repos, long runs)
    {
        Interlocked.Exchange(ref _repos, repos);
        Interlocked.Exchange(ref _runs, runs);
    }
}
