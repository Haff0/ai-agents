using Hrm.Application.Abstractions.Routing;

namespace Hrm.Evals;

public static class EvalOutputContract
{
    public static string Prompt(EvalCase c, RoutingDecision decision) =>
        $$$"""

            Produce .ai-run/result.json, .ai-run/report.md, .ai-run/verify.log and .ai-run/changes.patch.
            The patch must include every change against the initial HEAD (including added files); exclude .ai-run/.
            Use this JSON contract (replace the example summary and lists with your actual evidence):
            {"schema_version":"1.0","package_id":"{{{c.Id}}}","status":"completed","summary":"Actual work summary",
            "files_changed":[{"path":"relative/path","change":"modified"}],
            "verification":[{"command":"actual check command","exit_code":0,"passed":true}],
            "acceptance":[{"criterion":"task requirement","met":true,"evidence":"actual check"}],
            "model":{"cli":"{{{decision.Cli}}}","name":"{{{decision.Model}}}","tier":"{{{decision.Tier}}}"},
            "blockers":[],"followups":[],"usage":{"duration_ms":0,"input_tokens":0,"output_tokens":0}}
            Do not claim tests you have not run. For unsuccessful work set status failed or blocked with blockers.
            """;
}
