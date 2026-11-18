using Hrm.Application.Abstractions.Prompts;

namespace Hrm.Application.Features.Prompts;

public sealed class PromptRenderer : IPromptRenderer
{
    public string Render(PromptTemplate template, IReadOnlyDictionary<string, string> variables)
    {
        var missing = template
            .RequiredVariables.Except(variables.Keys, StringComparer.Ordinal)
            .Order()
            .ToArray();
        var extra = variables
            .Keys.Except(template.RequiredVariables, StringComparer.Ordinal)
            .Order()
            .ToArray();
        if (missing.Length > 0 || extra.Length > 0)
            throw new ArgumentException(
                $"Template {template.Id}.v{template.Version}: missing [{string.Join(", ", missing)}]; unexpected [{string.Join(", ", extra)}].",
                nameof(variables)
            );
        if (variables.Values.Any(v => v is null))
            throw new ArgumentException("Prompt values cannot be null.", nameof(variables));
        // Match only the template, never reparse substituted values (including braces or $ characters).
        return PromptTemplate.Tokens.Replace(
            template.Body,
            m =>
                m.Groups[1].Success ? variables[m.Groups[1].Value]
                : m.Value == "{{{{" ? "{{"
                : "}}"
        );
    }
}
