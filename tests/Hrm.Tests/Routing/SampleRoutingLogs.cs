using Hrm.Domain.Tasks;

namespace Hrm.Tests.Routing;

/// <summary>Dữ liệu mẫu cố định cho báo cáo hiệu chỉnh (12 episode: 10 đã kết thúc, 1 huỷ, 1 đang chạy).</summary>
internal static class SampleRoutingLogs
{
    public static Guid WorkRequest(int episode) => new($"00000000-0000-0000-0000-{episode:D12}");

    public static List<RoutingDecisionLog> Create()
    {
        var logs = new List<RoutingDecisionLog>();
        var runCounter = 0;

        void Log(
            int episode,
            int escalation,
            string tier,
            string source,
            long routingMs,
            (int Complexity, string Tier, double Confidence)? triage,
            RoutingOutcome outcome,
            string? failureKind,
            long runMs
        )
        {
            var log = RoutingDecisionLog.Start(
                WorkRequest(episode),
                new Guid($"10000000-0000-0000-0000-{++runCounter:D12}"),
                escalation,
                tier,
                source,
                "claude",
                ModelOf(tier),
                new[] { "sample" },
                routingMs,
                triage?.Complexity,
                triage?.Tier,
                triage is null ? null : "low",
                triage?.Confidence
            );
            if (outcome != RoutingOutcome.Pending)
                log.Complete(outcome, failureKind, runMs);
            logs.Add(log);
        }

        const RoutingOutcome Ok = RoutingOutcome.Succeeded;
        const RoutingOutcome Bad = RoutingOutcome.Failed;

        // E1, E2: triage đúng, thành công ngay
        Log(1, 0, "T2", "Triage", 800, (3, "T2", 0.90), Ok, null, 60_000);
        Log(2, 0, "T2", "Triage", 700, (3, "T2", 0.85), Ok, null, 90_000);
        // E3: triage đánh giá thấp (T1) -> thất bại -> leo T2 thành công
        Log(3, 0, "T1", "Triage", 900, (1, "T1", 0.90), Bad, "ContractViolation", 20_000);
        Log(3, 1, "T2", "Triage", 0, (1, "T1", 0.90), Ok, null, 70_000);
        // E4: việc khó, triage T3 đúng
        Log(4, 0, "T3", "Triage", 1_000, (4, "T3", 0.80), Ok, null, 200_000);
        // E5: triage lỗi -> fallback T2 -> thành công
        Log(5, 0, "T2", "Fallback", 5_000, null, Ok, null, 80_000);
        // E6: luật cứng nâng lên T3 dù triage nói T1
        Log(6, 0, "T3", "Rule", 600, (1, "T1", 0.90), Ok, null, 150_000);
        // E7: triage T2 -> timeout -> leo T3 thành công
        Log(7, 0, "T2", "Triage", 800, (3, "T2", 0.70), Bad, "Timeout", 300_000);
        Log(7, 1, "T3", "Triage", 0, (3, "T2", 0.70), Ok, null, 180_000);
        // E8: đã ở T4, thất bại, không còn tier để leo
        Log(8, 0, "T4", "Triage", 900, (5, "T4", 0.90), Bad, "ContractViolation", 600_000);
        // E9: T2 thất bại -> T3 vẫn thất bại (đã dùng hết 1 lần leo)
        Log(9, 0, "T2", "Triage", 700, (3, "T2", 0.90), Bad, "ReportedFailed", 120_000);
        Log(9, 1, "T3", "Triage", 0, (3, "T2", 0.90), Bad, "ContractViolation", 240_000);
        // E10: fallback T2 thất bại do CLI (không leo thang)
        Log(10, 0, "T2", "Fallback", 5_000, null, Bad, "ExitCode", 3_000);
        // E11: bị huỷ; E12: đang chạy
        Log(
            11,
            0,
            "T2",
            "Triage",
            700,
            (3, "T2", 0.90),
            RoutingOutcome.Cancelled,
            "Cancelled",
            1_000
        );
        Log(12, 0, "T2", "Triage", 700, (3, "T2", 0.90), RoutingOutcome.Pending, null, 0);

        return logs;
    }

    private static string ModelOf(string tier) =>
        tier switch
        {
            "T1" => "claude-haiku-5-5",
            "T2" => "claude-sonnet-5-5",
            "T3" => "claude-opus-5-5",
            _ => "claude-fable-5-1",
        };
}
