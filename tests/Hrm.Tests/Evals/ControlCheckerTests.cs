using System.Text.Json;
using Hrm.Evals;

namespace Hrm.Tests.Evals;

/// <summary>
/// Controls execute <c>check.sh</c>/<c>expect.sh</c> through <c>bash</c> and <c>python3</c>, like
/// <c>EvalGrading</c> does for the golden suite, so the execution tests need both on PATH.
/// Records are synthetic and written for this test; no third-party dataset content.
/// </summary>
public sealed class ControlCheckerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hrm-control-test-" + Guid.NewGuid().ToString("N")
    );

    public ControlCheckerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private static string Record(
        string taskId,
        string solution = "    return x + 1\n",
        string test =
            "def check(candidate):\n    assert candidate(1) == 2\n    assert candidate(-1) == 0\n"
    ) =>
        JsonSerializer.Serialize(
            new Dictionary<string, string>
            {
                ["task_id"] = taskId,
                ["prompt"] = "def add_one(x):\n    \"\"\"Return x plus one.\"\"\"\n",
                ["canonical_solution"] = solution,
                ["test"] = test,
                ["entry_point"] = "add_one",
            }
        );

    private async Task<ImportResult> ImportAsync(params string[] lines)
    {
        var input = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllLines(input, lines);
        return await EvalCaseImporter.ImportAsync(
            input,
            "synthetic",
            Path.Combine(_root, "out"),
            20,
            default
        );
    }

    [Fact]
    public async Task Good_case_passes_all_controls_and_stays_on_disk()
    {
        var import = await ImportAsync(Record("Synthetic/0"));

        var report = await ControlChecker.CheckImportedAsync(import, default);

        var accepted = Assert.Single(report.Accepted);
        Assert.Empty(report.Excluded);
        Assert.Equal(100, accepted.Control.ReferenceScore);
        Assert.True(accepted.Control.EmptyControlHeld);
        Assert.True(accepted.Control.UnsolvedFails);
        Assert.Empty(accepted.Control.Reasons);
        Assert.True(Directory.Exists(accepted.Case.Directory));
    }

    [Fact]
    public async Task Case_with_a_wrong_reference_is_excluded_with_a_reason_and_removed_from_disk()
    {
        var good = Record("Synthetic/1");
        var wrongReference = Record("Synthetic/2", solution: "    return x + 2\n");
        var import = await ImportAsync(good, wrongReference);

        var report = await ControlChecker.CheckImportedAsync(import, default);

        Assert.Equal(new[] { "imported-synthetic-1" }, report.Accepted.Select(a => a.Case.Id));
        var excluded = Assert.Single(report.Excluded);
        Assert.Equal("imported-synthetic-2", excluded.Case.Id);
        Assert.False(excluded.Control.Passed);
        Assert.Contains(excluded.Control.Reasons, r => r.Contains("Reference control failed"));
        Assert.Contains(excluded.Control.Reasons, r => r.Contains("Unsolved control skipped"));
        Assert.False(Directory.Exists(excluded.Case.Directory));
        // The surviving group stays loadable as one suite.
        var suite = EvalCaseLoader.LoadAll(Path.Combine(_root, "out", "synthetic"));
        Assert.Equal("imported-synthetic-1", Assert.Single(suite).Id);
    }

    [Fact]
    public async Task Check_that_the_unsolved_repo_already_passes_is_excluded()
    {
        var import = await ImportAsync(
            Record("Synthetic/3", test: "def check(candidate):\n    assert True\n")
        );

        var report = await ControlChecker.CheckImportedAsync(import, default);

        Assert.Empty(report.Accepted);
        var excluded = Assert.Single(report.Excluded);
        Assert.Equal(100, excluded.Control.ReferenceScore);
        Assert.False(excluded.Control.UnsolvedFails);
        Assert.Contains(excluded.Control.Reasons, r => r.Contains("does not discriminate"));
    }

    [Fact]
    public async Task Case_that_cannot_be_loaded_is_excluded_without_throwing()
    {
        var import = await ImportAsync(Record("Synthetic/4"));
        File.Delete(Path.Combine(import.Imported[0].Directory, "case.yaml"));

        var report = await ControlChecker.CheckImportedAsync(import, default);

        var excluded = Assert.Single(report.Excluded);
        Assert.Contains(excluded.Control.Reasons, r => r.Contains("could not be loaded"));
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed_as_a_failed_control()
    {
        var import = await ImportAsync(Record("Synthetic/5"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ControlChecker.CheckImportedAsync(import, cancelled.Token)
        );
        Assert.True(Directory.Exists(import.Imported[0].Directory));
    }

    [Fact]
    public async Task Report_lists_counts_and_reasons_in_json_and_markdown()
    {
        var import = await ImportAsync(
            Record("Synthetic/6"),
            Record("Synthetic/7|x", solution: "    return x + 2\n"),
            "{not json"
        );
        var report = await ControlChecker.CheckImportedAsync(import, default);
        var directory = Path.Combine(_root, "out", "synthetic");

        ImportReport.Write(directory, "synthetic", 20, import, report);

        using var json = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(directory, ImportReport.JsonFileName))
        );
        var root = json.RootElement;
        Assert.True(root.GetProperty("controlsRun").GetBoolean());
        Assert.Equal(2, root.GetProperty("importedFromFile").GetInt32());
        Assert.Equal(1, root.GetProperty("rejectedAtImport").GetArrayLength());
        Assert.Equal(1, root.GetProperty("accepted").GetArrayLength());
        var excluded = root.GetProperty("excludedByControl")[0];
        Assert.Equal("Synthetic/7|x", excluded.GetProperty("sourceId").GetString());
        Assert.NotEqual(0, excluded.GetProperty("reasons").GetArrayLength());

        var markdown = File.ReadAllText(Path.Combine(directory, ImportReport.MarkdownFileName));
        Assert.Contains("Excluded by controls: 1", markdown);
        Assert.Contains("Synthetic/7\\|x", markdown);
        // Imported cases never touch the golden baseline.
        Assert.DoesNotContain("baseline-golden", markdown);
    }

    [Fact]
    public async Task Report_without_controls_says_so_and_has_no_scores()
    {
        var import = await ImportAsync(Record("Synthetic/8"));
        var directory = Path.Combine(_root, "out", "synthetic");

        ImportReport.Write(directory, "synthetic", 20, import, controls: null);

        using var json = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(directory, ImportReport.JsonFileName))
        );
        Assert.False(json.RootElement.GetProperty("controlsRun").GetBoolean());
        var only = json.RootElement.GetProperty("accepted")[0];
        Assert.Equal(JsonValueKind.Null, only.GetProperty("referenceScore").ValueKind);
        Assert.Equal(JsonValueKind.Null, only.GetProperty("emptyControlHeld").ValueKind);
        var markdown = File.ReadAllText(Path.Combine(directory, ImportReport.MarkdownFileName));
        Assert.Contains("controls not run", markdown);
    }

    [Theory]
    [InlineData("a|b", "a\\|b")]
    [InlineData("a\nb", "a b")]
    [InlineData("a\r\nb", "a  b")]
    public void Cell_keeps_dataset_text_inside_one_table_cell(string input, string expected) =>
        Assert.Equal(expected, ImportReport.Cell(input));
}
