using System.Text.Json;
using Hrm.Evals;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Evals;

/// <summary>Plan 046 phase 3: imported cases are a separate report group, never a golden input.</summary>
public sealed class EvalReportsImportedGroupTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hrm-report-test-" + Guid.NewGuid().ToString("N")
    );

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private static EvalResult Result(string id, bool passed = true) =>
        new(
            id,
            "cli",
            "model",
            "T1",
            "fixture-v1",
            passed,
            passed ? 100 : 0,
            5,
            null,
            null,
            null,
            1,
            new(passed, passed, passed, passed),
            null
        );

    private string Out(string name) => Path.Combine(_root, name);

    [Fact]
    public void Golden_output_is_byte_identical_with_or_without_imported_cases()
    {
        var golden = new[] { Result("pagination"), Result("lru-cache") };
        var mixed = golden.Append(Result("imported-synthetic-0")).ToArray();

        EvalReports.Write(Out("golden"), golden);
        EvalReports.Write(Out("mixed"), mixed);

        Assert.Equal(
            File.ReadAllText(Path.Combine(Out("golden"), "eval-results.json")),
            File.ReadAllText(Path.Combine(Out("mixed"), "eval-results.json"))
        );
        var goldenReport = File.ReadAllText(Path.Combine(Out("golden"), "report.md"));
        var mixedReport = File.ReadAllText(Path.Combine(Out("mixed"), "report.md"));
        Assert.StartsWith(goldenReport, mixedReport, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Out("golden"), EvalReports.ImportedResultsFile)));
    }

    [Fact]
    public void Imported_results_get_their_own_file_and_section_and_stay_out_of_the_golden_table()
    {
        EvalReports.Write(
            Out("mixed"),
            new[] { Result("pagination"), Result("imported-synthetic-0", passed: false) }
        );

        using var goldenJson = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(Out("mixed"), "eval-results.json"))
        );
        Assert.Equal(
            new[] { "pagination" },
            goldenJson.RootElement.EnumerateArray().Select(e => e.GetProperty("CaseId").GetString())
        );
        using var importedJson = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(Out("mixed"), EvalReports.ImportedResultsFile))
        );
        Assert.Equal(
            new[] { "imported-synthetic-0" },
            importedJson
                .RootElement.EnumerateArray()
                .Select(e => e.GetProperty("CaseId").GetString())
        );

        var report = File.ReadAllText(Path.Combine(Out("mixed"), "report.md"));
        var split = report.IndexOf("## Imported cases (separate group)", StringComparison.Ordinal);
        Assert.True(split > 0);
        Assert.DoesNotContain("imported-synthetic-0", report[..split]);
        Assert.Contains("imported-synthetic-0", report[split..]);
        Assert.Contains("assumption, not a label", report[split..]);
    }

    [Fact]
    public void Reusing_an_output_directory_removes_a_stale_imported_file()
    {
        EvalReports.Write(Out("reused"), new[] { Result("imported-synthetic-0") });
        Assert.True(File.Exists(Path.Combine(Out("reused"), EvalReports.ImportedResultsFile)));

        EvalReports.Write(Out("reused"), new[] { Result("pagination") });

        Assert.False(File.Exists(Path.Combine(Out("reused"), EvalReports.ImportedResultsFile)));
    }

    [Fact]
    public void Imported_results_do_not_change_the_golden_baseline_verdict()
    {
        var baseline = new Dictionary<string, int> { ["pagination"] = 100, ["lru-cache"] = 100 };
        var golden = new[] { Result("pagination"), Result("lru-cache") };

        Assert.True(EvalReports.MeetsBaseline(golden, baseline));
        Assert.True(
            EvalReports.MeetsBaseline(
                golden.Append(Result("imported-synthetic-0", passed: false)).ToArray(),
                baseline
            )
        );
        // Imported results never stand in for a missing golden case.
        Assert.False(
            EvalReports.MeetsBaseline(
                new[] { Result("pagination"), Result("imported-synthetic-0") },
                baseline
            )
        );
        Assert.False(EvalReports.MeetsBaseline(new[] { Result("imported-synthetic-0") }, baseline));
    }

    [Fact]
    public void Committed_golden_baseline_and_suites_contain_no_imported_case()
    {
        var repo = RepoRoot.Path();
        var baseline = EvalReports.LoadBaseline(
            Path.Combine(repo, "evals", "baseline-golden.json")
        );
        Assert.DoesNotContain(baseline.Keys, EvalCaseImporter.IsImportedId);
        foreach (var suite in new[] { "golden", "cases" })
            Assert.DoesNotContain(
                Directory.GetDirectories(Path.Combine(repo, "evals", suite)),
                d => EvalCaseImporter.IsImportedId(Path.GetFileName(d))
            );
    }

    [Theory]
    [InlineData("imported-humaneval-0", true)]
    [InlineData("imported-", true)]
    [InlineData("golden-imported-x", false)]
    [InlineData("Imported-x", false)]
    [InlineData("pagination", false)]
    public void IsImportedId_matches_only_the_importer_prefix(string id, bool expected) =>
        Assert.Equal(expected, EvalCaseImporter.IsImportedId(id));
}
