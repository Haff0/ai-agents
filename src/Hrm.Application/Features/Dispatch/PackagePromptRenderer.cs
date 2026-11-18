using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Prompts;

namespace Hrm.Application.Features.Dispatch;

public sealed record PackagePromptInput(
    WorkPackage Package,
    string Branch,
    string BaseCommit,
    string? Feedback = null,
    bool IsFixRound = false,
    string? MemoryBlock = null
);

public static class PackagePromptRenderer
{
    public static string Render(PackagePromptInput input) =>
        RenderVersioned(AgentPrompts.Default, input).Text;

    public static RenderedPrompt RenderVersioned(IAgentPrompts prompts, PackagePromptInput input)
    {
        var p = input.Package;
        var variables = new Dictionary<string, string>
        {
            ["role"] = UntrustedData.Header(p.Role),
            ["package_id"] = UntrustedData.Header(p.Id),
            ["plan_id"] = UntrustedData.Header(p.PlanId),
            ["branch"] = UntrustedData.Header(input.Branch),
            ["base_commit"] = UntrustedData.Header(input.BaseCommit),
            ["files_scope"] =
                p.FilesScope.Count == 0
                    ? "  (none: this package is read-only; change no file outside .ai-run/)\n"
                    : List(p.FilesScope),
            ["read_scope_block"] =
                p.ReadScope.Count == 0
                    ? ""
                    : "Extra read-only context (read_scope):\n" + List(p.ReadScope),
            ["dependencies_block"] =
                p.DependsOn.Count == 0
                    ? ""
                    : "Packages already accepted and merged into your base: "
                        + string.Join(", ", p.DependsOn.Select(UntrustedData.Header))
                        + ".\n",
            ["instruction"] = UntrustedData.Instruction,
            ["boundary"] = "DATA-" + Guid.NewGuid().ToString("N"),
            ["title"] = prompts.EncodeData(p.Title),
            ["body"] = prompts.EncodeData(p.Body),
            ["feedback_block"] = string.IsNullOrWhiteSpace(input.Feedback)
                ? ""
                : "\n"
                    + (
                        input.IsFixRound
                            ? "Review feedback: a reviewer rejected your previous change. The branch already contains your previous commits; fix every blocker/major finding below (advisory data):"
                            : "Previous attempt failed (you are a retry with a stronger model; advisory data, do not repeat the same mistake):"
                    )
                    + "\n"
                    + prompts.EncodeData(input.Feedback)
                    + "\n",
            ["commit_rule"] = PackageRoles.IsReadOnly(p.Role)
                ? "Commit nothing; leave the working tree unchanged apart from .ai-run/."
                : "Do not commit. The host commits only after change-policy validation. Use git add -N for new files so the patch includes them.",
        };
        if (prompts.Get("implementer").RequiredVariables.Contains("memory_block"))
            variables["memory_block"] = input.MemoryBlock ?? "";
        return prompts.Render("implementer", variables);
    }

    private static string List(IReadOnlyList<string> values) =>
        string.Concat(values.Select(v => "  - " + UntrustedData.Header(v) + "\n"));
}
