using System.Diagnostics.Metrics;

namespace Hrm.Application.Abstractions.Plans;

/// <summary>Số đo của PlanRun (plan 055 phase 10), meter <see cref="MeterName"/>. Nhãn chỉ là trạng thái, không có mã hay log.</summary>
public static class PlanRunMetrics
{
    public const string MeterName = "Hrm.PlanRuns";

    private static readonly Meter Meter = new(MeterName, "1.0");

    private static readonly Counter<long> RunTransitions = Meter.CreateCounter<long>(
        "hrm.planrun.transitions",
        description: "PlanRun state transitions, labelled by the new state."
    );

    private static readonly Counter<long> PackagesFinished = Meter.CreateCounter<long>(
        "hrm.planrun.packages.finished",
        description: "Packages that reached a final outcome, labelled by status."
    );

    private static readonly Histogram<double> RunCostUsd = Meter.CreateHistogram<double>(
        "hrm.planrun.cost.usd",
        unit: "USD",
        description: "Ledger cost of a plan run when it leaves the Running state."
    );

    private static readonly Histogram<double> RunSeconds = Meter.CreateHistogram<double>(
        "hrm.planrun.duration",
        unit: "s",
        description: "Seconds between creation and a terminal state."
    );

    public static void Transition(string state) =>
        RunTransitions.Add(1, new KeyValuePair<string, object?>("state", state));

    public static void PackageFinished(string status) =>
        PackagesFinished.Add(1, new KeyValuePair<string, object?>("status", status));

    public static void Finished(string state, decimal costUsd, TimeSpan duration)
    {
        RunCostUsd.Record((double)costUsd, new KeyValuePair<string, object?>("state", state));
        RunSeconds.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("state", state));
    }
}
