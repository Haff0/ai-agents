using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Prompts;
using Hrm.Infrastructure.Prompts;
using Microsoft.Extensions.Options;

namespace Hrm.Evals;

/// <summary>Version selection for the executable eval harness (not a synthetic quality label).</summary>
public sealed record EvalPromptSelection(IReadOnlyList<int> Versions, string? Path)
{
    public static EvalPromptSelection Extract(ref string[] args)
    {
        var remaining = new List<string>();
        string? versions = null,
            path = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is not ("--prompt-version" or "--prompts"))
            {
                remaining.Add(args[i]);
                continue;
            }
            var option = args[i];
            if (++i >= args.Length)
                throw new FormatException($"Missing value for {option}.");
            if (option == "--prompt-version")
            {
                if (versions is not null)
                    throw new FormatException("Duplicate --prompt-version.");
                versions = args[i];
            }
            else
            {
                if (path is not null || string.IsNullOrWhiteSpace(args[i]))
                    throw new FormatException("Invalid/duplicate --prompts.");
                path = System.IO.Path.GetFullPath(args[i]);
            }
        }
        var selected = new List<int>();
        if (versions is not null)
            foreach (var value in versions.Split(','))
            {
                if (
                    !int.TryParse(
                        value,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var version
                    )
                    || version < 1
                )
                    throw new FormatException(
                        "--prompt-version requires one or two positive versions (for example 1 or 1,2)."
                    );
                selected.Add(version);
            }
        if (
            selected.Count > 2
            || selected.Distinct().Count() != selected.Count
            || (path is not null && selected.Count == 0)
        )
            throw new FormatException(
                "Select at most two distinct versions; --prompts requires --prompt-version."
            );
        args = remaining.ToArray();
        return new(selected.AsReadOnly(), path);
    }

    public IAgentPrompts Create(int version)
    {
        var options = Options.Create(
            new PromptOptions
            {
                Path = Path ?? "prompts",
                Active = new Dictionary<string, int> { ["executor"] = version },
            }
        );
        return new AgentPrompts(
            new FilePromptTemplateProvider(options),
            new PromptRenderer(),
            options
        );
    }
}
