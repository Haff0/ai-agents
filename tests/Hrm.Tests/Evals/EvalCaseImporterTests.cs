using System.Text.Json;
using Hrm.Application.Abstractions.Routing;
using Hrm.Evals;

namespace Hrm.Tests.Evals;

public sealed class EvalCaseImporterTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hrm-import-test-" + Guid.NewGuid().ToString("N")
    );

    public EvalCaseImporterTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    // Synthetic records written for this test; no third-party dataset content.
    private static string Record(
        string taskId = "Synthetic/0",
        string entry = "add_one",
        string? prompt = null,
        string? solution = null,
        string? test = null
    ) =>
        JsonSerializer.Serialize(
            new Dictionary<string, string>
            {
                ["task_id"] = taskId,
                ["prompt"] = prompt ?? $"def {entry}(x):\n    \"\"\"Return x plus one.\"\"\"\n",
                ["canonical_solution"] = solution ?? "    return x + 1\n",
                ["test"] =
                    test
                    ?? "def check(candidate):\n    assert candidate(1) == 2\n    assert candidate(-1) == 0\n",
                ["entry_point"] = entry,
            }
        );

    private string WriteInput(params string[] lines)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    private string Output => Path.Combine(_root, "out");

    [Fact]
    public async Task Valid_line_becomes_a_case_that_EvalCaseLoader_reads_back()
    {
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(Record()),
            "synthetic",
            Output,
            20,
            default
        );

        var imported = Assert.Single(result.Imported);
        Assert.Empty(result.Rejected);
        Assert.Equal("imported-synthetic-0", imported.Id);
        var loaded = EvalCaseLoader.Load(imported.Directory);
        Assert.Equal("behavior", loaded.ExpectationMode);
        Assert.Equal("medium", loaded.Difficulty);
        Assert.Equal(ModelTier.T1, loaded.ExpectedTier);
        Assert.Equal(new[] { EvalCaseImporter.SolutionPath }, loaded.FilesScope);
        Assert.Contains("return x + 1", loaded.ExpectedFiles[EvalCaseImporter.SolutionPath]);
        Assert.Contains(
            "NotImplementedError",
            File.ReadAllText(Path.Combine(loaded.RepositoryPath, "src", "solution.py"))
        );
        Assert.True(File.Exists(Path.Combine(imported.Directory, "expect.sh")));
        Assert.True(File.Exists(Path.Combine(imported.Directory, "checks", "run_check.py")));
        // Candidate workspace must not see the reference or the hidden checks.
        Assert.False(Directory.Exists(Path.Combine(loaded.RepositoryPath, "checks")));
    }

    [Fact]
    public async Task Tier_is_sized_from_the_reference_solution_and_never_T4()
    {
        var longBody = string.Concat(Enumerable.Range(0, 15).Select(i => $"    y{i} = x\n"));
        var mid = string.Concat(Enumerable.Range(0, 8).Select(i => $"    y{i} = x\n"));
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(
                Record("Synthetic/1", solution: mid + "    return x\n"),
                Record("Synthetic/2", solution: longBody + "    return x\n")
            ),
            "synthetic",
            Output,
            20,
            default
        );

        var tiers = result
            .Imported.Select(i => EvalCaseLoader.Load(i.Directory).ExpectedTier)
            .ToArray();
        Assert.Equal(new[] { ModelTier.T2, ModelTier.T3 }, tiers);
    }

    [Fact]
    public async Task Missing_field_or_bad_json_is_skipped_with_a_reason_and_others_still_import()
    {
        var missing = JsonSerializer.Serialize(
            new Dictionary<string, string> { ["task_id"] = "Synthetic/9", ["prompt"] = "x" }
        );
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(
                Record("Synthetic/3"),
                missing,
                "{not json",
                "[]",
                "",
                Record("Synthetic/4")
            ),
            "synthetic",
            Output,
            20,
            default
        );

        Assert.Equal(2, result.Imported.Count);
        Assert.Equal(3, result.Rejected.Count);
        Assert.Contains(
            result.Rejected,
            r => r.Line == 2 && r.Reason.Contains("canonical_solution")
        );
        Assert.Contains(result.Rejected, r => r.Line == 3 && r.Reason.Contains("JSON"));
        Assert.Contains(result.Rejected, r => r.Line == 4 && r.Reason.Contains("object"));
    }

    [Fact]
    public async Task Duplicate_id_in_file_and_existing_directory_are_rejected_without_overwriting()
    {
        var input = WriteInput(Record("Synthetic/5"), Record("Synthetic/5"));
        var first = await EvalCaseImporter.ImportAsync(input, "synthetic", Output, 20, default);
        Assert.Single(first.Imported);
        Assert.Contains(first.Rejected, r => r.Reason.Contains("Duplicate"));

        var marker = Path.Combine(first.Imported[0].Directory, "marker.txt");
        File.WriteAllText(marker, "keep");
        var second = await EvalCaseImporter.ImportAsync(
            WriteInput(Record("Synthetic/5")),
            "synthetic",
            Output,
            20,
            default
        );

        Assert.Empty(second.Imported);
        Assert.Contains(second.Rejected, r => r.Reason.Contains("already exists"));
        Assert.Equal("keep", File.ReadAllText(marker));
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("a/../b")]
    [InlineData("..\\evil")]
    [InlineData("C:evil")]
    [InlineData("/abs/path")]
    public async Task Unsafe_task_id_is_rejected_and_nothing_is_written_outside_the_output(
        string taskId
    )
    {
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(Record(taskId)),
            "synthetic",
            Output,
            20,
            default
        );

        Assert.Empty(result.Imported);
        var rejection = Assert.Single(result.Rejected);
        Assert.Contains("Unsafe task_id", rejection.Reason);
        Assert.Empty(Directory.GetDirectories(Path.Combine(Output, "synthetic")));
        Assert.False(Directory.Exists(Path.Combine(_root, "evil")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("Upper")]
    [InlineData("x")]
    public async Task Unsafe_source_name_throws(string source) =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            EvalCaseImporter.ImportAsync(WriteInput(Record()), source, Output, 20, default)
        );

    [Fact]
    public async Task Invalid_entry_point_or_mismatched_prompt_is_rejected()
    {
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(
                Record("Synthetic/6", entry: "bad name"),
                Record("Synthetic/7", prompt: "def other(x):\n    pass\n"),
                Record("Synthetic/8", test: "assert True\n")
            ),
            "synthetic",
            Output,
            20,
            default
        );

        Assert.Empty(result.Imported);
        Assert.Equal(3, result.Rejected.Count);
    }

    [Fact]
    public async Task Max_cases_stops_the_import_and_reports_the_limit()
    {
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(Record("Synthetic/10"), Record("Synthetic/11"), Record("Synthetic/12")),
            "synthetic",
            Output,
            2,
            default
        );

        Assert.Equal(2, result.Imported.Count);
        Assert.True(result.LimitReached);
    }

    [Fact]
    public async Task Long_task_id_gets_a_valid_unique_id()
    {
        var a = "Synthetic/" + new string('a', 120) + "1";
        var b = "Synthetic/" + new string('a', 120) + "2";
        var result = await EvalCaseImporter.ImportAsync(
            WriteInput(Record(a), Record(b)),
            "synthetic",
            Output,
            20,
            default
        );

        Assert.Equal(2, result.Imported.Count);
        Assert.All(result.Imported, i => Assert.InRange(i.Id.Length, 3, 64));
        Assert.NotEqual(result.Imported[0].Id, result.Imported[1].Id);
    }
}
