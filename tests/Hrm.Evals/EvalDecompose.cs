using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Features.Plans;
using Hrm.Domain.Plans;

namespace Hrm.Evals;

/// <summary>Kỳ vọng của một case chia việc (plan 055 phase 6).</summary>
public sealed record DecomposeExpectation(
    int MinPackages,
    List<string[]> RequiredDependencies,
    List<SensitiveExpectation> Sensitive
);

/// <param name="ScopeContains">Package có files_scope chứa đoạn này phải có tier tối thiểu <paramref name="MinTier"/>.</param>
public sealed record SensitiveExpectation(string ScopeContains, string MinTier);

public sealed record DecomposeCase(
    string Id,
    string PlanId,
    string PlanMarkdown,
    DecomposeExpectation Expectation,
    IReadOnlyList<WorkPackage> Reference
);

public sealed record DecomposeScore(string CaseId, string Source, int Score, string[] Failures);

/// <summary>
/// Chấm DAG do bộ chia sinh ra, 25 điểm mỗi tiêu chí: (1) hợp lệ và đủ số package, (2) có các phụ thuộc bắt buộc,
/// (3) package song song không chồng phạm vi, (4) vùng nhạy cảm ở đúng tier. Chạy offline, không gọi AI.
/// </summary>
public static class EvalDecompose
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<DecomposeCase> Load(string directory)
    {
        var cases = new List<DecomposeCase>();
        foreach (var dir in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            var file = Path.Combine(dir, "case.json");
            if (!File.Exists(file))
                continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            var expectation =
                root.GetProperty("expectations").Deserialize<DecomposeExpectation>(Json)
                ?? throw new InvalidDataException("Missing expectations.");
            cases.Add(
                new DecomposeCase(
                    Path.GetFileName(dir),
                    root.GetProperty("planId").GetString()!,
                    File.ReadAllText(Path.Combine(dir, root.GetProperty("plan").GetString()!)),
                    expectation,
                    PlanDagJson.Deserialize(
                        File.ReadAllText(
                            Path.Combine(dir, root.GetProperty("reference").GetString()!)
                        )
                    )
                )
            );
        }
        return cases;
    }

    public static DecomposeScore Grade(
        DecomposeCase c,
        string source,
        IReadOnlyList<WorkPackage> packages
    )
    {
        var failures = new List<string>();
        var score = 0;

        // 1. Hợp lệ và đủ số package. Bộ kiểm giống production, kể cả ép tier vùng nhạy cảm.
        var validation = DagValidator.Validate(packages);
        var valid =
            packages.Count >= c.Expectation.MinPackages
            && !validation.HasErrors
            && packages.Count > 0;
        if (valid)
            score += 25;
        else
            failures.Add(
                $"valid: {packages.Count}/{c.Expectation.MinPackages} packages; errors={string.Join(",", validation.Issues.Where(i => i.IsError).Select(i => i.Code))}"
            );

        // 2. Phụ thuộc bắt buộc (gián tiếp cũng được).
        var missing = c
            .Expectation.RequiredDependencies.Where(d =>
                d.Length == 2 && !RuleBasedDecomposerReach(packages, d[0], d[1])
            )
            .ToList();
        if (missing.Count == 0 && packages.Count > 0)
            score += 25;
        else
            failures.Add(
                "dependencies: missing " + string.Join(",", missing.Select(m => $"{m[0]}->{m[1]}"))
            );

        // 3. Không có hai package song song (không có thứ tự) mà chồng phạm vi.
        var overlap = validation.Issues.Any(i => i.Code == "SCOPE_OVERLAP");
        if (!overlap && packages.Count > 0)
            score += 25;
        else
            failures.Add("scopes: parallel overlap");

        // 4. Vùng nhạy cảm tối thiểu tier yêu cầu (sau khi bộ kiểm áp luật ép buộc của hệ thống).
        var badTier = new List<string>();
        foreach (var rule in c.Expectation.Sensitive)
        foreach (
            var p in validation.Packages.Where(p =>
                p.FilesScope.Any(s =>
                    s.Contains(rule.ScopeContains, StringComparison.OrdinalIgnoreCase)
                )
            )
        )
            if (Rank(p.Tier) < Rank(rule.MinTier))
                badTier.Add(p.Id);
        if (badTier.Count == 0 && packages.Count > 0)
            score += 25;
        else
            failures.Add("sensitive: " + string.Join(",", badTier));

        return new DecomposeScore(c.Id, source, score, failures.ToArray());
    }

    public static IReadOnlyList<DecomposeScore> RunRules(IReadOnlyList<DecomposeCase> cases)
    {
        var decomposer = new RuleBasedDecomposer();
        var scores = new List<DecomposeScore>();
        foreach (var c in cases)
        {
            var plan = new PlanDocument(
                c.PlanId,
                c.Id,
                "approved",
                c.PlanMarkdown,
                "eval",
                PlanSourceKind.Content,
                null
            );
            scores.Add(Grade(c, "rules", decomposer.Decompose(plan).Packages));
        }
        return scores;
    }

    /// <summary>Lời giải tham chiếu phải đạt 100; phương án rỗng phải đạt 0; bộ chia luật phải đạt ngưỡng đã lưu.</summary>
    public static int Run(string casesDir, string outputDir, string baselinePath)
    {
        var cases = Load(casesDir);
        if (cases.Count == 0)
        {
            Console.Error.WriteLine("No decompose cases found.");
            return 1;
        }

        var reference = cases.Select(c => Grade(c, "reference", c.Reference)).ToList();
        var empty = cases.Select(c => Grade(c, "empty", [])).ToList();
        var rules = RunRules(cases);
        using var baseline = JsonDocument.Parse(File.ReadAllText(baselinePath));
        var minimum = baseline.RootElement.GetProperty("minimumScores");

        var ok = reference.All(s => s.Score == 100) && empty.All(s => s.Score == 0);
        foreach (var s in rules)
            ok &= minimum.TryGetProperty(s.CaseId, out var min) && s.Score >= min.GetInt32();

        Directory.CreateDirectory(outputDir);
        File.WriteAllText(
            Path.Combine(outputDir, "decompose-report.json"),
            JsonSerializer.Serialize(
                new
                {
                    reference,
                    empty,
                    rules,
                    passed = ok,
                },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }
            )
        );
        Console.WriteLine(
            $"Decompose eval: {cases.Count} cases; reference {reference.Average(s => s.Score):0}, empty {empty.Average(s => s.Score):0}, rules {rules.Average(s => s.Score):0}; baseline {(ok ? "PASS" : "FAIL")}"
        );
        return ok ? 0 : 1;
    }

    private static bool RuleBasedDecomposerReach(
        IReadOnlyList<WorkPackage> packages,
        string from,
        string to
    )
    {
        var byId = packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        if (!byId.ContainsKey(from) || !byId.ContainsKey(to))
            return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([from]);
        while (stack.Count > 0)
        {
            foreach (var d in byId[stack.Pop()].DependsOn)
            {
                if (d == to)
                    return true;
                if (byId.ContainsKey(d) && seen.Add(d))
                    stack.Push(d);
            }
        }
        return false;
    }

    private static int Rank(string? tier) =>
        tier is { Length: 2 } && tier[0] == 'T' && char.IsDigit(tier[1]) ? tier[1] - '0' : -1;
}
