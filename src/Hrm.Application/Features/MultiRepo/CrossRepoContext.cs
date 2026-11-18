using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Security;
using Hrm.Domain.Repositories;

namespace Hrm.Application.Features.MultiRepo;

/// <summary>Only bounded contract declarations and file names cross repositories, always as untrusted reference data.</summary>
public sealed class CrossRepoContext(IOutputRedactor redactor)
{
    public string FromPatch(string alias, string patch)
    {
        var output = new StringBuilder("Repository " + alias + " changed:\n");
        var files = 0;
        var signatures = 0;
        foreach (var line in patch.Split('\n'))
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal) && files++ < 30)
                output.AppendLine(line[..Math.Min(line.Length, 240)]);
            else if (
                line.StartsWith('+')
                && !line.StartsWith("+++", StringComparison.Ordinal)
                && signatures < 40
                && Regex.IsMatch(
                    line,
                    @"\b(public|interface|record|export|def|struct|enum)\b",
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(50)
                )
            )
            {
                signatures++;
                var declaration = line.Split(new[] { "{", "=>", "=" }, 2, StringSplitOptions.None)[
                    0
                ];
                output.AppendLine(declaration[..Math.Min(declaration.Length, 240)]);
            }
            if (output.Length >= 4000)
                break;
        }
        return Limit(redactor.Redact(output.ToString()), 4096);
    }

    public string ForDependencies(
        IReadOnlyList<WorkRequestRepo> rows,
        IReadOnlyList<string> aliases
    ) =>
        Limit(
            redactor.Redact(
                string.Join(
                    "\n",
                    aliases
                        .Select(a => rows.Single(r => r.Alias == a))
                        .Select(r => "Source " + r.Alias + ":\n" + r.Context)
                )
            ),
            12000
        );

    private static string Limit(string value, int max) =>
        value.Length <= max ? value : value[..(max - 13)] + "\n[truncated]";
}
