using Hrm.Application.Abstractions.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

public sealed record GuardResult(
    ModelTier Floor,
    ModelTier? Ceiling,
    bool Bump,
    IReadOnlyList<string> Reasons
);

public sealed class RuleBasedGuard
{
    private readonly RoutingOptions _options;

    public RuleBasedGuard(IOptions<RoutingOptions> options) => _options = options.Value;

    public GuardResult Evaluate(RoutingInput input)
    {
        var reasons = new List<string>();
        var floor = ModelTier.T1;
        ModelTier? ceiling = null;

        var files = input.FilesScope ?? Array.Empty<string>();
        if (IsSensitive(input, files))
        {
            floor = ModelTier.T3;
            reasons.Add("rule: sensitive area => floor T3");
        }
        else if (files.Count > 0 && files.All(IsDocFile))
        {
            ceiling = ModelTier.T1;
            reasons.Add("rule: docs-only => ceiling T1");
        }

        var projects = input.ProjectsTouched > 0 ? input.ProjectsTouched : CountProjects(files);
        var bump =
            files.Count > _options.MaxScopeFilesBeforeBump
            || projects > _options.MaxProjectsBeforeBump;
        if (bump)
            reasons.Add("rule: wide scope => +1 tier");

        return new GuardResult(floor, ceiling, bump, reasons);
    }

    private bool IsSensitive(RoutingInput input, IReadOnlyList<string> files)
    {
        var text = $"{input.Title}\n{input.Description}";
        foreach (var p in _options.SensitivePatterns.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (text.Contains(p, StringComparison.OrdinalIgnoreCase))
                return true;
            if (files.Any(f => f.Contains(p, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static bool IsDocFile(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        return p.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("docs/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/docs/", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountProjects(IReadOnlyList<string> files)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var parts = f.Replace('\\', '/')
                .TrimStart('/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (
                parts.Length >= 3
                && (
                    parts[0].Equals("src", StringComparison.OrdinalIgnoreCase)
                    || parts[0].Equals("tests", StringComparison.OrdinalIgnoreCase)
                )
            )
                set.Add($"{parts[0]}/{parts[1]}");
        }
        return set.Count;
    }
}
