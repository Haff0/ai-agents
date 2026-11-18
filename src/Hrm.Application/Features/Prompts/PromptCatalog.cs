using System.Collections.Frozen;
using Hrm.Application.Abstractions.Prompts;

namespace Hrm.Application.Features.Prompts;

/// <summary>Required inputs are host contracts, independent of editable template files.</summary>
public static class PromptCatalog
{
    public static IReadOnlyDictionary<string, string> DefaultNames { get; } =
        new Dictionary<string, string>
        {
            ["planner"] = "plan",
            ["executor"] = "run",
            ["implementer"] = "package",
            ["reviewer"] = "review",
            ["triage"] = "classify",
            ["context"] = "code",
            ["repair"] = "fix",
            ["memory"] = "project",
            ["preview"] = "plan",
            ["review-classifier"] = "classify",
            ["director"] = "refine",
            ["haff-supporter"] = "chat",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Variables =
        new Dictionary<string, string[]>
        {
            ["planner"] = ["instruction", "task_data"],
            ["executor"] =
            [
                "package_id",
                "mode",
                "branch",
                "instruction",
                "boundary",
                "title",
                "description",
                "plan_block",
                "failure_block",
                "context_block",
                "commit_rule",
            ],
            ["implementer"] =
            [
                "role",
                "package_id",
                "plan_id",
                "branch",
                "base_commit",
                "files_scope",
                "read_scope_block",
                "dependencies_block",
                "instruction",
                "boundary",
                "title",
                "body",
                "feedback_block",
                "commit_rule",
            ],
            ["reviewer"] =
            [
                "package_id",
                "plan_id",
                "branch",
                "base_commit",
                "round",
                "files_scope",
                "instruction",
                "boundary",
                "title",
                "body",
            ],
            ["triage"] = ["title", "description", "files_scope"],
            ["context"] = ["boundary", "content"],
            ["memory"] = ["boundary", "content"],
            ["preview"] = ["instruction", "boundary", "task_data"],
            ["review-classifier"] = ["instruction", "boundary", "feedback_data"],
            ["director"] =
            [
                "instruction",
                "boundary",
                "feedback_data",
                "plan_data",
                "dag_data",
            ],
            ["haff-supporter"] = ["question", "context", "knowledge"],
            ["repair"] = ["package_id", "instruction", "boundary", "task", "patch", "failure"],
        }.ToFrozenDictionary(
            x => x.Key,
            x => (IReadOnlySet<string>)x.Value.ToFrozenSet(StringComparer.Ordinal),
            StringComparer.Ordinal
        );

    public static void Validate(PromptTemplate template)
    {
        var role = template.Id.Split('/')[0];
        if (!Variables.TryGetValue(role, out var expected))
            throw new ArgumentException($"Unknown prompt role: {role}.");
        if (template.Version >= 2 && role is "executor" or "implementer" or "repair")
            expected = expected.Append("memory_block").ToFrozenSet(StringComparer.Ordinal);
        if (!expected.SetEquals(template.RequiredVariables))
            throw new ArgumentException(
                $"Template {template.Id}.v{template.Version}: missing [{string.Join(", ", expected.Except(template.RequiredVariables))}]; unexpected [{string.Join(", ", template.RequiredVariables.Except(expected))}]."
            );
    }
}
