using System.Text.RegularExpressions;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Features.Plans;

/// <param name="Work">Nội dung mục "Việc" (có thể nhiều dòng).</param>
/// <param name="FilesText">Nội dung mục "File/Project đụng tới"; null khi phase không có mục này.</param>
public sealed record ParsedPhase(
    int Number,
    string Name,
    string Work,
    string? FilesText,
    string? Verification,
    int? Complexity
);

/// <param name="Goal">Đoạn "Mục tiêu" của plan (cắt gọn), làm bối cảnh cho package.</param>
/// <param name="Dependencies">Phụ thuộc ghi rõ trong bảng phase; rỗng khi plan không có bảng.</param>
public sealed record ParsedPlan(
    string PlanId,
    string Title,
    string Goal,
    IReadOnlyList<ParsedPhase> Phases,
    IReadOnlyDictionary<int, IReadOnlyList<int>> Dependencies,
    IReadOnlyList<PackageIssue> Issues
);

/// <summary>
/// Đọc cấu trúc plan theo mẫu <c>documentation/plans/_template.md</c> (mục "Phase N", "File/Project đụng tới",
/// "Kiểm chứng", "Độ phức tạp ước tính"). Xác định và không đoán: phần thiếu để bộ chia báo lỗi.
/// </summary>
public static class PlanDocumentParser
{
    private static readonly Regex PhaseHeader = new(
        @"^###\s+Phase\s+(\d+)\s*(?:[—–:-]+\s*(.*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex BoldLabel = new(
        @"^-\s+\*\*(.+?)\*\*\s*:?\s*(.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex PlainLabel = new(
        @"^-\s+([^:*`]{2,40}):\s*(.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex ComplexityNumber = new(
        @"(?:phức tạp(?:\s+ước tính)?)\s*[:*]*\s*(\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    );
    private static readonly Regex TitleLine = new(
        @"^#\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    public const int MaxGoalChars = 1500;

    public static ParsedPlan Parse(string planId, string content)
    {
        var issues = new List<PackageIssue>();
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var title = planId;
        foreach (var l in lines)
            if (TitleLine.Match(l) is { Success: true } t)
            {
                title = t.Groups[1].Value.Trim();
                break;
            }

        var phases = new List<ParsedPhase>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (PhaseHeader.Match(lines[i]) is not { Success: true } h)
                continue;
            var end = i + 1;
            while (
                end < lines.Length
                && !lines[end].StartsWith("### ", StringComparison.Ordinal)
                && !lines[end].StartsWith("## ", StringComparison.Ordinal)
            )
                end++;
            phases.Add(
                ParsePhase(
                    int.Parse(h.Groups[1].Value),
                    h.Groups[2].Value.Trim(),
                    lines[(i + 1)..end]
                )
            );
            i = end - 1;
        }

        if (phases.Count == 0)
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.NoPackages,
                    "The plan has no '### Phase N' sections."
                )
            );
        foreach (var dup in phases.GroupBy(p => p.Number).Where(g => g.Count() > 1))
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.DuplicateId,
                    $"Phase {dup.Key} appears more than once."
                )
            );

        return new ParsedPlan(
            planId,
            title,
            ExtractGoal(lines),
            phases,
            ParseDependencies(lines),
            issues
        );
    }

    private static ParsedPhase ParsePhase(int number, string name, string[] body)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        int? complexity = null;
        foreach (var line in body)
        {
            string? key = null;
            string rest = "";
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var m = BoldLabel.Match(line);
                if (!m.Success)
                    m = PlainLabel.Match(line);
                if (m.Success && LabelKey(m.Groups[1].Value) is { } k)
                {
                    key = k;
                    rest = m.Groups[2].Value;
                }
            }

            if (key is not null)
            {
                current = [];
                // Dòng cũ gộp "Việc: ... — Phức tạp: n": tách phần phức tạp ra khỏi nội dung.
                var inline = ComplexityNumber.Match(rest);
                if (inline.Success && key != "complexity")
                {
                    complexity ??= int.Parse(inline.Groups[1].Value);
                    rest = rest[..inline.Index].TrimEnd(' ', '—', '–', '-', '.');
                }
                sections[key] = current;
                if (rest.Length > 0)
                    current.Add(rest);
            }
            else if (
                current is not null
                && (line.Length == 0 || char.IsWhiteSpace(line[0]) || !line.StartsWith("- "))
            )
                current.Add(line.TrimEnd());
        }

        if (sections.TryGetValue("complexity", out var c) && complexity is null)
        {
            var digits = Regex.Match(string.Join(' ', c), @"\d");
            if (digits.Success)
                complexity = int.Parse(digits.Value);
        }

        string Text(string k) =>
            sections.TryGetValue(k, out var v) ? string.Join('\n', v).Trim() : "";
        return new ParsedPhase(
            number,
            name,
            Text("work"),
            sections.ContainsKey("files") ? Text("files") : null,
            sections.ContainsKey("verify") ? Text("verify") : null,
            complexity
        );
    }

    private static string? LabelKey(string label)
    {
        var l = label.Trim().TrimEnd(':').ToLowerInvariant();
        if (l.StartsWith("việc", StringComparison.Ordinal))
            return "work";
        if (l.StartsWith("file", StringComparison.Ordinal))
            return "files";
        if (l.StartsWith("kiểm chứng", StringComparison.Ordinal))
            return "verify";
        if (l.Contains("phức tạp", StringComparison.Ordinal))
            return "complexity";
        return null;
    }

    private static string ExtractGoal(string[] lines)
    {
        var at = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^##\s+1\.?\s"));
        if (at < 0)
            return "";
        var goal = new List<string>();
        for (
            var i = at + 1;
            i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal);
            i++
        )
            goal.Add(lines[i]);
        var text = string.Join('\n', goal).Trim();
        return text.Length <= MaxGoalChars ? text : text[..MaxGoalChars] + "...";
    }

    private static Dictionary<int, IReadOnlyList<int>> ParseDependencies(string[] lines)
    {
        var result = new Dictionary<int, IReadOnlyList<int>>();
        var depColumn = -1;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!line.StartsWith('|'))
            {
                depColumn = -1;
                continue;
            }

            var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (depColumn < 0)
            {
                depColumn = Array.FindIndex(
                    cells,
                    c => c.Contains("Cần xong trước", StringComparison.OrdinalIgnoreCase)
                );
                continue;
            }

            if (cells.Length <= depColumn || !int.TryParse(cells[0], out var phase))
                continue;
            result[phase] = ParseCell(cells[depColumn]);
        }
        return result;
    }

    private static List<int> ParseCell(string cell)
    {
        var deps = new SortedSet<int>();
        foreach (var part in cell.Split(','))
        {
            var p = part.Trim();
            var range = Regex.Match(p, @"^(\d+)\s*[–-]\s*(\d+)$");
            if (range.Success)
            {
                var from = int.Parse(range.Groups[1].Value);
                var to = int.Parse(range.Groups[2].Value);
                for (var n = from; n <= to && n - from < 200; n++)
                    deps.Add(n);
            }
            else if (int.TryParse(p, out var single))
                deps.Add(single);
        }
        return deps.ToList();
    }
}
