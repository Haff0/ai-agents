using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Prompts;

namespace Hrm.Application.Features.WorkRequests.Execution;

/// <summary>Builds encoded task data for the trusted executor template.</summary>
public static class RunPromptRenderer
{
    public static string Render(
        string packageId,
        string title,
        string description,
        string? plan,
        string mode,
        string branch,
        string? previousFailure = null,
        string? relatedContext = null
    ) =>
        RenderVersioned(
            AgentPrompts.Default,
            packageId,
            title,
            description,
            plan,
            mode,
            branch,
            previousFailure,
            relatedContext
        ).Text;

    public static RenderedPrompt RenderVersioned(
        IAgentPrompts prompts,
        string packageId,
        string title,
        string description,
        string? plan,
        string mode,
        string branch,
        string? previousFailure = null,
        string? relatedContext = null,
        string? projectMemory = null
    )
    {
        var readOnly = mode == WorkRequestModes.Analyze;
        var context = string.IsNullOrWhiteSpace(relatedContext)
            ? ""
            : prompts
                .Render(
                    "context",
                    new Dictionary<string, string>
                    {
                        ["boundary"] = "CONTEXT-" + Guid.NewGuid().ToString("N"),
                        ["content"] = prompts.EncodeData(relatedContext.Trim()),
                    }
                )
                .Text;
        var variables = new Dictionary<string, string>
        {
            ["package_id"] = UntrustedData.Header(packageId),
            ["mode"] =
                UntrustedData.Header(mode)
                + (
                    readOnly
                        ? " (READ-ONLY: do not modify, add or delete any file outside .ai-run/)"
                        : ""
                ),
            ["branch"] = UntrustedData.Header(branch),
            ["instruction"] = UntrustedData.Instruction,
            ["boundary"] = "DATA-" + Guid.NewGuid().ToString("N"),
            ["title"] = prompts.EncodeData(title),
            ["description"] = prompts.EncodeData(description),
            ["plan_block"] = string.IsNullOrWhiteSpace(plan)
                ? ""
                : "\nSuggested plan (advisory):\n" + prompts.EncodeData(plan) + "\n",
            ["failure_block"] = string.IsNullOrWhiteSpace(previousFailure)
                ? ""
                : "\nPrevious attempt on this task failed (retry with a stronger model; advisory data, do not repeat the same mistake):\n"
                    + prompts.EncodeData(previousFailure)
                    + "\n",
            ["context_block"] = context,
            ["commit_rule"] = readOnly
                ? "Commit nothing; leave the working tree unchanged apart from .ai-run/."
                : "Do not commit. Leave changes for the host to validate and commit after policy/approval gates. Use git add -N for new files so the patch includes them.",
        };
        if (prompts.Get("executor").RequiredVariables.Contains("memory_block"))
            variables["memory_block"] = projectMemory ?? "";
        return prompts.Render("executor", variables);
    }
}
